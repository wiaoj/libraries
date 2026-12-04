using System.Security.Cryptography;
using System.Text;
using Wiaoj.Pagination;

namespace Wiaoj.Querying;

/// <summary>Signs cursors for one Querying EF keyset endpoint and validates cursors it previously issued.</summary>
/// <remarks>Signatures are deterministic. They do not conceal keys stored in the cursor or replace authorization.</remarks>
public sealed class KeysetCursorSigning {
    private const byte Marker = 0x53;
    private const byte EnvelopeVersion = 1;
    private const int HeaderLength = 3;
    private const int MaxPurposeLength = 256;
    private const int MaxPayloadLength = 8192;
    private const int TagLength = 32;
    private const int MaxEnvelopeLength = HeaderLength + KeysetCursorSigningKey.MaxIdLength + MaxPayloadLength + TagLength;

    private readonly byte[] _domain;
    private readonly KeysetCursorSigningKey _activeKey;
    private readonly Dictionary<string, KeysetCursorSigningKey> _keys = new(StringComparer.Ordinal);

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
    public KeysetCursorSigning(string purpose, KeysetCursorSigningKey activeKey, IEnumerable<KeysetCursorSigningKey> verificationKeys) {
        ArgumentNullException.ThrowIfNull(purpose);
        ArgumentNullException.ThrowIfNull(activeKey);
        ArgumentNullException.ThrowIfNull(verificationKeys);

        if(purpose.Length is < 1 or > MaxPurposeLength || purpose.Any(c => c is < '!' or > '~')) {
            throw new ArgumentException("A cursor signing purpose must be 1 to 256 visible ASCII characters.", nameof(purpose));
        }

        // No embedded NUL is possible in purpose; the delimiter makes domain and envelope unambiguous.
        this._domain = Encoding.ASCII.GetBytes($"Wiaoj.Querying.EF.KeysetCursor\0{purpose}\0");
        this._activeKey = activeKey;
        this._keys.Add(activeKey.Id, activeKey);
        foreach(KeysetCursorSigningKey key in verificationKeys) {
            ArgumentNullException.ThrowIfNull(key);
            if(!this._keys.TryAdd(key.Id, key)) {
                throw new ArgumentException("Cursor signing key IDs must be unique.", nameof(verificationKeys));
            }
        }
    }

    internal CursorToken Sign(ReadOnlySpan<byte> payload) {
        if(payload.IsEmpty || payload.Length > MaxPayloadLength) {
            throw new InvalidOperationException("The keyset cursor payload is too large or empty. Use smaller cursor keys.");
        }

        int idLength = this._activeKey.Id.Length;
        byte[] envelope = new byte[HeaderLength + idLength + payload.Length + TagLength];
        envelope[0] = Marker;
        envelope[1] = EnvelopeVersion;
        envelope[2] = (byte)idLength;
        Encoding.ASCII.GetBytes(this._activeKey.Id, envelope.AsSpan(HeaderLength, idLength));
        payload.CopyTo(envelope.AsSpan(HeaderLength + idLength));
        this.ComputeTag(this._activeKey, envelope.AsSpan(0, envelope.Length - TagLength), envelope.AsSpan(envelope.Length - TagLength));
        return CursorToken.FromBytes(envelope);
    }

    internal bool TryVerify(CursorToken token, out byte[] payload) {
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
        if(!this._keys.TryGetValue(id, out KeysetCursorSigningKey? key)) {
            return false;
        }

        Span<byte> expected = stackalloc byte[TagLength];
        this.ComputeTag(key, buffer.AsSpan(0, length - TagLength), expected);
        if(!CryptographicOperations.FixedTimeEquals(expected, buffer.AsSpan(length - TagLength))) {
            return false;
        }

        payload = buffer.AsSpan(HeaderLength + idLength, payloadLength).ToArray();
        return true;
    }

    private void ComputeTag(KeysetCursorSigningKey key, ReadOnlySpan<byte> envelope, Span<byte> tag) {
        using IncrementalHash hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key.Material);
        hmac.AppendData(this._domain);
        hmac.AppendData(envelope);
        hmac.GetHashAndReset(tag);
    }
}
