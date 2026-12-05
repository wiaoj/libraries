using System.Security.Cryptography;

namespace Wiaoj.Cryptography;

/// <summary>Checks integrity against a separately trusted SHA-256 digest, not authenticity.</summary>
public static class Sha256Integrity {
    /// <summary>Compares the SHA-256 of the supplied bytes with an exact 32-byte digest.</summary>
    public static bool Matches(ReadOnlySpan<byte> data, ReadOnlySpan<byte> expectedDigest) {
        if(expectedDigest.Length != SHA256.HashSizeInBytes) return false;
        Span<byte> actual = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(data, actual);
        return CryptographicOperations.FixedTimeEquals(actual, expectedDigest);
    }

    /// <summary>Checks bytes from the stream's current position to EOF, without closing it.</summary>
    /// <remarks>A malformed digest returns false without reading; stream errors are not treated as mismatches.</remarks>
    public static bool MatchesStream(Stream source, ReadOnlySpan<byte> expectedDigest) {
        ArgumentNullException.ThrowIfNull(source);
        if(expectedDigest.Length != SHA256.HashSizeInBytes) return false;
        Span<byte> actual = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(source, actual);
        return CryptographicOperations.FixedTimeEquals(actual, expectedDigest);
    }
}
