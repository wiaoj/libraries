using System.Runtime.InteropServices;
using System.Security.Cryptography;

#pragma warning disable IDE0130
namespace Wiaoj.Primitives;
#pragma warning restore IDE0130

internal sealed unsafe class SecretBuffer : SafeHandle {
    private readonly int _byteCount;
    private int _closing;

    internal SecretBuffer(int byteCount) : base(IntPtr.Zero, ownsHandle: true) {
        this._byteCount = byteCount;
        SetHandle((nint)NativeMemory.AllocZeroed((nuint)byteCount));
    }

    internal SecretBuffer(byte* pointer, int byteCount) : base(IntPtr.Zero, ownsHandle: true) {
        this._byteCount = byteCount;
        SetHandle((nint)pointer);
    }

    public override bool IsInvalid => this.handle == IntPtr.Zero;

    internal void* Pointer => (void*)DangerousGetHandle();

    internal void Initialize<TState>(TState state, Action<TState, Span<byte>> fill) {
        try {
            fill(state, new Span<byte>(this.Pointer, this._byteCount));
        }
        catch {
            CloseBuffer();
            throw;
        }
    }

    internal void Acquire() {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref this._closing) != 0, nameof(Secret<>));

        bool acquired = false;
        try {
            DangerousAddRef(ref acquired);
            // SafeHandle can still hold an active borrow after Close has been requested.
            ObjectDisposedException.ThrowIf(Volatile.Read(ref this._closing) != 0, nameof(Secret<>));
        }
        catch {
            if(acquired) DangerousRelease();
            throw;
        }
    }

    internal void CloseBuffer() {
        if(Interlocked.Exchange(ref this._closing, 1) == 0) Dispose();
    }

    protected override bool ReleaseHandle() {
        ClearAndFree(this.Pointer, this._byteCount);
        return true;
    }

    internal static void ClearAndFree(void* pointer, int byteCount) {
        if(pointer is null) return;

        CryptographicOperations.ZeroMemory(new Span<byte>(pointer, byteCount));
        NativeMemory.Free(pointer);
    }
}
