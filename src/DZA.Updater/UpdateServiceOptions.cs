using DZA.Core.Update;
using DZA.Core.Configuration;

namespace DZA.Updater;

public sealed record UpdateServiceOptions
{
    public required string GitHubOwner { get; init; }
    public required string GitHubRepo { get; init; }
    public required string CurrentVersion { get; init; }

    /// <summary>Every trusted manifest-signing public key compiled into this build (supports rotation). Empty = updates disabled.</summary>
    public required IReadOnlyList<DZA.Core.Update.TrustedKey> TrustedKeys { get; init; }

    public required Func<UpdateConfig> Config { get; init; }

    /// <summary>True while a full-screen game/video/presentation is active: downloads and installs wait.</summary>
    public Func<bool> IsUserBusy { get; init; } = static () => false;

    /// <summary>Runtime-supplied credential for private repositories during development only. Never embedded in the binary.</summary>
    public Func<string?> TokenProvider { get; init; } = static () => Environment.GetEnvironmentVariable("DZA_UPDATE_TOKEN");

    public required string DataDirectory { get; init; }

    /// <summary>Where revoked key ids are remembered.</summary>
    public required string RevokedKeysFile { get; init; }
    public string[] RestartArguments { get; init; } = ["--after-update"];

    // Rollback support
    public required string TransactionFile { get; init; }
    public required string KnownGoodDirectory { get; init; }
    public required string ConfigFile { get; init; }
    public required string ConfigBackupDirectory { get; init; }

    /// <summary>Versions that were rolled back before; they are not offered again automatically.</summary>
    /// <summary>TEST ONLY: read manifests and packages from this folder instead of GitHub (signatures are still verified).</summary>
    public string? LocalFeedDirectory { get; init; }

    /// <summary>
    /// Makes a verified rollback snapshot of the RUNNING version (the shell supplies this because it needs Windows file
    /// links). Returns null when it cannot be done; the update is then not installed automatically.
    /// </summary>
    public Func<KnownGoodStore, KnownGoodStore.KnownGood?>? SnapshotRunningVersion { get; init; }

    public Func<string, bool> IsKnownBadVersion { get; init; } = static _ => false;

    /// <summary>Called right before the installer is asked to apply the update (the shell starts the independent guard here).</summary>
    public Action<DZA.Core.Update.UpdateTransaction>? OnBeforeApply { get; init; }
}
