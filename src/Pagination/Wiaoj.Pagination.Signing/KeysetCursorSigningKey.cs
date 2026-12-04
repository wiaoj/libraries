using Wiaoj.Preconditions;

namespace Wiaoj.Pagination.Signing;

/// <summary>An opaque, application-owned signing key for the Querying EF keyset adapter.</summary>
public sealed class KeysetCursorSigningKey {
    internal const int MaxIdLength = 32;
    private const int MinSecretLength = 32;
    private readonly byte[] _material;

    /// <summary>Copies the supplied secret into an immutable key.</summary>
    /// <param name="id">A non-secret key ID, 1 to 32 ASCII letters, digits, hyphens or underscores.</param>
    /// <param name="secret">At least 32 bytes of cryptographically random key material from the application's secret store.</param>
    /// <remarks>The application owns secret provisioning and the lifetime of this key. This type retains a managed copy.</remarks>
    public KeysetCursorSigningKey(string id, ReadOnlySpan<byte> secret) {
        Preca.ThrowIfNull(id, exceptionFactory: static () => new ArgumentNullException(nameof(id)));

        Preca.ThrowIf<string, ArgumentException>(
            condition: id.Length is < 1 or > MaxIdLength || id.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')),
            exceptionFactory: static name => new ArgumentException("A cursor signing key ID must be 1 to 32 ASCII letters, digits, hyphens or underscores.", name),
            state: nameof(id));

        Preca.ThrowIf<string, ArgumentException>(
            condition: secret.Length < MinSecretLength,
            exceptionFactory: static name => new ArgumentException("A cursor signing secret must contain at least 32 bytes.", name),
            state: nameof(secret));

        this.Id = id;
        this._material = secret.ToArray();
    }

    /// <summary>The public ID recorded in cursors signed by this key.</summary>
    public string Id { get; }

    internal ReadOnlySpan<byte> Material => this._material;
}
