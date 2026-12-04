using System.Runtime.ExceptionServices;

namespace Wiaoj.Serialization.MessagePack;

// Keep stream-originated faults identifiable through MessagePack's exception wrappers.
// Never owns the caller's stream and never classifies a codec exception by type alone.
internal sealed class MessagePackCallerStream(Stream stream) : Stream {
    public override bool CanRead => stream.CanRead;

    public override bool CanSeek {
        get {
            try {
                return stream.CanSeek;
            }
            catch(Exception ex) when(IsCallerFailure(ex)) {
                throw new Failure(ex);
            }
        }
    }

    public override bool CanWrite => stream.CanWrite;

    public override long Length {
        get {
            try {
                return stream.Length;
            }
            catch(Exception ex) when(IsCallerFailure(ex)) {
                throw new Failure(ex);
            }
        }
    }

    public override long Position {
        get {
            try {
                return stream.Position;
            }
            catch(Exception ex) when(IsCallerFailure(ex)) {
                throw new Failure(ex);
            }
        }
        set {
            try {
                stream.Position = value;
            }
            catch(Exception ex) when(IsCallerFailure(ex)) {
                throw new Failure(ex);
            }
        }
    }

    public override int Read(byte[] buffer, int offset, int count) {
        try {
            return stream.Read(buffer, offset, count);
        }
        catch(Exception ex) when(IsCallerFailure(ex)) {
            throw new Failure(ex);
        }
    }

    public override int Read(Span<byte> buffer) {
        try {
            return stream.Read(buffer);
        }
        catch(Exception ex) when(IsCallerFailure(ex)) {
            throw new Failure(ex);
        }
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken) {
        try {
            return await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch(Exception ex) when(IsCallerFailure(ex)) {
            throw new Failure(ex);
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Write(byte[] buffer, int offset, int count) {
        try {
            stream.Write(buffer, offset, count);
        }
        catch(Exception ex) when(IsCallerFailure(ex)) {
            throw new Failure(ex);
        }
    }

    public override void Write(ReadOnlySpan<byte> buffer) {
        try {
            stream.Write(buffer);
        }
        catch(Exception ex) when(IsCallerFailure(ex)) {
            throw new Failure(ex);
        }
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken) {
        try {
            await stream.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch(Exception ex) when(IsCallerFailure(ex)) {
            throw new Failure(ex);
        }
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override long Seek(long offset, SeekOrigin origin) {
        try {
            return stream.Seek(offset, origin);
        }
        catch(Exception ex) when(IsCallerFailure(ex)) {
            throw new Failure(ex);
        }
    }

    public override void SetLength(long value) => stream.SetLength(value);
    public override void Flush() => stream.Flush();

    private static bool IsCallerFailure(Exception exception) =>
        exception is IOException or OperationCanceledException;

    internal static void RethrowCallerFailure(Exception error, CancellationToken cancellationToken) {
        for(Exception? cause = error; cause is not null; cause = cause.InnerException) {
            if(cause is Failure { InnerException: { } original }) {
                ExceptionDispatchInfo.Throw(original);
            }
        }

        // The upstream codec may wrap its own check of the caller's canceled token between
        // writes. Do not treat formatter-originated cancellation with any other token as I/O.
        if(cancellationToken.IsCancellationRequested
            && error.InnerException is OperationCanceledException canceled
            && canceled.CancellationToken == cancellationToken) {
            ExceptionDispatchInfo.Throw(canceled);
        }
    }

    internal sealed class Failure(Exception cause) : IOException("Caller MessagePack stream operation failed.", cause);
}
