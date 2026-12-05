using System.Net;

namespace Wiaoj.LoadBalancing.Http;

internal sealed class LeaseBoundHttpContent : HttpContent {
    private readonly HttpContent _inner;
    private readonly object _gate = new();
    private ILoadBalancerLease<Uri>? _lease;
    private int _operations;
    private bool _streamFactoryActive;
    private bool _closed;
    private bool _closing;
    private bool _releaseRequested;

    public LeaseBoundHttpContent(HttpContent inner, ILoadBalancerLease<Uri> lease) {
        _inner = inner;
        _lease = lease;

        foreach(var header in inner.Headers.NonValidated)
            Headers.TryAddWithoutValidation(header.Key, header.Value);
    }

    private BodyOperation BeginOperation(bool streamFactory = false) {
        lock(_gate) {
            ObjectDisposedException.ThrowIf(_closed, this);
            if(streamFactory) {
                // HttpContent owns a single cached stream or factory task, not concurrent factories.
                if(_streamFactoryActive)
                    throw new InvalidOperationException("A response stream is already being created.");
                _streamFactoryActive = true;
            }
            _operations++;
        }
        return new BodyOperation(this, streamFactory);
    }

    private void MarkBodyComplete() {
        lock(_gate)
            _releaseRequested = true;
    }

    private void EndOperation(bool streamFactory) {
        bool closeDeferred;
        ILoadBalancerLease<Uri>? release;
        lock(_gate) {
            _operations--;
            if(streamFactory)
                _streamFactoryActive = false;
            closeDeferred = streamFactory && _closing;
            release = TakeLeaseIfIdle();
        }

        if(closeDeferred) {
            try {
                CloseInnerAndRelease();
            } catch {
                // Dispose returned before the pending factory settled. Its deferred cleanup
                // must not replace the original factory/disposal exception reported to the waiter.
            }
        }

        // A custom lease must not replace a read/copy failure already in flight.
        DisposeLeasePreservingFailure(release);
    }

    private ILoadBalancerLease<Uri>? TakeLeaseIfIdle() {
        if(_operations != 0 || _closing || !_releaseRequested)
            return null;
        ILoadBalancerLease<Uri>? release = _lease;
        _lease = null;
        return release;
    }

    private void Close() {
        lock(_gate) {
            if(_closed)
                return;
            _closed = true;
            _closing = true;
            // Disposing HttpContent during acquisition can discard an unfinished cached
            // task, or race the synchronous cache assignment. Let the factory settle so
            // the original content, not a competing owner, closes the cached stream once.
            if(_streamFactoryActive)
                return;
        }

        CloseInnerAndRelease();
    }

    private void CloseInnerAndRelease() {
        try {
            _inner.Dispose();
        } catch {
            DisposeLeasePreservingFailure(FinishClose());
            throw;
        }

        FinishClose()?.Dispose();
    }

    private ILoadBalancerLease<Uri>? FinishClose() {
        lock(_gate) {
            _closing = false;
            _releaseRequested = true;
            return TakeLeaseIfIdle();
        }
    }

    private static void DisposeLeasePreservingFailure(ILoadBalancerLease<Uri>? lease) {
        try {
            lease?.Dispose();
        } catch {
            // Cleanup must not mask the body or disposal error.
        }
    }

    private readonly struct BodyOperation(LeaseBoundHttpContent owner, bool streamFactory) : IDisposable {
        public void Dispose() => owner.EndOperation(streamFactory);
    }

    protected override bool TryComputeLength(out long length) {
        long? known = _inner.Headers.ContentLength;
        length = known.GetValueOrDefault();
        return known.HasValue;
    }

    protected override void SerializeToStream(Stream stream, TransportContext? context, CancellationToken cancellationToken) {
        using var operation = BeginOperation();
        _inner.CopyTo(stream, context, cancellationToken);
        MarkBodyComplete();
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken) {
        using var operation = BeginOperation();
        await _inner.CopyToAsync(stream, context, cancellationToken).ConfigureAwait(false);
        MarkBodyComplete();
    }

    protected override Stream CreateContentReadStream(CancellationToken cancellationToken) {
        using var operation = BeginOperation(streamFactory: true);
        return WrapStream(_inner.ReadAsStream(cancellationToken));
    }

    protected override Task<Stream> CreateContentReadStreamAsync() =>
        CreateContentReadStreamAsync(CancellationToken.None);

    protected override async Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken) {
        using var operation = BeginOperation(streamFactory: true);
        return WrapStream(await _inner.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false));
    }

    private Stream WrapStream(Stream stream) {
        lock(_gate)
            ObjectDisposedException.ThrowIf(_closed, this);
        return new LeaseBoundStream(stream, this);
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
            using var operation = owner.BeginOperation();
            return FinishRead(inner.Read(buffer, offset, count), count);
        }

        public override int Read(Span<byte> buffer) {
            using var operation = owner.BeginOperation();
            return FinishRead(inner.Read(buffer), buffer.Length);
        }

        public override int ReadByte() {
            using var operation = owner.BeginOperation();
            int value = inner.ReadByte();
            if(value < 0)
                owner.MarkBodyComplete();
            return value;
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) {
            using var operation = owner.BeginOperation();
            return FinishRead(await inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false), count);
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) {
            using var operation = owner.BeginOperation();
            return FinishRead(await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false), buffer.Length);
        }

        private int FinishRead(int read, int requested) {
            if(read == 0 && requested != 0)
                owner.MarkBodyComplete();
            return read;
        }

        public override void CopyTo(Stream destination, int bufferSize) {
            using var operation = owner.BeginOperation();
            inner.CopyTo(destination, bufferSize);
            owner.MarkBodyComplete();
        }

        public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken) {
            using var operation = owner.BeginOperation();
            await inner.CopyToAsync(destination, bufferSize, cancellationToken).ConfigureAwait(false);
            owner.MarkBodyComplete();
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
