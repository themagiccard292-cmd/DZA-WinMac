using System.Security.Cryptography;

namespace DZA.Core.Update;

/// <summary>
/// Used by the release tooling only. The PRIVATE key never ships in the application and is only
/// ever supplied to CI through an encrypted GitHub Actions secret.
/// </summary>
public static class ManifestSigner
{
    public static (string PrivateKeyPkcs8Base64, string PublicKeySpkiBase64) GenerateKeyPair()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (Convert.ToBase64String(ecdsa.ExportPkcs8PrivateKey()),
                Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo()));
    }

    public static byte[] Sign(ReadOnlySpan<byte> manifestBytes, string privateKeyPkcs8Base64)
    {
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportPkcs8PrivateKey(Convert.FromBase64String(privateKeyPkcs8Base64), out _);
        return ecdsa.SignData(manifestBytes, HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }
}
