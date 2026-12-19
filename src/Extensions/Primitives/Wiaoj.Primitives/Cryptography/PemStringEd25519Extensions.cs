using Wiaoj.Primitives.Cryptography.Asymmetric;

namespace Wiaoj.Primitives.Cryptography;

/// <summary>Parses RFC 8410 SubjectPublicKeyInfo PEM into Ed25519 public keys.</summary>
public static class PemStringEd25519Extensions {
    /// <summary>
    /// Parses an RFC 8410 SubjectPublicKeyInfo PEM block into an <see cref="Ed25519PublicKey"/>.
    /// </summary>
    /// <param name="pem">The PEM-encoded Ed25519 public key.</param>
    /// <returns>The parsed <see cref="Ed25519PublicKey"/> instance.</returns>
    /// <exception cref="FormatException">Thrown when <paramref name="pem"/> does not carry the expected PEM label, or the ASN.1 structure is malformed.</exception>
    /// <exception cref="NotSupportedException">Thrown when the encoded algorithm OID is not Ed25519.</exception>
    public static Ed25519PublicKey ToEd25519PublicKey(this PemString pem) {
        pem.EnsureLabel(PemLabel.PublicKey);

        byte[] der = pem.ToDerBytes();
        return Ed25519Asn.DecodeSubjectPublicKeyInfo(der);
    }
}
