using System.IO.Compression;

namespace Wiaoj.Serialization.Compression;

// Only exceptions produced by codec reads are classified as malformed compression. In particular, Brotli
// signals invalid data with InvalidOperationException, which callers' streams can themselves throw.
internal sealed class DecompressionReadStream : ReadOnlyStream {
    private readonly SourceStream _source;
    private readonly Stream _decoder;

    public DecompressionReadStream(Stream source, ICompressor compressor) {
        this._source = new SourceStream(source);
        this._decoder = compressor.CreateDecompressionStream(this._source);
    }

    public override bool CanRead => this._decoder.CanRead;

    public override int Read(Span<byte> buffer) {
        try {
            return this._decoder.Read(buffer);
        }
        catch(Exception error) when(this.IsDecoderFormatError(error)) {
            throw new DeserializationFormatException("The compressed data is not valid for the configured compression format.", error);
        }
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) {
        try {
            return await this._decoder.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch(Exception error) when(this.IsDecoderFormatError(error)) {
            throw new DeserializationFormatException("The compressed data is not valid for the configured compression format.", error);
        }
    }

    private bool IsDecoderFormatError(Exception error) =>
        !ReferenceEquals(error, this._source.ReadFailure)
        && (error is InvalidDataException
            || (this._decoder is BrotliStream && error.GetType() == typeof(InvalidOperationException)));

    protected override void Dispose(bool disposing) {
        if(disposing) {
            this._decoder.Dispose();
        }
        base.Dispose(disposing);
    }

    public override ValueTask DisposeAsync() => this._decoder.DisposeAsync();

    // A codec gets a non-owning view, so even its disposal can't close the caller's source.
    private sealed class SourceStream(Stream source) : ReadOnlyStream {
        public Exception? ReadFailure { get; private set; }
        public override bool CanRead => source.CanRead;

        public override int Read(Span<byte> buffer) {
            try {
                return source.Read(buffer);
            }
            catch(Exception error) when(error is InvalidDataException or InvalidOperationException) {
                this.ReadFailure = error;
                throw;
            }
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) {
            try {
                return await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            }
            catch(Exception error) when(error is InvalidDataException or InvalidOperationException) {
                this.ReadFailure = error;
                throw;
            }
        }
    }
}

internal abstract class ReadOnlyStream : Stream {
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) {
        ValidateBufferArguments(buffer, offset, count);
        return this.Read(buffer.AsSpan(offset, count));
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) {
        ValidateBufferArguments(buffer, offset, count);
        return this.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    public abstract override int Read(Span<byte> buffer);
    public abstract override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default);
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Flush() { }
}
