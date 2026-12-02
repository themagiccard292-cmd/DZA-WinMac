namespace DZA.Core.Update;

public sealed record ManifestPackage
{
    /// <summary>Velopack package file name as uploaded to the release (no path components).</summary>
    public string FileName { get; init; } = string.Empty;
    public string Sha256 { get; init; } = string.Empty;
    public long Size { get; init; }

    /// <summary>"full" or "delta".</summary>
    public string Kind { get; init; } = "full";
    public string Os { get; init; } = "win";
    public string Arch { get; init; } = "x64";
}

/// <summary>
/// The trust anchor for updates. This small document is signed offline-style (ECDSA P-256) by the
/// release pipeline; clients only ever act on versions that appear in a manifest whose signature
/// verifies against a key embedded in the application.
/// </summary>
public sealed record UpdateManifest
{
    public const int CurrentSchemaVersion = 1;
    public const string ProductId = "DZAWinMac";

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public string Product { get; init; } = ProductId;
    public string Channel { get; init; } = "stable";
    public string Version { get; init; } = string.Empty;
    public DateTimeOffset PublishedUtc { get; init; }
    public string ReleaseNotes { get; init; } = string.Empty;
    public string ReleaseUrl { get; init; } = string.Empty;
    public List<ManifestPackage> Packages { get; init; } = [];

    /// <summary>
    /// Signing-key ids (see <see cref="TrustedKeys.ComputeKeyId"/>) that must no longer be trusted. Honoured only when
    /// the manifest is signed by a Production key, and never for the key that signed it.
    /// </summary>
    public List<string> RevokedKeyIds { get; init; } = [];
}
