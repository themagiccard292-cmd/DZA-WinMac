using DZA.Core.Lifecycle;
using DZA.Core.Logging;
using DZA.Core.Configuration;
using DZA.Platform.Win32.Shell;
using DZA.Platform.Win32.Windowing;
using DZA.Shell.Components;
using DZA.Updater;

namespace DZA.Shell;

internal sealed partial class ShellApp
{
    private SettingsController? _settings;

    private SettingsController Settings => _settings ??= new SettingsController(_glass, new SettingsBackend(this));

    private sealed class SettingsBackend(ShellApp app) : ISettingsBackend
    {
        public AppConfig Config => app._config;
        public bool EnvironmentActive => app._controller.State == ShellState.Active;
        public string VersionText => $"DZA WinMac {BuildInfo.Version}";
        public string UpdateStatusText => UpdateMenuText(app._updates.Status);
        public string LogDirectory => app._paths.LogDirectory;
        public bool AutoStartEnabled => AutoStart.IsEnabled();

        public void Update(Func<AppConfig, AppConfig> change)
        {
            app.Persist(change);
            app._glass.ApplyConfig();
        }

        public void SetGlassMode(RenderingMode mode) => app.SetMode(mode);

        public void SetEnvironment(bool active)
        {
            if (active)
            {
                _ = app.EnableAsync();
            }
            else
            {
                _ = app.DisableAsync();
            }
        }

        public void SetAutoStart(bool enabled)
        {
            if (AutoStart.Set(enabled))
            {
                app.Persist(c => c with { General = c.General with { StartWithWindows = enabled } });
            }
        }

        public void CheckForUpdates() => _ = app._updates.CheckNowAsync();
        public void EmergencyRestore() => app.EmergencyRestoreNow();
        public void ResetDock() => app._glass.ResetDock();
    }
}
