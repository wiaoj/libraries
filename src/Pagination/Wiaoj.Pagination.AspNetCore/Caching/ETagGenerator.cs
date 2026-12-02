using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Wiaoj.Http;
using Wiaoj.Primitives.Cryptography.Hashing;
using Wiaoj.Primitives.Hashing;

namespace Wiaoj.Pagination.AspNetCore.Caching;

/// <summary>
/// Provides utility methods for generating RFC 9110 / RFC 7232 compliant HTTP <c>ETag</c> headers
/// and evaluating <c>If-None-Match</c> conditional requests.
/// </summary>
/// <remarks>
/// <para>
/// <b>Weak ETags (<c>XxHash3</c>):</b> Employs SIMD-accelerated 64-bit <see cref="XxHash3"/> to hash JSON response payloads 
/// at memory bus speeds (30+ GB/s). Weak ETags (<c>W/"..."</c>) signify that the representation is semantically equivalent.
/// </para>
/// <para>
/// <b>Strong ETags (<c>Sha256</c>):</b> Employs cryptographic <see cref="Sha256Hash"/> for byte-for-byte exact comparison.
/// </para>
/// </remarks>
public static class ETagGenerator {
    private const int HexCharsPerByte = 2;
    private const string LowercaseHexFormat = "x";
    private const int XxHash3HexLength = XxHash3.SizeInBytes * HexCharsPerByte;
    private const int Sha256HexLength = SHA256.HashSizeInBytes * HexCharsPerByte;
    private static readonly int WeakETagTotalLength = EntityTag.GetFormattedLength(XxHash3HexLength, isWeak: true);
    private static readonly int StrongETagTotalLength = EntityTag.GetFormattedLength(Sha256HexLength, isWeak: false);

    /// <summary>
    /// Generates an RFC 9110 compliant weak <c>ETag</c> (<c>W/"{xxhash64_hex}"</c>) from a UTF-8 byte payload using <see cref="XxHash3"/>.
    /// </summary>
    /// <param name="utf8Payload">The UTF-8 encoded response body or metadata span.</param>
    /// <returns>A formatted weak ETag string (e.g. <c>W/"3fa85f64ac28d019"</c>).</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string GenerateWeakETag(ReadOnlySpan<byte> utf8Payload) {
        return FormatWeakETag(XxHash3.Compute(utf8Payload));
    }

    /// <summary>
    /// Formats a precomputed <see cref="XxHash3"/> hash into an RFC 9110 compliant weak <c>ETag</c> string
    /// (<c>W/"{xxhash64_hex}"</c>). Use this overload when the hash has already been computed elsewhere
    /// (e.g. via streaming serialization) to avoid hashing the payload twice.
    /// </summary>
    /// <param name="hash">A previously computed <see cref="XxHash3"/> hash.</param>
    /// <returns>A formatted weak ETag string (e.g. <c>W/"3fa85f64ac28d019"</c>).</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string FormatWeakETag(XxHash3 hash) {
        Span<char> wire = stackalloc char[WeakETagTotalLength];
        if(!TryFormatWeakETag(hash, wire, out int written)) {
            throw new InvalidOperationException("Could not format the computed XxHash3 ETag.");
        }
        return new string(wire[..written]);
    }

    /// <summary>
    /// Tries to format an RFC 9110 compliant weak <c>ETag</c> directly into a destination character span without heap allocations.
    /// </summary>
    /// <param name="utf8Payload">The UTF-8 encoded response body span.</param>
    /// <param name="destination">The destination character buffer (minimum <see cref="WeakETagTotalLength"/> characters required).</param>
    /// <param name="charsWritten">When this method returns, contains the number of characters written.</param>
    /// <returns><see langword="true"/> if formatting succeeded; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryGenerateWeakETag(ReadOnlySpan<byte> utf8Payload, Span<char> destination, out int charsWritten) {
        return TryFormatWeakETag(XxHash3.Compute(utf8Payload), destination, out charsWritten);
    }

    /// <summary>
    /// Tries to format a precomputed <see cref="XxHash3"/> hash directly into a destination character span
    /// without heap allocations. Use this overload when the hash has already been computed elsewhere
    /// (e.g. via streaming serialization) to avoid hashing the payload twice.
    /// </summary>
    /// <param name="hash">A previously computed <see cref="XxHash3"/> hash.</param>
    /// <param name="destination">The destination character buffer (minimum <see cref="WeakETagTotalLength"/> characters required).</param>
    /// <param name="charsWritten">When this method returns, contains the number of characters written.</param>
    /// <returns><see langword="true"/> if formatting succeeded; otherwise, <see langword="false"/>.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryFormatWeakETag(XxHash3 hash, Span<char> destination, out int charsWritten) {
        Span<char> opaqueTag = stackalloc char[XxHash3HexLength];
        if(!hash.TryFormat(opaqueTag, out int hexWritten, LowercaseHexFormat) || hexWritten != opaqueTag.Length) {
            charsWritten = 0;
            return false;
        }

        return EntityTag.TryFormat(opaqueTag, isWeak: true, destination, out charsWritten);
    }

    /// <summary>
    /// Generates an RFC 9110 compliant strong <c>ETag</c> (<c>"{sha256_hex}"</c>) from a UTF-8 byte payload using <see cref="Sha256Hash"/>.
    /// </summary>
    /// <param name="utf8Payload">The UTF-8 encoded response body span.</param>
    /// <returns>A formatted strong ETag string (e.g. <c>"a1b2c3..."</c>).</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static string GenerateStrongETag(ReadOnlySpan<byte> utf8Payload) {
        Sha256Hash hash = Sha256Hash.Compute(utf8Payload);
        Span<char> opaqueTag = stackalloc char[Sha256HexLength];
        Span<char> wire = stackalloc char[StrongETagTotalLength];
        if(!hash.TryFormat(opaqueTag, out int hexWritten, LowercaseHexFormat) || hexWritten != opaqueTag.Length
            || !EntityTag.TryFormat(opaqueTag, isWeak: false, wire, out int written)) {
            throw new InvalidOperationException("Could not format the computed SHA-256 ETag.");
        }
        return new string(wire[..written]);
    }

    /// <summary>
    /// Evaluates whether the incoming <c>If-None-Match</c> HTTP header matches the current <c>ETag</c>,
    /// indicating that the client's cached representation is still valid (HTTP 304 Not Modified).
    /// </summary>
    /// <remarks>
    /// Supports wildcard (<c>*</c>), exact matches, weak comparisons, and comma-separated multiple ETag values.
    /// </remarks>
    /// <param name="ifNoneMatchHeader">The raw <c>If-None-Match</c> HTTP request header value.</param>
    /// <param name="currentETag">The current computed ETag for the response.</param>
    /// <returns><see langword="true"/> if the content is not modified; otherwise, <see langword="false"/>.</returns>
    public static bool IsNotModified(string? ifNoneMatchHeader, string currentETag) {
        return !string.IsNullOrWhiteSpace(ifNoneMatchHeader)
            && EntityTag.TryParse(currentETag, out EntityTag current)
            && (EntityTag.IsAny(ifNoneMatchHeader) || EntityTag.MatchesAnyCondition(ifNoneMatchHeader, current));
    }
}
