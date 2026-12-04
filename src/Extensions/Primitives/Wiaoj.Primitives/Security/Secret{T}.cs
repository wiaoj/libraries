using System.Buffers;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Wiaoj.Primitives.Buffers;

#pragma warning disable IDE0130
namespace Wiaoj.Primitives;
#pragma warning restore IDE0130
/// <summary>
/// Represents sensitive data (e.g., passwords, API keys, cryptographic keys) in a secure, GC-immune memory region.
/// The native buffer is zeroed before it is freed. Dispose the secret promptly to end its lifetime.
/// </summary>
/// <remarks>
/// This struct is designed to combat "primitive obsession" by preventing sensitive data from being accidentally logged,
/// leaked, or left lingering in managed memory. Access to the underlying data is provided through a controlled, scoped
/// <see cref="Expose(Action{ReadOnlySpan{T}})"/> method. Copies share ownership of the same buffer.
/// Disposal rejects new accesses and defers zeroing and release until existing accesses end.
/// Native allocation does not prevent paging or protect copies made by callers.
/// </remarks>
/// <typeparam name="T">The unmanaged type to be stored in secure memory (e.g., byte, char, Guid).</typeparam>
[DebuggerDisplay("{ToString(),nq}")]
public readonly unsafe partial struct Secret<T> :
    IDisposable,
    IEquatable<Secret<T>>,
    IEquatable<ReadOnlySpan<T>>
    where T : unmanaged {
    private readonly SecretBuffer? _buffer;
    private readonly int _length;

    #region Properties & Constructor

    /// <summary>
    /// Gets a static, empty instance of <see cref="Secret{T}"/>.
    /// </summary>
    public static Secret<T> Empty => default;

    /// <summary>
    /// Gets the factory instance used to access secret data generators that follow 
    /// industry-standard cryptographic configurations.
    /// </summary>
    /// <value>
    /// A <see cref="SecretFactory"/> instance that serves as a root for fluent extensions.
    /// </value>
    /// <example>
    /// <code>
    /// // Generates a 256-bit random AES key stored in secure memory
    /// using var key = Secret.Factory.Aes256Key();
    /// 
    /// // Generates a cryptographically secure salt
    /// using var salt = Secret.Factory.SecureSalt();
    /// </code>
    /// </example>
    public static SecretFactory Factory { get; } = new();


    /// <summary>
    /// Gets the number of elements of type <typeparamref name="T"/> in the secret.
    /// </summary>
    public int Length => this._length;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private Secret(SecretBuffer buffer, int length) {
        this._buffer = buffer;
        this._length = length;
    }

    #endregion

    #region Creation (From Raw Data & Primitives)

    /// <summary>
    /// Generates a new secret containing cryptographically strong random bytes.
    /// This method is only available when <typeparamref name="T"/> is <see cref="byte"/>.
    /// </summary>
    public static Secret<byte> Generate(int byteCount) {
        Preca.ThrowIfNegativeOrZero(byteCount);

        return CreateBytes(byteCount, 0, static (_, destination) => RandomNumberGenerator.Fill(destination));
    }

    /// <summary>
    /// Creates a new instance of <see cref="Secret{T}"/> from a source span. The data is copied into secure, unmanaged memory.
    /// </summary>
    /// <exception cref="OverflowException">The source size in bytes exceeds <see cref="int.MaxValue"/>.</exception>
    public static Secret<T> From(ReadOnlySpan<T> source) {
        if(source.IsEmpty) return Empty;

        // Disposal and equality require the secret to fit in a single byte span.
        int byteCount = checked(source.Length * sizeof(T));
        SecretBuffer buffer = new(byteCount);
        try {
            source.CopyTo(new Span<T>(buffer.Pointer, source.Length));
            return new Secret<T>(buffer, source.Length);
        }
        catch {
            buffer.CloseBuffer();
            throw;
        }
    }

    /// <summary>
    /// Creates a new <see cref="Secret{T}"/> by reading all bytes from a stream.
    /// This method is only available when <typeparamref name="T"/> is <see cref="byte"/>.
    /// </summary>
    /// <exception cref="OverflowException">The number of bytes read exceeds <see cref="int.MaxValue"/>.</exception>
    public static Secret<byte> From(Stream stream) {
        Preca.ThrowIfNull(stream);

        const int readBufferSize = 4096;
        byte[] readBuffer = ArrayPool<byte>.Shared.Rent(readBufferSize);
        byte* buffer = null;
        int length = 0;
        int capacity = 0;

        try {
            int bytesRead;
            while((bytesRead = stream.Read(readBuffer, 0, readBufferSize)) != 0) {
                ReadOnlySpan<byte> chunk = readBuffer.AsSpan(0, bytesRead);
                int requiredLength = checked(length + chunk.Length);
                if(requiredLength > capacity) {
                    int newCapacity = Math.Max(requiredLength, (int)Math.Min(2L * capacity, int.MaxValue));
                    byte* newBuffer = (byte*)NativeMemory.Alloc((nuint)newCapacity);
                    Span<byte> written = new(buffer, length);
                    written.CopyTo(new Span<byte>(newBuffer, length));
                    SecretBuffer.ClearAndFree(buffer, length);
                    buffer = newBuffer;
                    capacity = newCapacity;
                }

                chunk.CopyTo(new Span<byte>(buffer + length, chunk.Length));
                length = requiredLength;
            }

            if(length == 0) return Secret<byte>.Empty;

            SecretBuffer owner = new(buffer, length);
            buffer = null; // The owner now holds the allocation.
            return new Secret<byte>(owner, length);
        }
        finally {
            SecretBuffer.ClearAndFree(buffer, length);

            CryptographicOperations.ZeroMemory(readBuffer);
            ArrayPool<byte>.Shared.Return(readBuffer);
        }
    }

    /// <summary>
    /// Creates a new <see cref="Secret{T}"/> of bytes from a type-safe <see cref="Base64String"/>.
    /// This method is only available when <typeparamref name="T"/> is <see cref="byte"/>.
    /// </summary>
    public static Secret<byte> From(Base64String base64) {
        return CreateBytes(base64.GetDecodedLength(), base64, static (encoded, destination) => {
            if(!encoded.TryDecode(destination, out int bytesWritten) || bytesWritten != destination.Length) {
                throw new InvalidOperationException("Failed to decode Base64 string directly into secure memory.");
            }
        });
    }

    /// <summary>
    /// Creates a new <see cref="Secret{T}"/> of bytes from a type-safe <see cref="HexString"/>.
    /// This method is only available when <typeparamref name="T"/> is <see cref="byte"/>.
    /// </summary>
    public static Secret<byte> From(HexString hex) {
        return CreateBytes(hex.GetDecodedLength(), hex, static (encoded, destination) => {
            if(!encoded.TryDecode(destination, out int bytesWritten) || bytesWritten != destination.Length) {
                throw new InvalidOperationException("Failed to decode HexString directly into secure memory.");
            }
        });
    }

    /// <summary>
    /// Creates a new <see cref="Secret{T}"/> of bytes from a type-safe <see cref="Base32String"/>.
    /// Critical for TOTP/2FA secrets.
    /// </summary>
    public static Secret<byte> From(Base32String base32) {
        return CreateBytes(base32.GetDecodedLength(), base32, static (encoded, destination) => {
            if(!encoded.TryDecode(destination, out int bytesWritten) || bytesWritten != destination.Length) {
                throw new InvalidOperationException("Failed to decode Base32 string directly into secure memory.");
            }
        });
    }

    private static Secret<byte> CreateBytes<TState>(int length, TState state, Action<TState, Span<byte>> fill) {
        if(length is 0) return Secret<byte>.Empty;

        SecretBuffer buffer = new(length);
        buffer.Initialize(state, fill);
        return new Secret<byte>(buffer, length);
    }

    /// <summary>
    /// Creates a new <see cref="Secret{T}"/> of bytes from a string using the specified encoding.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Secret<byte> From(string s, Encoding encoding) {
        Preca.ThrowIfNull(s);
        Preca.ThrowIfNull(encoding);
        int byteCount = encoding.GetByteCount(s);

        Span<byte> stack = stackalloc byte[256];
        //using ValueBuffer<byte> buffer = ValueBuffer.Create(byteCount, stack);

        //encoding.GetBytes(s, buffer.Span);

        //Secret<byte> result = Secret<byte>.From(buffer.Span);

        //CryptographicOperations.ZeroMemory(buffer.Span);
        using ValueBuffer<byte> buffer = ValueBuffer.Create(
            byteCount, stack,
            CryptographicOperations.ZeroMemory);

        encoding.GetBytes(s, buffer.Span);
        return Secret<byte>.From(buffer.Span);
         
    }

    /// <summary>
    /// Creates a new <see cref="Secret{T}"/> of bytes from a string using UTF-8 encoding by default.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Secret<byte> From(string s) {
        return From(s, Encoding.UTF8);
    }

    #endregion

    #region Parsing (From Text)

    /// <summary>
    /// Parses a string into a <see cref="Secret{T}"/>.
    /// </summary>
    /// <remarks>This method is only supported when <typeparamref name="T"/> is <see cref="char"/>.</remarks>
    public static Secret<T> Parse(string s) {
        return Parse(s.AsSpan());
    }

    /// <summary>
    /// Parses a character span into a <see cref="Secret{T}"/>.
    /// </summary>
    public static Secret<T> Parse(ReadOnlySpan<char> s) {
        if(typeof(T) != typeof(char))
            throw new NotSupportedException("Parsing from a char span is only supported for Secret<char>.");

        return From(MemoryMarshal.Cast<char, T>(s));
    }

    /// <summary>
    /// Tries to parse a character span into a <see cref="Secret{T}"/>.
    /// </summary>
    public static bool TryParse(ReadOnlySpan<char> s, [MaybeNullWhen(false)] out Secret<T> result) {
        if(typeof(T) != typeof(char)) {
            result = default;
            return false;
        }
        try {
            result = Parse(s);
            return true;
        }
        catch {
            result = default;
            return false;
        }
    }

    #endregion

    #region Scoped Access & Transformation

    /// <summary>
    /// Provides safe, scoped access to the secret data as a <see cref="ReadOnlySpan{T}"/>.
    /// </summary>
    public void Expose(Action<ReadOnlySpan<T>> action) {
        using Borrow borrow = new(this);
        Preca.ThrowIfNull(action);
        action(borrow.Span);
    }

    /// <summary>
    /// Provides safe, scoped access to the secret data with a state object to prevent closure allocations.
    /// </summary>
    /// <typeparam name="TState">The type of the state object.</typeparam>
    /// <param name="state">The state object to pass to the action.</param>
    /// <param name="action">The action to execute, receiving the state and the secret span.</param>
    public void Expose<TState>(TState state, Action<TState, ReadOnlySpan<T>> action) where TState : allows ref struct {
        using Borrow borrow = new(this);
        Preca.ThrowIfNull(action);
        action(state, borrow.Span);
    }

    /// <summary>
    /// Provides safe, scoped access to the secret data and returns a result.
    /// </summary>
    public TResult Expose<TResult>(Func<ReadOnlySpan<T>, TResult> func) {
        using Borrow borrow = new(this);
        Preca.ThrowIfNull(func);
        return func(borrow.Span);
    }


    /// <summary>
    /// Provides safe, scoped access to the secret data with a state object and returns a result, preventing closure allocations.
    /// </summary>
    public TResult Expose<TState, TResult>(TState state, Func<TState, ReadOnlySpan<T>, TResult> func) where TState : allows ref struct {
        using Borrow borrow = new(this);
        Preca.ThrowIfNull(func);
        return func(state, borrow.Span);
    }

    private readonly ref struct Borrow {
        private readonly SecretBuffer? _buffer;

        public Borrow(in Secret<T> secret) {
            this._buffer = secret._buffer;
            this._buffer?.Acquire();
            this.Span = this._buffer is null ? [] : new ReadOnlySpan<T>(this._buffer.Pointer, secret._length);
        }

        public ReadOnlySpan<T> Span { get; }

        public void Dispose() => this._buffer?.DangerousRelease();
    }

    #endregion

    #region Disposal, Equality & Security Overrides

    /// <summary>
    /// An alias for <see cref="Dispose"/> that more clearly expresses the intent of securely destroying the secret data.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Shred() {
        Dispose();
    }

    /// <summary>
    /// Ends access through all copies. An outstanding access keeps the buffer alive until it returns.
    /// </summary>
    public void Dispose() => this._buffer?.CloseBuffer();

    /// <summary>
    /// Compares two secrets in a way that is resistant to timing attacks.
    /// </summary>
    public bool Equals(Secret<T> other) {
        using Borrow left = new(this);
        using Borrow right = new(other);

        return this._length == other._length &&
            (ReferenceEquals(this._buffer, other._buffer) ||
             CryptographicOperations.FixedTimeEquals(MemoryMarshal.AsBytes(left.Span), MemoryMarshal.AsBytes(right.Span)));
    }

    /// <summary>
    /// Compares this secret to a <see cref="ReadOnlySpan{T}"/> in a way that is resistant to timing attacks.
    /// </summary>
    public bool Equals(ReadOnlySpan<T> other) {
        using Borrow borrow = new(this);
        return this._length == other.Length &&
            CryptographicOperations.FixedTimeEquals(MemoryMarshal.AsBytes(borrow.Span), MemoryMarshal.AsBytes(other));
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj) {
        return obj is Secret<T> other && Equals(other);
    }

    /// <summary>
    /// Always throws an <see cref="InvalidOperationException"/>. This is a security measure.
    /// </summary>
    [DoesNotReturn]
    public override int GetHashCode() {
        throw new InvalidOperationException("Getting the hash code of a secret value is not supported for security reasons.");
    }

    /// <summary>
    /// Returns a constant string to avoid exposing the secret data.
    /// </summary>
    public override string ToString() {
        return "[SECRET]";
    }

    /// <summary>
    /// Determines whether two specified instances of <see cref="Secret{T}"/> are equal.
    /// </summary>
    /// <param name="left">The first secret to compare.</param>
    /// <param name="right">The second secret to compare.</param>
    /// <returns><see langword="true"/> if the value of <paramref name="left"/> is the same as the value of <paramref name="right"/>; otherwise, <see langword="false"/>.</returns>
    public static bool operator ==(Secret<T> left, Secret<T> right) {
        return left.Equals(right);
    }

    /// <summary>
    /// Determines whether two specified instances of <see cref="Secret{T}"/> are not equal.
    /// </summary>
    /// <param name="left">The first secret to compare.</param>
    /// <param name="right">The second secret to compare.</param>
    /// <returns><see langword="true"/> if the value of <paramref name="left"/> is different from the value of <paramref name="right"/>; otherwise, <see langword="false"/>.</returns>
    public static bool operator !=(Secret<T> left, Secret<T> right) {
        return !left.Equals(right);
    }

    #endregion

    #region Advanced Cryptographic Operations

    /// <summary>
    /// Selects one of two secrets based on a condition in a way that is resistant to timing attacks.
    /// This method is intended for advanced cryptographic implementations to prevent side-channel leaks.
    /// </summary>
    /// <remarks>
    /// A standard 'if/else' statement can be optimized by the compiler in a way that its execution time
    /// reveals which branch was taken. This method uses bitwise operations that are constant-time,
    /// preventing such leaks. Both secrets must be of the same length.
    /// </remarks>
    /// <param name="ifOne">The secret to return if the condition is 1.</param>
    /// <param name="ifZero">The secret to return if the condition is 0.</param>
    /// <param name="condition">The condition. Must be either 1 or 0.</param>
    /// <returns>Returns <paramref name="ifOne"/> if <paramref name="condition"/> is 1; otherwise, returns <paramref name="ifZero"/>.</returns>
    public static Secret<T> Select(in Secret<T> ifOne, in Secret<T> ifZero, int condition) {
        Preca.ThrowIf(
            ifOne.Length != ifZero.Length,
            static () => new ArgumentException("Both secrets must have the same length for a constant-time selection."));
        Preca.ThrowIf(
            condition is not 0 and not 1,
            static () => new ArgumentOutOfRangeException(nameof(condition), "Condition must be 0 or 1."));

        using Borrow one = new(ifOne);
        using Borrow zero = new(ifZero);
        if(ifOne.Length is 0) return Empty;

        ReadOnlySpan<byte> bytesOne = MemoryMarshal.AsBytes(one.Span);
        ReadOnlySpan<byte> bytesZero = MemoryMarshal.AsBytes(zero.Span);
        int byteLength = bytesOne.Length;
        SecretBuffer buffer = new(byteLength);
        Span<byte> destination = new(buffer.Pointer, byteLength);

        int mask = condition == 1 ? -1 : 0;

        int i = 0;
        int chunkSize = sizeof(nuint);
        nuint umask = (nuint)(nint)mask;

        try {
            for(; i <= byteLength - chunkSize; i += chunkSize) {
                nuint a = MemoryMarshal.Read<nuint>(bytesOne[i..]);
                nuint b = MemoryMarshal.Read<nuint>(bytesZero[i..]);
                nuint selected = (a & umask) | (b & ~umask);
                MemoryMarshal.Write(destination[i..], in selected);
            }
            for(; i < byteLength; i++) {
                destination[i] = (byte)((bytesOne[i] & mask) | (bytesZero[i] & ~mask));
            }

            return new Secret<T>(buffer, ifOne.Length);
        }
        catch {
            buffer.CloseBuffer();
            throw;
        }
    }

    /// <summary>Copies the selected secret into a new buffer.</summary>
    /// <param name="ifTrue">The secret to select when <paramref name="condition"/> is true.</param>
    /// <param name="ifFalse">The secret to select when <paramref name="condition"/> is false.</param>
    /// <param name="condition">Selects which secret to copy.</param>
    /// <returns>A new secret that the caller must dispose.</returns>
    public static Secret<T> Select(in Secret<T> ifTrue, in Secret<T> ifFalse, bool condition) {
        return Select(ifTrue, ifFalse, condition ? 1 : 0);
    }

    #endregion
}
