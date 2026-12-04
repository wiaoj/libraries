using System.Net;

namespace Wiaoj.LoadBalancing.Http;

internal sealed class LeaseBoundHttpContent : HttpContent {
    private readonly HttpContent _inner;
    private ILoadBalancerLease<Uri>? _lease;
    private int _closed;

    public LeaseBoundHttpContent(HttpContent inner, ILoadBalancerLease<Uri> lease) {
        _inner = inner;
        _lease = lease;

        foreach(var header in inner.Headers.NonValidated)
            Headers.TryAddWithoutValidation(header.Key, header.Value);
    }

    private void Release() => Interlocked.Exchange(ref _lease, null)?.Dispose();

    private void ReleaseAfterFailure() {
        try {
            Release();
        } catch {
            // A custom lease must not replace the read, copy, or disposal error already in flight.
        }
    }

    private void Close() {
        if(Interlocked.Exchange(ref _closed, 1) != 0)
            return;

        try {
            // HttpContent owns and closes the stream returned by ReadAsStream.
            _inner.Dispose();
        } catch {
            ReleaseAfterFailure();
            throw;
        }
        Release();
    }

    protected override bool TryComputeLength(out long length) {
        long? known = _inner.Headers.ContentLength;
        length = known.GetValueOrDefault();
        return known.HasValue;
    }

    protected override void SerializeToStream(Stream stream, TransportContext? context, CancellationToken cancellationToken) {
        try {
            _inner.CopyTo(stream, context, cancellationToken);
        } catch {
            ReleaseAfterFailure();
            throw;
        }
        Release();
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken) {
        try {
            await _inner.CopyToAsync(stream, context, cancellationToken).ConfigureAwait(false);
        } catch {
            ReleaseAfterFailure();
            throw;
        }
        Release();
    }

    protected override Stream CreateContentReadStream(CancellationToken cancellationToken) {
        try {
            return new LeaseBoundStream(_inner.ReadAsStream(cancellationToken), this);
        } catch {
            ReleaseAfterFailure();
            throw;
        }
    }

    protected override Task<Stream> CreateContentReadStreamAsync() =>
        CreateContentReadStreamAsync(CancellationToken.None);

    protected override async Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken) {
        try {
            return new LeaseBoundStream(await _inner.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false), this);
        } catch {
            ReleaseAfterFailure();
            throw;
        }
    }

    protected override void Dispose(bool disposing) {
        try {
            if(disposing)
                Close();
        } finally {
            base.Dispose(disposing);
        }
    }

    private sealed class LeaseBoundStream(Stream inner, LeaseBoundHttpContent owner) : Stream {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => inner.CanWrite;
        public override bool CanTimeout => inner.CanTimeout;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override int ReadTimeout { get => inner.ReadTimeout; set => inner.ReadTimeout = value; }
        public override int WriteTimeout { get => inner.WriteTimeout; set => inner.WriteTimeout = value; }

        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
        public override void Write(ReadOnlySpan<byte> buffer) => inner.Write(buffer);
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            inner.WriteAsync(buffer, offset, count, cancellationToken);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            inner.WriteAsync(buffer, cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) {
            try {
                return FinishRead(inner.Read(buffer, offset, count), count);
            } catch {
                owner.ReleaseAfterFailure();
                throw;
            }
        }

        public override int Read(Span<byte> buffer) {
            try {
                return FinishRead(inner.Read(buffer), buffer.Length);
            } catch {
                owner.ReleaseAfterFailure();
                throw;
            }
        }

        public override int ReadByte() {
            try {
                int value = inner.ReadByte();
                if(value < 0)
                    owner.Release();
                return value;
            } catch {
                owner.ReleaseAfterFailure();
                throw;
            }
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) {
            try {
                return FinishRead(await inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false), count);
            } catch {
                owner.ReleaseAfterFailure();
                throw;
            }
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) {
            try {
                return FinishRead(await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false), buffer.Length);
            } catch {
                owner.ReleaseAfterFailure();
                throw;
            }
        }

        private int FinishRead(int read, int requested) {
            if(read == 0 && requested != 0)
                owner.Release();
            return read;
        }

        public override void CopyTo(Stream destination, int bufferSize) {
            try {
                inner.CopyTo(destination, bufferSize);
            } catch {
                owner.ReleaseAfterFailure();
                throw;
            }
            owner.Release();
        }

        public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken) {
            try {
                await inner.CopyToAsync(destination, bufferSize, cancellationToken).ConfigureAwait(false);
            } catch {
                owner.ReleaseAfterFailure();
                throw;
            }
            owner.Release();
        }

        protected override void Dispose(bool disposing) {
            try {
                if(disposing)
                    owner.Close();
            } finally {
                base.Dispose(disposing);
            }
        }
    }
}
