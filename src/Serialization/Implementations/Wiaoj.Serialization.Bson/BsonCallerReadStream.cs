using System.Runtime.ExceptionServices;

namespace Wiaoj.Serialization.Bson;

// Preserve seek/position semantics and stream ownership while retaining the provenance
// of faults from the caller stream. MongoDB can wrap member-level failures in FormatException.
internal sealed class BsonCallerReadStream(Stream source) : Stream {
    public override bool CanRead => source.CanRead;
    public override bool CanSeek => source.CanSeek;
    public override bool CanWrite => false;
    public override long Length {
        get {
            try {
                return source.Length;
            }
            catch(Exception ex) when(IsSourceFault(ex)) {
                throw new SourceFault(ex);
            }
        }
    }

    public override long Position {
        get {
            try {
                return source.Position;
            }
            catch(Exception ex) when(IsSourceFault(ex)) {
                throw new SourceFault(ex);
            }
        }
        set {
            try {
                source.Position = value;
            }
            catch(Exception ex) when(IsSourceFault(ex)) {
                throw new SourceFault(ex);
            }
        }
    }

    public override int Read(byte[] buffer, int offset, int count) {
        try {
            return source.Read(buffer, offset, count);
        }
        catch(Exception ex) when(IsSourceFault(ex)) {
            throw new SourceFault(ex);
        }
    }

    public override int Read(Span<byte> buffer) {
        try {
            return source.Read(buffer);
        }
        catch(Exception ex) when(IsSourceFault(ex)) {
            throw new SourceFault(ex);
        }
    }

    public override int ReadByte() {
        try {
            return source.ReadByte();
        }
        catch(Exception ex) when(IsSourceFault(ex)) {
            throw new SourceFault(ex);
        }
    }

    public override long Seek(long offset, SeekOrigin origin) {
        try {
            return source.Seek(offset, origin);
        }
        catch(Exception ex) when(IsSourceFault(ex)) {
            throw new SourceFault(ex);
        }
    }

    public override void Flush() => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    internal static void RethrowSourceFault(Exception error) {
        for(Exception? current = error; current is not null; current = current.InnerException) {
            if(current is SourceFault { InnerException: { } fault }) {
                ExceptionDispatchInfo.Throw(fault);
            }
        }
    }

    private static bool IsSourceFault(Exception error) => error is IOException or OperationCanceledException;

    internal sealed class SourceFault(Exception error) : IOException("The caller's BSON input stream failed.", error);
}
