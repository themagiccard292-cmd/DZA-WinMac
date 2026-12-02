using System.Text.Json;
using DZA.Core.Changes;
using DZA.Core.Configuration;
using DZA.Core.Logging;
using DZA.Core.Paths;
using DZA.Glass;
using DZA.Platform.Win32.Display;
using DZA.Platform.Win32.Shell;

namespace DZA.Shell;

/// <summary>
/// Non-destructive environment check ("DZAWinMac.exe --selftest"). It reads state and creates (then disposes) a
/// GPU device and compiles the shader; it never changes any Windows setting. The report is written to the
/// diagnostics folder so testers can attach it to bug reports. Each check says whether it passed, failed, or
/// was NOT run - never "passed" without evidence.
/// </summary>
internal static class SelfTest
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public sealed record Check(string Name, string Result, string Detail);

    public static (string ReportPath, bool Failed) Run(AppPaths paths, IDiagnosticLog log)
    {
        var checks = new List<Check>();
        void Do(string name, Func<string> body)
        {
            try
            {
                checks.Add(new Check(name, "PASS", body()));
            }
            catch (Exception ex)
            {
                checks.Add(new Check(name, "FAIL", $"{ex.GetType().Name}: {ex.Message}"));
                log.Warn("selftest", $"{name} failed.", ex);
            }
        }

        Do("os", () => $"{Environment.OSVersion} ({System.Runtime.InteropServices.RuntimeInformation.OSDescription}), 64-bit={Environment.Is64BitOperatingSystem}");
        Do("data-folder-writable", () =>
        {
            paths.EnsureCreated();
            var probe = Path.Combine(paths.StateDirectory, "selftest.tmp");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return paths.Root;
        });
        Do("config-load", () =>
        {
            var r = new ConfigStore(paths.ConfigFile, paths.ConfigBackupDirectory, log).Load();
            return $"{r.Status}; taskbar={r.Config.Taskbar.Mode}; mode={r.Config.Glass.Mode}; sampling-consent={r.Config.Glass.DesktopSampling}";
        });
        Do("monitors", () =>
        {
            var all = MonitorEnumerator.GetAll();
            if (all.Count == 0)
            {
                throw new InvalidOperationException("No monitors reported.");
            }
            return string.Join("; ", all.Select(m => $"{m.Bounds.Width}x{m.Bounds.Height}@{m.Dpi}dpi{(m.IsPrimary ? " (primary)" : string.Empty)}"));
        });
        Do("taskbar-state-readable", () => $"state=0x{new Win32TaskbarState().GetState():X} (read only; not changed)");
        Do("recovery-exe-present", () =>
        {
            var exe = Path.Combine(AppContext.BaseDirectory, "dza-recover.exe");
            return File.Exists(exe) ? exe : throw new FileNotFoundException("dza-recover.exe missing", exe);
        });
        Do("shader-compile+gpu-device", () =>
        {
            var primary = MonitorEnumerator.Primary() ?? throw new InvalidOperationException("No primary monitor.");
            using var device = GlassDevice.Create(primary.Handle, log);
            using var pipeline = GlassPipeline.Create(device, log);
            return $"adapter='{device.AdapterName}', feature level {device.FeatureLevel}, software={device.IsSoftware}; Glass.hlsl compiled (vs_5_0, ps_5_0)";
        });
        Do("fullscreen-detector", () => FullscreenDetector.Describe());
        checks.Add(new Check("visual-fidelity", "NOT RUN", "Requires a human to look at the dock on a real display. This tool cannot judge it."));
        checks.Add(new Check("sampler", "NOT RUN", "Desktop sampling is exercised only when enabled from the tray menu."));

        var report = new
        {
            app = "DZA WinMac",
            version = BuildInfo.Version,
            timeUtc = DateTimeOffset.UtcNow,
            overall = checks.Any(c => c.Result == "FAIL") ? "FAIL" : "PASS (automated checks only)",
            checks,
        };
        var path = Path.Combine(paths.DiagnosticsDirectory, $"selftest-{DateTime.UtcNow:yyyyMMdd-HHmmss}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(report, Json));
        return (path, checks.Any(c => c.Result == "FAIL"));
    }
}
