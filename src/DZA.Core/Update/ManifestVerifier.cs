using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DZA.Core.Update;

public sealed record ManifestVerification(
    bool IsValid, string? Error, UpdateManifest? Manifest,
    TrustedKey? Signer = null, IReadOnlyList<string>? NewlyRevokedKeyIds = null)
{
    public static ManifestVerification Fail(string error) => new(false, error, null);
}

public sealed record ManifestExpectations(
    string Channel,
    SemanticVersion CurrentVersion,
    IReadOnlyList<TrustedKey> TrustedKeys,
    IReadOnlySet<string>? RevokedKeyIds = null,
    string Product = UpdateManifest.ProductId,
    string Os = "win",
    string Arch = "x64")
{
    /// <summary>Convenience for tests/tools: bare SPKI keys are treated as Production keys.</summary>
    public ManifestExpectations(string channel, SemanticVersion current, IReadOnlyList<string> productionKeysSpkiBase64)
        : this(channel, current, [.. productionKeysSpkiBase64.Select(k => Update.TrustedKeys.TryCreate(k, KeyPurpose.Production)).OfType<TrustedKey>()])
    {
    }
}

/// <summary>
/// Verifies update metadata. Authenticity comes from the ECDSA signature (not from the checksum,
/// which only proves integrity). Rejects wrong channel, malformed content, path-traversal file
/// names, non-GitHub-HTTPS URLs and (via <see cref="IsUpgrade"/>) downgrades.
/// </summary>
public static partial class ManifestVerifier
{
    public const int MaxManifestBytes = 256 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,199}$")]
    private static partial Regex SafeFileName();

    [GeneratedRegex(@"^[0-9a-f]{64}$")]
    private static partial Regex Sha256Hex();

    public static ManifestVerification Verify(
        ReadOnlySpan<byte> manifestBytes, ReadOnlySpan<byte> signature, ManifestExpectations expected)
    {
        if (manifestBytes.Length is 0 or > MaxManifestBytes)
        {
            return ManifestVerification.Fail("Manifest size is invalid.");
        }
        if (expected.TrustedKeys.Count == 0)
        {
            return ManifestVerification.Fail("No trusted update signing key is configured in this build.");
        }

        // Signature first: never parse (let alone trust) content from an unauthenticated document.
        var signer = FindSigner(manifestBytes, signature, expected.TrustedKeys);
        if (signer is null)
        {
            return ManifestVerification.Fail("Manifest signature is invalid.");
        }
        if (expected.RevokedKeyIds is not null && expected.RevokedKeyIds.Contains(signer.KeyId, StringComparer.OrdinalIgnoreCase))
        {
            return ManifestVerification.Fail("The signing key for this manifest has been revoked.");
        }
        // Key separation: only a Production key may authorise the Stable channel. A leaked development key
        // therefore cannot push anything to Stable users.
        if (signer.Purpose != KeyPurpose.Production &&
            string.Equals(expected.Channel, "stable", StringComparison.OrdinalIgnoreCase))
        {
            return ManifestVerification.Fail("The Stable channel requires a Production signing key.");
        }

        UpdateManifest? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize<UpdateManifest>(manifestBytes, JsonOptions);
        }
        catch (JsonException ex)
        {
            return ManifestVerification.Fail($"Manifest is not valid JSON: {ex.Message}");
        }
        if (manifest is null)
        {
            return ManifestVerification.Fail("Manifest is empty.");
        }

        var contentError = ValidateContent(manifest, expected);
        if (contentError is not null)
        {
            return ManifestVerification.Fail(contentError);
        }

        // Emergency revocation: honoured only from a Production signer, and a manifest can never revoke its own signer.
        var revoked = signer.Purpose == KeyPurpose.Production
            ? manifest.RevokedKeyIds.Where(id => id.Length == 16 && id.All(Uri.IsHexDigit))
                .Select(id => id.ToLowerInvariant())
                .Where(id => !string.Equals(id, signer.KeyId, StringComparison.OrdinalIgnoreCase))
                .Distinct().ToList()
            : [];
        return new ManifestVerification(true, null, manifest, signer, revoked);
    }

    /// <summary>Downgrade protection: only strictly newer versions are acceptable.</summary>
    public static bool IsUpgrade(UpdateManifest manifest, SemanticVersion current) =>
        SemanticVersion.TryParse(manifest.Version, out var v) && v > current;

    /// <summary>
    /// Ties the (unsigned) Velopack feed to the signed manifest: the package the feed offers must be
    /// exactly one the manifest vouches for.
    /// </summary>
    public static bool OfferMatchesManifest(UpdateManifest manifest, string fileName, string sha256Hex, string kind) =>
        manifest.Packages.Any(p =>
            string.Equals(p.FileName, fileName, StringComparison.Ordinal) &&
            string.Equals(p.Sha256, sha256Hex, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(p.Kind, kind, StringComparison.OrdinalIgnoreCase));

    private static TrustedKey? FindSigner(
        ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature, IReadOnlyList<TrustedKey> keys)
    {
        foreach (var key in keys)
        {
            try
            {
                using var ecdsa = ECDsa.Create();
                ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key.SpkiBase64), out _);
                if (ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256,
                        DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                {
                    return key;
                }
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
            {
                // A malformed configured key or signature simply does not verify.
            }
        }
        return null;
    }

    private static string? ValidateContent(UpdateManifest m, ManifestExpectations e)
    {
        if (m.SchemaVersion != UpdateManifest.CurrentSchemaVersion) return "Unsupported manifest schema.";
        if (!string.Equals(m.Product, e.Product, StringComparison.Ordinal)) return "Manifest is for a different product.";
        if (!string.Equals(m.Channel, e.Channel, StringComparison.OrdinalIgnoreCase)) return "Manifest is for a different update channel.";
        if (!SemanticVersion.TryParse(m.Version, out var version)) return "Manifest version is not valid semantic versioning.";

        var channelError = ChannelRules.Validate(e.Channel, version);
        if (channelError is not null) return channelError;

        if (m.ReleaseNotes.Length > 20_000) return "Release notes are too large.";
        if (m.ReleaseUrl.Length > 0 && !IsAllowedReleaseUrl(m.ReleaseUrl)) return "Release URL is not an allowed HTTPS GitHub URL.";
        if (m.Packages.Count is 0 or > 64) return "Manifest lists no usable packages.";

        foreach (var p in m.Packages)
        {
            if (!SafeFileName().IsMatch(p.FileName)) return "Package file name is unsafe.";
            if (!Sha256Hex().IsMatch(p.Sha256.ToLowerInvariant())) return "Package checksum is malformed.";
            if (p.Size <= 0 || p.Size > 2L * 1024 * 1024 * 1024) return "Package size is out of range.";
            if (p.Kind is not ("full" or "delta")) return "Package kind is unknown.";
        }

        if (!m.Packages.Any(p => p.Kind == "full" && p.Os == e.Os && p.Arch == e.Arch))
        {
            return "Manifest has no full package for this operating system and architecture.";
        }
        return null;
    }

    private static bool IsAllowedReleaseUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        uri.Scheme == Uri.UriSchemeHttps &&
        string.IsNullOrEmpty(uri.UserInfo) &&
        uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase);
}

/// <summary>Keeps channels honest: a Stable manifest can never carry a prerelease version, etc.</summary>
public static class ChannelRules
{
    public static string? Validate(string channel, SemanticVersion version) =>
        channel.ToLowerInvariant() switch
        {
            "stable" when version.IsPreRelease => "Stable channel cannot carry a prerelease version.",
            "beta" when !(version.IsPreRelease && version.PreRelease[0] == "beta") => "Beta channel requires a -beta.N version.",
            "developer" when !(version.IsPreRelease && version.PreRelease[0] == "dev") => "Developer channel requires a -dev.N version.",
            "stable" or "beta" or "developer" => null,
            _ => "Unknown update channel.",
        };
}
