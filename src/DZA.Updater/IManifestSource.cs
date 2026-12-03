namespace DZA.Updater;

/// <summary>Where signed update manifests come from. The signature check is the same whatever the transport.</summary>
public interface IManifestSource : IDisposable
{
    Task<SignedManifestBlob?> FetchLatestAsync(string channel, CancellationToken ct);
}

/// <summary>
/// Reads <c>update-manifest.{channel}.json</c> and <c>.sig</c> from a folder. Used only by the automated update/rollback
/// tests (activated by the test-hook environment variable); the manifest is still verified against the embedded public key.
/// </summary>
public sealed class DirectoryManifestSource(string directory) : IManifestSource
{
    public Task<SignedManifestBlob?> FetchLatestAsync(string channel, CancellationToken ct)
    {
        var manifest = Path.Combine(directory, $"update-manifest.{channel}.json");
        var signature = manifest + ".sig";
        if (!File.Exists(manifest) || !File.Exists(signature))
        {
            return Task.FromResult<SignedManifestBlob?>(null);
        }
        return Task.FromResult<SignedManifestBlob?>(
            new SignedManifestBlob(File.ReadAllBytes(manifest), File.ReadAllBytes(signature), "local"));
    }

    public void Dispose()
    {
        // nothing to release
    }
}
