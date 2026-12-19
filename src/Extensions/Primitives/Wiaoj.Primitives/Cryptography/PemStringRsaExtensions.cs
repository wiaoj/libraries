using System.Security.Cryptography;
using Wiaoj.Primitives.Cryptography.Asymmetric;

namespace Wiaoj.Primitives.Cryptography;

/// <summary>Parses SubjectPublicKeyInfo PEM into RSA public keys.</summary>
public static class PemStringRsaExtensions {
    /// <summary>
    /// Parses a SubjectPublicKeyInfo PEM block into an <see cref="RsaPublicKey"/>.
    /// </summary>
    /// <param name="pem">The PEM-encoded RSA public key.</param>
    /// <returns>The parsed <see cref="RsaPublicKey"/> instance.</returns>
    /// <exception cref="FormatException">Thrown when <paramref name="pem"/> does not carry the expected PEM label.</exception>
    /// <exception cref="CryptographicException">Thrown when the PEM payload is not a valid RSA SubjectPublicKeyInfo.</exception>
    public static RsaPublicKey ToRsaPublicKey(this PemString pem) {
        pem.EnsureLabel(PemLabel.PublicKey);

        using RSA rsa = RSA.Create();
        rsa.ImportFromPem(pem.Value);

        RSAParameters parameters = rsa.ExportParameters(false);
        return RsaPublicKey.Create(parameters.Modulus, parameters.Exponent);
    }
}
