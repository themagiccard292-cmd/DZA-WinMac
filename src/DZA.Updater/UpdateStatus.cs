namespace DZA.Updater;

public enum UpdatePhase
{
    Idle,
    Checking,
    UpToDate,
    Available,
    Downloading,
    ReadyToInstall,
    Installing,
    Error,

    /// <summary>Not an installed build (portable/dev run): updates cannot be applied. Clearly reported, never faked.</summary>
    Unsupported,
}

public sealed record UpdateStatus(
    UpdatePhase Phase,
    string CurrentVersion,
    string? AvailableVersion = null,
    int ProgressPercent = 0,
    DateTimeOffset? LastCheckedUtc = null,
    string? Message = null,
    string? ReleaseNotes = null);
