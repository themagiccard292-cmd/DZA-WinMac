using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DZA.Core.Update;

public sealed record ManifestVerification(bool IsValid, string? Error, UpdateManifest? Manifest)
{
    public static ManifestVerification Fail(string error) => new(false, error, null);
}

public sealed record ManifestExpectations(
    string Channel,
    SemanticVersion CurrentVersion,
    IReadOnlyList<string> TrustedPublicKeysSpkiBase64,
    string Product = UpdateManifest.ProductId,
    string Os = "win",
    string Arch = "x64");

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
        if (expected.TrustedPublicKeysSpkiBase64.Count == 0)
        {
            return ManifestVerification.Fail("No trusted update signing key is configured in this build.");
        }

        // Signature first: never parse (let alone trust) content from an unauthenticated document.
        if (!SignatureMatchesAnyKey(manifestBytes, signature, expected.TrustedPublicKeysSpkiBase64))
        {
            return ManifestVerification.Fail("Manifest signature is invalid.");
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
        return contentError is null
            ? new ManifestVerification(true, null, manifest)
            : ManifestVerification.Fail(contentError);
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

    private static bool SignatureMatchesAnyKey(
        ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature, IReadOnlyList<string> keys)
    {
        foreach (var key in keys)
        {
            try
            {
                using var ecdsa = ECDsa.Create();
                ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
                if (ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256,
                        DSASignatureFormat.IeeeP1363FixedFieldConcatenation))
                {
                    return true;
                }
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException or ArgumentException)
            {
                // A malformed configured key or signature simply does not verify.
            }
        }
        return false;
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
