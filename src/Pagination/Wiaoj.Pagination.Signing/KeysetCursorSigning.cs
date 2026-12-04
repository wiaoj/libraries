using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Wiaoj.Preconditions;
using Wiaoj.Primitives.Cryptography.Hashing;
using Wiaoj.Security;

namespace Wiaoj.Pagination.Signing;

/// <summary>Signs cursor payloads for one pagination security scope and validates cursors it previously issued.</summary>
/// <remarks>Signatures are deterministic. They do not conceal keys stored in the cursor or replace authorization.</remarks>
public sealed class KeysetCursorSigning {
    private const byte Marker = 0x53;
    private const byte EnvelopeVersion = 1;
    private const int HeaderLength = 3;
    internal const int MaxPurposeLength = 256;
    private const int MaxPayloadLength = 8192;
    private const int TagLength = 32;
    private const int MaxEnvelopeLength = HeaderLength + KeysetCursorSigningKey.MaxIdLength + MaxPayloadLength + TagLength;

    private readonly byte[] _domain;
    private readonly IKeySource _keys;

    /// <summary>Uses one key both for issuing and for verification.</summary>
    /// <param name="purpose">A stable, non-empty ASCII name unique to the security scope of this endpoint.</param>
    /// <param name="activeKey">The application's active key.</param>
    public KeysetCursorSigning(string purpose, KeysetCursorSigningKey activeKey)
        : this(purpose, activeKey, []) {
    }

    /// <summary>Uses the active key for issuing, and all configured keys for verification.</summary>
    /// <param name="purpose">A stable, non-empty ASCII name unique to the security scope of this endpoint.</param>
    /// <param name="activeKey">The application's active key.</param>
    /// <param name="verificationKeys">Additional keys accepted for verification during rotation.</param>
    public KeysetCursorSigning(string purpose, KeysetCursorSigningKey activeKey, IEnumerable<KeysetCursorSigningKey> verificationKeys)
        : this(purpose, new DirectKeys(activeKey, verificationKeys)) {
    }

    /// <summary>Uses versioned keys derived by Wiaoj.Security without exporting the domain keys.</summary>
    /// <typeparam name="TContext">The application's security context for this cursor policy.</typeparam>
    /// <param name="purpose">A stable, non-empty ASCII name unique to the security scope of this endpoint.</param>
    /// <param name="deriver">The application's key deriver for that domain, initialized before this policy is used.</param>
    /// <returns>A reusable signing policy following the deriver's active and available key versions.</returns>
    public static KeysetCursorSigning FromSecurity<TContext>(string purpose, ISubkeyDeriver<TContext> deriver)
        where TContext : ISecretContext {
        Preca.ThrowIfNull(deriver, exceptionFactory: static () => new ArgumentNullException(nameof(deriver)));
        return new KeysetCursorSigning(purpose, new DerivedKeys<TContext>(deriver));
    }

    private KeysetCursorSigning(string purpose, IKeySource keys) {
        Preca.ThrowIfNull(purpose, exceptionFactory: static () => new ArgumentNullException(nameof(purpose)));
        Preca.ThrowIf<string, ArgumentException>(
            condition: !IsValidPurpose(purpose),
            exceptionFactory: static name => new ArgumentException("A cursor signing purpose must be 1 to 256 visible ASCII characters.", name),
            state: nameof(purpose));

        // Keep the original Querying EF domain so already-issued cursors retain their exact signature.
        // No embedded NUL is possible in purpose; the delimiter makes domain and envelope unambiguous.
        this._domain = Encoding.ASCII.GetBytes($"Wiaoj.Querying.EF.KeysetCursor\0{purpose}\0");
        this._keys = keys;
    }

    internal static bool IsValidPurpose(string purpose) =>
        purpose.Length is >= 1 and <= MaxPurposeLength && purpose.All(static c => c is >= '!' and <= '~');

    /// <summary>Captures the active key ID once so all cursors on a page use the same version.</summary>
    public PageSigner BeginPage() => new(this, this._keys.CurrentId);

    /// <summary>A signer bound to the key version active at the start of a page.</summary>
    public readonly struct PageSigner {
        private readonly KeysetCursorSigning? _signing;
        private readonly string _keyId;

        internal PageSigner(KeysetCursorSigning signing, string keyId) {
            this._signing = signing;
            this._keyId = keyId;
        }

        /// <summary>Signs an opaque, nonempty payload with this page's captured key.</summary>
        /// <exception cref="InvalidOperationException">The payload is too large or empty, or the captured key was retired.</exception>
        public CursorToken Sign(ReadOnlySpan<byte> payload) {
            if(this._signing is not { } signing) {
                throw new InvalidOperationException("Capture a page signer from the cursor signing policy first.");
            }
            return signing.Sign(this._keyId, payload);
        }
    }

    private CursorToken Sign(string id, ReadOnlySpan<byte> payload) {
        if(payload.IsEmpty || payload.Length > MaxPayloadLength) {
            throw new InvalidOperationException("The cursor payload is too large or empty. Use smaller cursor keys.");
        }

        int idLength = id.Length;
        byte[] envelope = new byte[HeaderLength + idLength + payload.Length + TagLength];
        envelope[0] = Marker;
        envelope[1] = EnvelopeVersion;
        envelope[2] = (byte)idLength;
        Encoding.ASCII.GetBytes(id, envelope.AsSpan(HeaderLength, idLength));
        payload.CopyTo(envelope.AsSpan(HeaderLength + idLength));
        if(!this._keys.TryComputeTag(id, this._domain, envelope.AsSpan(0, envelope.Length - TagLength), out HmacSha256Hash tag)) {
            throw new InvalidOperationException("The signing key for this cursor page is no longer available.");
        }
        tag.AsSpan().CopyTo(envelope.AsSpan(envelope.Length - TagLength));
        return CursorToken.FromBytes(envelope);
    }

    /// <summary>Authenticates the policy-scoped envelope and returns its opaque payload only on success.</summary>
    public bool TryVerify(CursorToken token, out byte[] payload) {
        payload = [];
        int length = token.GetDecodedLength();
        if(length is < HeaderLength + 1 + 1 + TagLength or > MaxEnvelopeLength) {
            return false;
        }

        byte[] buffer = new byte[length];
        if(!token.TryDecode(buffer, out int written) || written != length || buffer[0] != Marker || buffer[1] != EnvelopeVersion) {
            return false;
        }

        int idLength = buffer[2];
        int payloadLength = length - HeaderLength - idLength - TagLength;
        if(idLength is < 1 or > KeysetCursorSigningKey.MaxIdLength || payloadLength is < 1 or > MaxPayloadLength) {
            return false;
        }

        string id = Encoding.Latin1.GetString(buffer.AsSpan(HeaderLength, idLength));
        if(!this._keys.TryComputeTag(id, this._domain, buffer.AsSpan(0, length - TagLength), out HmacSha256Hash tag)
            || !CryptographicOperations.FixedTimeEquals(tag.AsSpan(), buffer.AsSpan(length - TagLength))) {
            return false;
        }

        payload = buffer.AsSpan(HeaderLength + idLength, payloadLength).ToArray();
        return true;
    }

    private interface IKeySource {
        string CurrentId { get; }

        bool TryComputeTag(string id, ReadOnlySpan<byte> domain, ReadOnlySpan<byte> envelope, out HmacSha256Hash tag);
    }

    private sealed class DirectKeys : IKeySource {
        private readonly Dictionary<string, KeysetCursorSigningKey> _keys = new(StringComparer.Ordinal);

        public DirectKeys(KeysetCursorSigningKey activeKey, IEnumerable<KeysetCursorSigningKey> verificationKeys) {
            Preca.ThrowIfNull(activeKey, exceptionFactory: static () => new ArgumentNullException(nameof(activeKey)));
            Preca.ThrowIfNull(verificationKeys, exceptionFactory: static () => new ArgumentNullException(nameof(verificationKeys)));
            this.CurrentId = activeKey.Id;
            this._keys.Add(activeKey.Id, activeKey);
            foreach(KeysetCursorSigningKey key in verificationKeys) {
                Preca.ThrowIfNull(key, exceptionFactory: static () => new ArgumentNullException(nameof(key)));
                Preca.ThrowIf<string, ArgumentException>(
                    condition: !this._keys.TryAdd(key.Id, key),
                    exceptionFactory: static name => new ArgumentException("Cursor signing key IDs must be unique.", name),
                    state: nameof(verificationKeys));
            }
        }

        public string CurrentId { get; }

        public bool TryComputeTag(string id, ReadOnlySpan<byte> domain, ReadOnlySpan<byte> envelope, out HmacSha256Hash tag) {
            if(!this._keys.TryGetValue(id, out KeysetCursorSigningKey? key)) {
                tag = default;
                return false;
            }
            tag = HmacSha256Hash.Compute(key.Material, domain, envelope);
            return true;
        }
    }

    private sealed class DerivedKeys<TContext>(ISubkeyDeriver<TContext> deriver) : IKeySource where TContext : ISecretContext {
        public string CurrentId => deriver.CurrentKeyVersion.Value.ToString(CultureInfo.InvariantCulture);

        public bool TryComputeTag(string id, ReadOnlySpan<byte> domain, ReadOnlySpan<byte> envelope, out HmacSha256Hash tag) {
            tag = default;
            if((id.Length > 1 && id[0] == '0')
                || !int.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out int version)) {
                return false;
            }

            Span<byte> key = stackalloc byte[TagLength];
            try {
                try {
                    // Derive for exactly the version on the wire, not today's active key or a fallback.
                    deriver.DeriveSubkey(KeyVersion.Of(version), domain, key);
                }
                catch(KeyNotFoundException) {
                    // The version is absent or was removed while serving this request.
                    return false;
                }
                tag = HmacSha256Hash.Compute(key, domain, envelope);
                return true;
            }
            finally {
                CryptographicOperations.ZeroMemory(key);
            }
        }
    }
}
