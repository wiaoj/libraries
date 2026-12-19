using System.Security.Cryptography;
using Wiaoj.Primitives.Cryptography.Asymmetric;

namespace Wiaoj.Primitives.Cryptography;

/// <summary>Parses SubjectPublicKeyInfo PEM into ECDSA public keys.</summary>
public static class PemStringEcdsaExtensions {
    /// <summary>
    /// Parses a SubjectPublicKeyInfo PEM block into an <see cref="EcdsaPublicKey"/>.
    /// </summary>
    /// <param name="pem">The PEM-encoded ECDSA public key.</param>
    /// <returns>The parsed <see cref="EcdsaPublicKey"/> instance.</returns>
    /// <exception cref="FormatException">Thrown when <paramref name="pem"/> does not carry the expected PEM label.</exception>
    /// <exception cref="CryptographicException">Thrown when the PEM payload is not a valid EC SubjectPublicKeyInfo.</exception>
    /// <exception cref="NotSupportedException">Thrown when the encoded curve is not P-256, P-384, or P-521.</exception>
    public static EcdsaPublicKey ToEcdsaPublicKey(this PemString pem) {
        pem.EnsureLabel(PemLabel.PublicKey);

        using ECDsa ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(pem.Value);
        ECParameters parameters = ecdsa.ExportParameters(false);

        string curveName = EcdsaCurveOids.ToCurveName(parameters.Curve.Oid.Value);
        return EcdsaPublicKey.Create(curveName, Base64UrlString.FromBytes(parameters.Q.X!), Base64UrlString.FromBytes(parameters.Q.Y!));
    }
}
