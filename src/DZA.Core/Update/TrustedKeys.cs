using System.Security.Cryptography;

namespace DZA.Core.Update;

public enum KeyPurpose
{
    /// <summary>Signs Stable (and optionally pre-release) manifests. Kept in the most protected secret store.</summary>
    Production,

    /// <summary>Signs Beta/Developer manifests only. A leak of this key can never affect Stable builds.</summary>
    Development,
}

/// <param name="KeyId">First 16 hex characters of SHA-256 over the public key (SPKI). Safe to publish; used for revocation.</param>
public sealed record TrustedKey(string KeyId, string SpkiBase64, KeyPurpose Purpose);

/// <summary>
/// The set of public keys compiled into a build. File format (one per line, '#' comments):
/// <code>
/// prod  MFkwEwYHKoZIzj0C...
/// dev   MFkwEwYHKoZIzj0C...
/// </code>
/// Rotation = ship a build that trusts the old AND the new key, move signing to the new key, then drop the old one.
/// A Stable build should embed only <c>prod</c> keys (the release pipeline strips <c>dev</c> lines).
/// </summary>
public static class TrustedKeys
{
    public static string ComputeKeyId(string spkiBase64)
    {
        var hash = SHA256.HashData(Convert.FromBase64String(spkiBase64));
        return Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
    }

    public static TrustedKey Create(string spkiBase64, KeyPurpose purpose) =>
        new(ComputeKeyId(spkiBase64), spkiBase64, purpose);

    /// <summary>Like <see cref="Create"/> but returns null for text that is not Base64 (never throws).</summary>
    public static TrustedKey? TryCreate(string spkiBase64, KeyPurpose purpose)
    {
        try
        {
            return Create(spkiBase64, purpose);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>Parses the key file; malformed lines are reported rather than silently trusted.</summary>
    public static IReadOnlyList<TrustedKey> Parse(IEnumerable<string> lines, out IReadOnlyList<string> problems)
    {
        var keys = new List<TrustedKey>();
        var errors = new List<string>();
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }
            var parts = line.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || !TryPurpose(parts[0], out var purpose))
            {
                errors.Add($"Ignored malformed key line (expected 'prod <key>' or 'dev <key>').");
                continue;
            }
            try
            {
                using var ecdsa = ECDsa.Create();
                ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(parts[1]), out _);
                keys.Add(Create(parts[1], purpose));
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException)
            {
                errors.Add("Ignored a key that is not a valid ECDSA public key.");
            }
        }
        problems = errors;
        return keys;
    }

    public static IReadOnlyList<TrustedKey> Parse(IEnumerable<string> lines) => Parse(lines, out _);

    private static bool TryPurpose(string text, out KeyPurpose purpose)
    {
        switch (text.ToLowerInvariant())
        {
            case "prod" or "production":
                purpose = KeyPurpose.Production;
                return true;
            case "dev" or "development":
                purpose = KeyPurpose.Development;
                return true;
            default:
                purpose = default;
                return false;
        }
    }
}
