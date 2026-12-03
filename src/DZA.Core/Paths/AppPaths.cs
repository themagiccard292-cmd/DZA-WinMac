namespace DZA.Core.Paths;

/// <summary>
/// Per-user data locations. User data is deliberately kept OUTSIDE the Velopack install
/// directory so updates, rollbacks and reinstalls never touch preferences.
/// </summary>
public sealed class AppPaths
{
    public const string DataFolderName = "DZAWinMacData";

    public AppPaths(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = Path.GetFullPath(root);
    }

    public string Root { get; }
    public string ConfigFile => Path.Combine(Root, "config.json");
    public string DockFile => Path.Combine(Root, "dock.json");
    public string ConfigBackupDirectory => Path.Combine(Root, "config-backups");
    public string LogDirectory => Path.Combine(Root, "logs");
    public string JournalFile => Path.Combine(Root, "state", "change-journal.json");
    public string StateDirectory => Path.Combine(Root, "state");
    public string UpdateStateFile => Path.Combine(Root, "state", "update-state.json");
    public string HealthFile => Path.Combine(Root, "state", "startup-health.json");
    public string DiagnosticsDirectory => Path.Combine(Root, "diagnostics");
    public string UpdateTransactionFile => Path.Combine(Root, "state", "update-transaction.json");
    public string KnownGoodDirectory => Path.Combine(Root, "state", "known-good");
    public string GuardDirectory => Path.Combine(Root, "state", "guard");

    public static AppPaths ForCurrentUser()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(local))
        {
            throw new InvalidOperationException("The per-user LocalApplicationData folder is unavailable.");
        }
        return new AppPaths(Path.Combine(local, DataFolderName));
    }

    public void EnsureCreated()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(LogDirectory);
        Directory.CreateDirectory(StateDirectory);
        Directory.CreateDirectory(ConfigBackupDirectory);
        Directory.CreateDirectory(DiagnosticsDirectory);
    }
}
