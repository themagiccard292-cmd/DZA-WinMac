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
}
