using System.IO.Compression;

namespace Wiaoj.Serialization.Compression;

// Only exceptions produced by codec reads are classified as malformed compression. In particular, Brotli
// signals invalid data with InvalidOperationException, which callers' streams can themselves throw.
internal sealed class DecompressionReadStream : ReadOnlyStream {
    private readonly SourceStream _source;
    private readonly Stream _decoder;
    private int _reading;

    public DecompressionReadStream(Stream source, ICompressor compressor) {
        this._source = new SourceStream(source);
        this._decoder = compressor.CreateDecompressionStream(this._source);
    }

    public override bool CanRead => this._decoder.CanRead;

    public override int Read(Span<byte> buffer) {
        this.BeginRead();
        try {
            return this._decoder.Read(buffer);
        }
        catch(Exception error) when(this.IsDecoderFormatError(error)) {
            throw FormatError(error);
        }
        finally {
            Volatile.Write(ref this._reading, 0);
        }
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) {
        this.BeginRead();
        try {
            return await this._decoder.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch(Exception error) when(this.IsDecoderFormatError(error)) {
            throw FormatError(error);
        }
        finally {
            Volatile.Write(ref this._reading, 0);
        }
    }

    private void BeginRead() {
        if(Interlocked.Exchange(ref this._reading, 1) != 0) {
            throw new InvalidOperationException("A decompression read is already in progress.");
        }
    }

    private bool IsDecoderFormatError(Exception error) =>
        !ReferenceEquals(error, this._source.ReadFailure) && IsCodecFormatError(this._decoder, error);

    private static bool IsCodecFormatError(Stream decoder, Exception error) =>
        error is InvalidDataException
        || (decoder is BrotliStream && error.GetType() == typeof(InvalidOperationException));

    // The default byte-array path uses a fresh codec over private memory on both sides. No caller
    // stream or inner serializer participates, so codec format errors can be classified directly.
    internal static void CopyFromPrivateDecoder(Stream decoder, MemoryStream payload) {
        try {
            decoder.CopyTo(payload);
        }
        catch(Exception error) when(IsCodecFormatError(decoder, error)) {
            throw FormatError(error);
        }
    }

    private static DeserializationFormatException FormatError(Exception inner) =>
        new("The compressed data is not valid for the configured compression format.", inner);

    protected override void Dispose(bool disposing) {
        if(disposing) {
            try {
                this._decoder.Dispose();
            }
            finally {
                this._source.Dispose();
            }
        }
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync() {
        try {
            await this._decoder.DisposeAsync().ConfigureAwait(false);
        }
        finally {
            await this._source.DisposeAsync().ConfigureAwait(false);
        }
    }

    // A codec gets a non-owning view, so even its disposal can't close the caller's source.
    private sealed class SourceStream(Stream source) : ReadOnlyStream {
        public Exception? ReadFailure { get; private set; }
        public override bool CanRead => source.CanRead;

        // Gzip may rewind input read-ahead on a seekable source. Preserve the caller's capabilities,
        // while the public decoder view remains non-seekable just like the underlying codec stream.
        public override bool CanSeek => this.Invoke(() => source.CanSeek);
        public override long Length => this.Invoke(() => source.Length);
        public override long Position {
            get => this.Invoke(() => source.Position);
            set => this.Invoke(() => source.Position = value);
        }
        public override long Seek(long offset, SeekOrigin origin) => this.Invoke(() => source.Seek(offset, origin));

        private T Invoke<T>(Func<T> action) {
            try {
                return action();
            }
            catch(Exception error) when(error is InvalidDataException or InvalidOperationException) {
                this.ReadFailure = error;
                throw;
            }
        }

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
