using System.Diagnostics;
using DZA.Core.Changes;
using DZA.Core.Configuration;
using DZA.Core.Input;
using DZA.Core.Lifecycle;
using DZA.Core.Logging;
using DZA.Core.Paths;
using DZA.Core.Transactions;
using DZA.Core.Update;
using DZA.Platform.Win32.Shell;
using DZA.Platform.Win32.Windowing;
using DZA.Shell.Components;
using DZA.Updater;

namespace DZA.Shell;

/// <summary>Composition root and tray UI. Everything it starts can be undone by <see cref="ShutdownAsync"/>.</summary>
internal sealed partial class ShellApp : IDisposable
{
    private readonly AppPaths _paths;
    private readonly IDiagnosticLog _log;
    private readonly ConfigStore _configStore;
    private readonly ChangeJournal _journal;
    private readonly RecoveryCoordinator _recovery;
    private readonly StartupHealthTracker _health;
    private readonly HostWindow _host = new();
    private readonly bool _safeMode;
    private readonly WatchdogComponent _watchdog;
    private readonly GlassShellComponent _glass;
    private readonly SpotlightController _spotlight;
    private readonly ControlCenterController _controlCenter;
    private readonly LauncherController _launcher;
    private readonly MissionControlController _mission;
    private readonly WidgetsController _widgets;
    private readonly IconCache _iconCache = new();
    private readonly List<int> _featureKeys = [];
    private readonly ShellController _controller;
    private readonly UpdateService _updates;
    private readonly bool _canSaveConfig;
    private AppConfig _config;
    private System.Threading.Timer? _healthTimer;
    private readonly DateTimeOffset _startedUtc = DateTimeOffset.UtcNow;
    private string _lastResult = "Windows mode (nothing active).";

    public ShellApp(AppPaths paths, IDiagnosticLog log, bool safeMode, StartupVerdict verdict, string? smokeDirectory = null, string? startupNotice = null)
    {
        _paths = paths;
        _smokeDirectory = smokeDirectory;
        _startupNotice = startupNotice;
        _log = log;
        _safeMode = safeMode || verdict == StartupVerdict.CrashLoop;
        _journal = new ChangeJournal(paths.JournalFile, log);
        _recovery = new RecoveryCoordinator(_journal, Win32Restorers.All(), new SystemProcessProbe(), log);
        _health = new StartupHealthTracker(paths.HealthFile);

        _configStore = new ConfigStore(paths.ConfigFile, paths.ConfigBackupDirectory, log);
        var loaded = _configStore.Load();
        _config = loaded.Config;
        _canSaveConfig = loaded.CanSave;
        foreach (var note in loaded.Notes)
        {
            log.Info("config", note);
        }

        _watchdog = new WatchdogComponent(_config.Shortcuts.EmergencyRestore, () => _host.Post(OnEmergency), log);
        _glass = new GlassShellComponent(_host, () => _config, log);
        _spotlight = new SpotlightController(_glass);
        _glass.SearchRequested = () => _host.Post(_spotlight.Toggle);
        _widgets = new WidgetsController(_glass);
        _controlCenter = new ControlCenterController(_glass, SetDarkMode);
        _glass.ControlCenterRequested = () => _host.Post(() => { _widgets.Hide(); _controlCenter.Toggle(); });
        _launcher = new LauncherController(_glass, _iconCache);
        _glass.LauncherRequested = () => _host.Post(_launcher.Toggle);
        _mission = new MissionControlController(_glass, _iconCache);
        _glass.MissionControlRequested = () => _host.Post(_mission.Toggle);
        _glass.SettingsRequested = () => _host.Post(() => { _widgets.Hide(); _controlCenter.Hide(); Settings.Show(); });
        _glass.ClockRequested = () => _host.Post(() => { _controlCenter.Hide(); _widgets.Toggle(); });
        var taskbar = new TaskbarComponent(() => _config.Taskbar.Mode, _journal,
            new TaskbarAutoHideChange(new Win32TaskbarState()), log, () => _watchdog.IsArmed);
        // Order: watchdog first (precondition), dock visible, taskbar hidden last. Disabled in reverse.
        _controller = new ShellController([_watchdog, _glass, taskbar], log);
        _controller.StateChanged += _ => _host.Post(RefreshTooltip);

        _updates = new UpdateService(new UpdateServiceOptions
        {
            GitHubOwner = BuildInfo.GitHubOwner,
            GitHubRepo = BuildInfo.GitHubRepo,
            CurrentVersion = BuildInfo.Version,
            TrustedKeys = BuildInfo.LoadTrustedUpdateKeys(log),
            RevokedKeysFile = Path.Combine(paths.StateDirectory, "revoked-signing-keys.json"),
            Config = () => _config.Update,
            IsUserBusy = FullscreenDetector.IsFullscreenOrPresenting,
            DataDirectory = paths.StateDirectory,
            TransactionFile = paths.UpdateTransactionFile,
            KnownGoodDirectory = paths.KnownGoodDirectory,
            ConfigFile = paths.ConfigFile,
            ConfigBackupDirectory = paths.ConfigBackupDirectory,
            IsKnownBadVersion = _health.IsKnownBad,
            LocalFeedDirectory = TestHooks.Enabled ? Environment.GetEnvironmentVariable("DZA_TEST_FEED_DIR") : null,
            OnBeforeApply = tx => UpdateLifecycle.LaunchGuard(paths, log, tx),
            SnapshotRunningVersion = store => UpdateLifecycle.SnapshotRunningVersion(store, log),
        }, log);
        _updates.StatusChanged += _ => _host.Post(RefreshTooltip);
        _updates.AutoInstallRequested += () => _host.Post(() => _ = InstallUpdateAsync());
        _crashLoop = verdict == StartupVerdict.CrashLoop;
    }

    private readonly bool _crashLoop;
    private readonly string? _startupNotice;

    public int Run()
    {
        _host.SessionEnding += () => _ = ShutdownAsync(quit: false);
        _host.DisplayChanged += () => _log.Info("display", "Display configuration changed.");
        _host.ShowTrayIcon(TooltipText(), AppIcon.LoadFromCurrentExecutable(), BuildMenu);

        var toggle = KeyChord.TryParse(_config.Shortcuts.ToggleEnvironment, out var chord)
            ? _host.RegisterHotKey(chord, () => _ = ToggleAsync())
            : null;
        if (toggle is { Registered: false })
        {
            _log.Warn("hotkey", $"Toggle hotkey {toggle.Chord} unavailable (error {toggle.Win32Error}); use the tray menu.");
        }

        if (_startupNotice is not null)
        {
            _lastResult = _startupNotice;
            _log.Warn("startup", _startupNotice);
            _host.Post(() => Dialogs.Info("DZA WinMac", _startupNotice));
        }
        if (_crashLoop)
        {
            _lastResult = "Repeated failed starts were detected, so the environment was NOT started. Windows is untouched. Use 'Reset and try again' to retry.";
            _log.Warn("startup", _lastResult);
        }
        else if (_smokeDirectory is not null)
        {
            _ = Task.Run(RunSmokeAsync);
        }
        else if (_config.General.EnvironmentEnabled && !_safeMode)
        {
            _host.Post(() => _ = EnableAsync());
        }

        // Mark the launch healthy once it has run stably.
        _healthTimer = new System.Threading.Timer(_ => MarkHealthyAndCommit(), null, TimeSpan.FromSeconds(TestHooks.HealthySeconds), Timeout.InfiniteTimeSpan);
        _updates.Start();
        RefreshTooltip();
        return UiThread.Run();
    }

    private async Task EnableAsync()
    {
        var result = await _controller.EnableAsync().ConfigureAwait(true);
        _lastResult = result.Success
            ? $"macOS mode active. Components: {string.Join(", ", result.EnabledComponents)}." +
              (result.SkippedComponents.Count > 0 ? $" Skipped (degraded): {string.Join(", ", result.SkippedComponents)}." : string.Empty)
            : $"Could not start ({result.FailedComponent}: {result.Error}). Windows is unchanged.";
        _log.Info("shell", _lastResult);
        Persist(c => c with { General = c.General with { EnvironmentEnabled = result.Success } });
        if (result.Success)
        {
            RegisterFeatureKeys();
        }
        _host.Post(RefreshTooltip);
    }

    /// <summary>Feature shortcuts are held only while macOS mode is on, so other applications keep these chords otherwise.</summary>
    private void RegisterFeatureKeys()
    {
        UnregisterFeatureKeys();
        void Add(string text, Action action)
        {
            if (KeyChord.TryParse(text, out var chord))
            {
                var r = _host.RegisterHotKey(chord, () => _host.Post(action));
                if (r.Registered)
                {
                    _featureKeys.Add(r.Id);
                }
                else
                {
                    _log.Warn("hotkey", $"Shortcut {r.Chord} unavailable (error {r.Win32Error}); use the menu bar instead.");
                }
            }
        }
        Add(_config.Shortcuts.Spotlight, _spotlight.Toggle);
        Add(_config.Shortcuts.Launcher, _launcher.Toggle);
        Add(_config.Shortcuts.MissionControl, _mission.Toggle);
        Add(_config.Shortcuts.ShowDesktop, _mission.ToggleShowDesktop);
    }

    private void UnregisterFeatureKeys()
    {
        foreach (var id in _featureKeys)
        {
            _host.UnregisterHotKey(id);
        }
        _featureKeys.Clear();
    }

    private async Task DisableAsync()
    {
        UnregisterFeatureKeys();
        _spotlight.Hide();
        _controlCenter.Hide();
        _launcher.Hide();
        _mission.Hide();
        _settings?.Hide();
        _widgets.Hide();
        await _controller.DisableAsync().ConfigureAwait(true);
        _lastResult = "Windows mode (everything restored).";
        Persist(c => c with { General = c.General with { EnvironmentEnabled = false } });
        _host.Post(RefreshTooltip);
    }

    private Task ToggleAsync() => _controller.State == ShellState.Active ? DisableAsync() : EnableAsync();

    private void OnEmergency()
    {
        _log.Warn("shell", "Emergency restore requested; returning to Windows mode.");
        _ = DisableAsync();
    }

    private async Task InstallUpdateAsync()
    {
        await _updates.InstallAndRestartAsync(async () =>
        {
            await _controller.DisableAsync().ConfigureAwait(true);
            _watchdog.Dispose();
        }).ConfigureAwait(true);
    }

    private void MarkHealthyAndCommit()
    {
        _health.MarkHealthy();
        UpdateLifecycle.CommitIfPending(_paths, _log);
    }

    private async Task ShutdownAsync(bool quit)
    {
        if (DateTimeOffset.UtcNow - _startedUtc > TimeSpan.FromSeconds(10))
        {
            MarkHealthyAndCommit();   // a clean exit after running a while counts as healthy (a crash never gets here)
        }
        try
        {
            await _controller.DisableAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _log.Error("shell", "Disable during shutdown failed; the watchdog and recovery tool can still restore.", ex);
        }
        _host.UnregisterAllHotKeys();
        _host.RemoveTrayIcon();
        if (quit)
        {
            UiThread.Quit();
        }
    }

    private void Persist(Func<AppConfig, AppConfig> change)
    {
        _config = change(_config);
        if (!_canSaveConfig)
        {
            return;
        }
        try
        {
            _configStore.Save(_config);
        }
        catch (Exception ex)
        {
            _log.Warn("config", "Could not save settings.", ex);
        }
    }

    private IReadOnlyList<TrayMenuItem> BuildMenu()
    {
        var active = _controller.State == ShellState.Active;
        var st = _updates.Status;
        var items = new List<TrayMenuItem>
        {
            new($"DZA WinMac {BuildInfo.Version}", Enabled: false),
            new(active ? "Switch to Windows mode" : "Switch to macOS mode", () => _ = ToggleAsync()),
            new("Settings…", () => Settings.Show(), Enabled: active),
            TrayMenuItem.Separator,
            new("Auto-hide Windows taskbar in macOS mode", () =>
                {
                    var next = _config.Taskbar.Mode == TaskbarMode.AutoHide ? TaskbarMode.Compatibility : TaskbarMode.AutoHide;
                    Persist(c => c with { Taskbar = c.Taskbar with { Mode = next } });
                    Dialogs.Info("DZA WinMac", "The taskbar setting applies the next time you switch to macOS mode.");
                }, Checked: _config.Taskbar.Mode == TaskbarMode.AutoHide),
            new("Glass: Maximum Fidelity (samples desktop; hidden from screenshots)", () => SetMode(RenderingMode.MaximumFidelity), Checked: _config.Glass.Mode == RenderingMode.MaximumFidelity),
            new("Glass: Compatibility (no capture; screenshot-safe)", () => SetMode(RenderingMode.Compatibility), Checked: _config.Glass.Mode == RenderingMode.Compatibility),
            new("Glass: Performance (lightweight; gaming/low-end)", () => SetMode(RenderingMode.Performance), Checked: _config.Glass.Mode == RenderingMode.Performance),
            new($"Appearance: {_config.Appearance.Mode} (click to change)", CycleAppearance),
            TrayMenuItem.Separator,
            new(UpdateMenuText(st), () => _ = _updates.CheckNowAsync()),
        };
        if (_updates.IsReadyToInstall)
        {
            items.Add(new($"Install {st.AvailableVersion} and restart", () => _ = InstallUpdateAsync()));
        }
        else if (st.Phase == UpdatePhase.Available)
        {
            items.Add(new($"Download {st.AvailableVersion}", () => _ = _updates.DownloadPendingAsync()));
        }
        items.Add(TrayMenuItem.Separator);
        if (_crashLoop)
        {
            items.Add(new("Reset and try again", () => { _health.Reset(); Dialogs.Info("DZA WinMac", "Reset. Restart DZA WinMac to try again."); }));
        }
        items.Add(new("Run self-test (no changes to Windows)", RunSelfTest));
        items.Add(new("Open logs folder", () => OpenFolder(_paths.LogDirectory)));
        items.Add(new("Open data folder", () => OpenFolder(_paths.Root)));
        items.Add(new("Emergency: restore Windows now", EmergencyRestoreNow));
        items.Add(new("About / status", ShowStatus));
        items.Add(TrayMenuItem.Separator);
        items.Add(new("Quit (restores Windows first)", () => _ = ShutdownAsync(quit: true)));
        return items;
    }

    private static string UpdateMenuText(UpdateStatus s) => s.Phase switch
    {
        UpdatePhase.Checking => "Checking for updates...",
        UpdatePhase.Downloading => $"Downloading update {s.ProgressPercent}%",
        UpdatePhase.ReadyToInstall => $"Update {s.AvailableVersion} ready",
        UpdatePhase.Unsupported => "Updates: not available in this build (details in About)",
        UpdatePhase.Error => "Check for updates (last attempt failed)",
        _ => "Check for updates",
    };

    private void SetMode(RenderingMode mode)
    {
        if (mode == RenderingMode.MaximumFidelity && !_config.Glass.DesktopSampling)
        {
            const string Consent =
                "Maximum Fidelity lets the glass bend and blur what is really behind it.\n\n" +
                "- Pixels are copied inside your graphics card only. They are never saved, recorded, uploaded or read by the CPU.\n" +
                "- Protected (DRM) content stays protected, and the lock screen / UAC prompt are never captured.\n" +
                "- It pauses automatically for full-screen apps and can be switched off any time.\n" +
                "- LIMITATION: while it is on, the dock is hidden from screenshots, screen recordings and screen sharing.\n\n" +
                "Turn it on?";
            if (!Dialogs.Confirm("Maximum Fidelity", Consent))
            {
                Persist(c => c with { Glass = c.Glass with { DesktopSamplingPromptAnswered = true } });
                return;
            }
            Persist(c => c with { Glass = c.Glass with { DesktopSampling = true, DesktopSamplingPromptAnswered = true } });
        }
        Persist(c => c with { Glass = c.Glass with { Mode = mode } });
        _glass.ApplyConfig();
    }

    /// <summary>Explicit dark / light choice from Control Center (overrides "follow Windows").</summary>
    private void SetDarkMode(bool dark)
    {
        Persist(c => c with { Appearance = c.Appearance with { Mode = dark ? AppearanceMode.Dark : AppearanceMode.Light } });
        _glass.ApplyConfig();
    }

    private void CycleAppearance()
    {
        var next = _config.Appearance.Mode switch
        {
            AppearanceMode.Auto => AppearanceMode.Light,
            AppearanceMode.Light => AppearanceMode.Dark,
            _ => AppearanceMode.Auto,
        };
        Persist(c => c with { Appearance = c.Appearance with { Mode = next } });
        _glass.ApplyConfig();
    }

    private void RunSelfTest()
    {
        _ = Task.Run(() =>
        {
            var (path, _) = SelfTest.Run(_paths, _log);
            _host.Post(() =>
            {
                Dialogs.Info("DZA WinMac self-test", $"Report written to:\n{path}\n\nIt checks the environment only. Whether the dock LOOKS right is for you to judge.");
                OpenFolder(_paths.DiagnosticsDirectory);
            });
        });
    }

    private void EmergencyRestoreNow()
    {
        _ = DisableAsync().ContinueWith(_ =>
        {
            var report = _recovery.RecoverIfNeeded(force: true);
            _log.Info("recovery", report.AllRestored ? "Restore verified." : "Restore incomplete; run dza-recover.exe.");
        }, TaskScheduler.Default);
    }

    private void ShowStatus()
    {
        var st = _updates.Status;
        Dialogs.Info("DZA WinMac status",
            $"Version {BuildInfo.Version}\nState: {_controller.State}\n{_lastResult}\n\n" +
            $"GPU: {_glass.AdapterName}{(_glass.IsSoftwareRendering ? " (SOFTWARE - reduced quality)" : string.Empty)}\n" +
            $"Glass: {_glass.CurrentPlan.Summary}\n" +
            $"Frames rendered: {_glass.FramesRendered}\nSampler: {_glass.SamplerStatus?.ToString() ?? "off"}\n\n" +
            $"Updates: {st.Phase}{(st.Message is null ? string.Empty : " - " + st.Message)}\n" +
            $"Data: {_paths.Root}");
    }

    private static void OpenFolder(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception)
        {
            // Opening a folder is a convenience only.
        }
    }

    private string TooltipText() => $"DZA WinMac - {(_controller.State == ShellState.Active ? "macOS mode" : "Windows mode")}";

    private void RefreshTooltip() => _host.UpdateTooltip(TooltipText());

    public void Dispose()
    {
        _healthTimer?.Dispose();
        _updates.Dispose();
        _watchdog.Dispose();
        _widgets.Dispose();
        _mission.Dispose();
        _settings?.Dispose();
        _launcher.Dispose();
        _controlCenter.Dispose();
        _spotlight.Dispose();
        _glass.Dispose();
        _controller.Dispose();
        _host.Dispose();
    }
}
