using System.Text.Json;
using DZA.Core.Configuration;
using DZA.Core.Lifecycle;
using DZA.Core.Logging;
using DZA.Glass;
using DZA.Platform.Win32.Shell;
using DZA.Platform.Win32.Windowing;

namespace DZA.Shell;

/// <summary>
/// Automated end-to-end smoke test of the REAL app on a real Windows session (used by CI on a hosted Windows VM, and
/// runnable by testers: <c>DZAWinMac.exe --smoke DIR</c>). It drives the actual controller, watchdog, taskbar change,
/// Direct3D renderer and sampler, records what really happened, and never claims visual correctness: screenshots are
/// taken by tests/windows/smoke.ps1 through a file handshake. A hosted VM has no real GPU, so this is not hardware
/// validation.
/// </summary>
internal sealed partial class ShellApp
{
    private readonly string? _smokeDirectory;
    private static readonly JsonSerializerOptions SmokeJson = new() { WriteIndented = true };

    private sealed record Step(string Name, bool Passed, string Detail);

    private async Task RunSmokeAsync()
    {
        var steps = new List<Step>();
        var dir = _smokeDirectory!;
        Directory.CreateDirectory(dir);
        object? dock = null;
        object? menubar = null;

        void Add(string name, bool ok, string detail)
        {
            steps.Add(new Step(name, ok, detail));
            _log.Info("smoke", $"{(ok ? "PASS" : "FAIL")} {name}: {detail}");
        }

        async Task Handshake(string phase)
        {
            File.WriteAllText(Path.Combine(dir, $"phase-{phase}.ready"), "ready");
            var done = Path.Combine(dir, $"phase-{phase}.done");
            for (var i = 0; i < 300 && !File.Exists(done); i++)
            {
                await Task.Delay(100).ConfigureAwait(false);
            }
        }

        bool JournalClean()
        {
            _journal.Reload();
            return !_journal.HasPending;
        }

        var taskbar = new Win32TaskbarState();
        try
        {
            var workBefore = DZA.Platform.Win32.Shell.AppBarReservation.WorkArea();
            var original = taskbar.GetState();
            Add("original-taskbar-state", true, $"0x{original:X}");
            await Handshake("baseline").ConfigureAwait(false);

            // ---- Compatibility mode (no capture) -----------------------------------------------------------
            _config = _config with
            {
                Glass = _config.Glass with { Mode = RenderingMode.Compatibility },
                Taskbar = new TaskbarConfig { Mode = TaskbarMode.Compatibility },   // keep the taskbar constant for screenshot comparison
            };
            var r = await _controller.EnableAsync().ConfigureAwait(false);
            Add("enable-compatibility", r.Success, r.Success ? string.Join(", ", r.EnabledComponents) + (r.SkippedComponents.Count > 0 ? " | skipped: " + string.Join(", ", r.SkippedComponents) : string.Empty) : $"{r.FailedComponent}: {r.Error}");
            await Task.Delay(1500).ConfigureAwait(false);
            Add("window-visible", _glass.IsWindowVisible, $"bounds={_glass.WindowBounds}");
            Add("frames-rendered", _glass.FramesRendered > 0, $"frames={_glass.FramesRendered}");
            Add("adapter", true, $"{_glass.AdapterName} software={_glass.IsSoftwareRendering}");

            // Real Dock: entries from the pinned defaults + running apps, and real icons pulled from the shell.
            var winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var notepadIcon = DZA.Platform.Win32.Shell.IconExtractor.Extract(Path.Combine(winDir, "notepad.exe"), 128);
            var explorerIcon = DZA.Platform.Win32.Shell.IconExtractor.Extract(Path.Combine(winDir, "explorer.exe"), 128);
            Add("icon-extract", notepadIcon is { Length: 128 * 128 * 4 } && explorerIcon is { Length: 128 * 128 * 4 } && notepadIcon.Any(b => b != 0),
                $"notepad={(notepadIcon?.Length ?? 0)} bytes, explorer={(explorerIcon?.Length ?? 0)} bytes");
            for (var i = 0; i < 20 && _glass.DockIconsLoaded == 0; i++)
            {
                await Task.Delay(250).ConfigureAwait(false);
            }
            Add("dock-entries", _glass.DockEntries >= 1, $"entries={_glass.DockEntries} running={_glass.DockRunning} icons-loaded={_glass.DockIconsLoaded}");
            Add("dock-icons-loaded", _glass.DockIconsLoaded >= 1, $"icons-loaded={_glass.DockIconsLoaded} of {_glass.DockEntries}");
            // Menu bar: real text rasterised by GDI, composited on the GPU, with space reserved through the appbar API.
            using (var probe = new DZA.Platform.Win32.Rendering.TextCanvas(200, 40))
            {
                probe.DrawText("Hello 12:34", "Segoe UI", 13, 400, 4, 4, 0xFFFFFF);
                var lit = 0;
                for (var i = 3; i < probe.Pixels.Length; i += 4)
                {
                    if (probe.Pixels[i] != 0)
                    {
                        lit++;
                    }
                }
                Add("text-rasterizer", lit > 40, $"{lit} pixels lit for a sample string");
            }
            for (var i = 0; i < 20 && _glass.MenuBarPixels == 0; i++)
            {
                await Task.Delay(250).ConfigureAwait(false);
            }
            Add("menubar-visible", _glass.MenuBarVisible, $"bounds={_glass.MenuBarBounds}");
            Add("menubar-text", _glass.MenuBarPixels > 200, $"{_glass.MenuBarPixels} text pixels; {_glass.MenuBarSummary}");
            var workNow = DZA.Platform.Win32.Shell.AppBarReservation.WorkArea();
            Add("menubar-reserves-space", _glass.MenuBarReservesSpace && workNow.Top > workBefore.Top,
                $"work area top {workBefore.Top} -> {workNow.Top} (reserved={_glass.MenuBarReservesSpace})");
            if (_glass.MenuBarBounds is { } mb)
            {
                menubar = new { mb.X, mb.Y, mb.Width, mb.Height };
            }
            // Spotlight: opened programmatically (global key delivery is checked by a human), then a real query is run.
            var tcs = new TaskCompletionSource();
            _host.Post(() => { _spotlight.Show(); _spotlight.TypeForTesting("12*(3+4)"); tcs.SetResult(); });
            await tcs.Task.ConfigureAwait(false);
            await Task.Delay(800).ConfigureAwait(false);
            Add("spotlight-window", _spotlight.WindowVisible, $"visible={_spotlight.WindowVisible}");
            var top = _spotlight.Results.Count > 0 ? _spotlight.Results[0] : null;
            Add("spotlight-calculator", top is { Kind: DZA.Core.Search.ResultKind.Calculation, Title: "84" }, $"first result: {top?.Kind} {top?.Title}");
            Add("spotlight-index", _spotlight.IndexedCount > 0, $"{_spotlight.IndexedCount} apps/files indexed");
            var tcs2 = new TaskCompletionSource();
            _host.Post(() => { _spotlight.Hide(); tcs2.SetResult(); });
            await tcs2.Task.ConfigureAwait(false);
            Add("spotlight-closes", !_spotlight.WindowVisible, "hidden again");
            // Control Center: opened programmatically; radios/audio/media are read from the real system (a VM usually has none).
            var tcs3 = new TaskCompletionSource();
            _host.Post(() => { _controlCenter.Show(); tcs3.SetResult(); });
            await tcs3.Task.ConfigureAwait(false);
            await Task.Delay(1500).ConfigureAwait(false);
            Add("controlcenter-window", _controlCenter.WindowVisible, $"visible={_controlCenter.WindowVisible}");
            Add("controlcenter-state", true, _controlCenter.Summary);
            var tcs4 = new TaskCompletionSource();
            _host.Post(() => { _controlCenter.Hide(); tcs4.SetResult(); });
            await tcs4.Task.ConfigureAwait(false);
            Add("controlcenter-closes", !_controlCenter.WindowVisible, "hidden again");
            // Wallpaper backdrop: decode a generated picture with the same code path used for the user's wallpaper.
            {
                var bmp = Path.Combine(Path.GetTempPath(), "dza-smoke-wallpaper.bmp");
                const int bw = 64, bh = 48;
                var data = new byte[54 + (bw * bh * 3)];
                data[0] = (byte)'B'; data[1] = (byte)'M';
                BitConverter.GetBytes(data.Length).CopyTo(data, 2);
                BitConverter.GetBytes(54).CopyTo(data, 10);
                BitConverter.GetBytes(40).CopyTo(data, 14);
                BitConverter.GetBytes(bw).CopyTo(data, 18);
                BitConverter.GetBytes(bh).CopyTo(data, 22);
                data[26] = 1; data[28] = 24;
                for (var y = 0; y < bh; y++)
                {
                    for (var x = 0; x < bw; x++)
                    {
                        var i = 54 + (((y * bw) + x) * 3);
                        data[i] = (byte)(x * 4); data[i + 1] = (byte)(y * 5); data[i + 2] = 200;
                    }
                }
                File.WriteAllBytes(bmp, data);
                var image = await DZA.Platform.Win32.Shell.WallpaperLoader.LoadAsync(bmp, 10, 320, 200).ConfigureAwait(false);
                var lit = image is not null && image.Bgra.Any(b => b > 20);
                Add("wallpaper-decode", image is { Width: 320, Height: 200 } && lit, $"{image?.Width}x{image?.Height}, non-black={lit}");
                File.Delete(bmp);
            }
            for (var i = 0; i < 20 && _glass.WallpaperState == "not checked"; i++)
            {
                await Task.Delay(250).ConfigureAwait(false);
            }
            Add("wallpaper-backdrop", true, _glass.WallpaperState);
            // Launcher: opened programmatically, filtered by a query, closed.
            var tcs5 = new TaskCompletionSource();
            _host.Post(() => { _launcher.Show(); tcs5.SetResult(); });
            await tcs5.Task.ConfigureAwait(false);
            await Task.Delay(1500).ConfigureAwait(false);
            Add("launcher-window", _launcher.WindowVisible, $"visible={_launcher.WindowVisible}");
            Add("launcher-apps", _launcher.AppCount > 0, $"{_launcher.AppCount} applications listed, {_launcher.PageCount} page(s)");
            var tcs6 = new TaskCompletionSource();
            _host.Post(() => { _launcher.TypeForTesting("zzqxv"); tcs6.SetResult(); });
            await tcs6.Task.ConfigureAwait(false);
            Add("launcher-filter", _launcher.FilteredCount == 0, $"{_launcher.FilteredCount} match a nonsense query");
            var tcs7 = new TaskCompletionSource();
            _host.Post(() => { _launcher.Hide(); tcs7.SetResult(); });
            await tcs7.Task.ConfigureAwait(false);
            Add("launcher-closes", !_launcher.WindowVisible, "hidden again");
            // Mission Control: opened programmatically; one card per open window (the CI desktop has few windows).
            var tcs8 = new TaskCompletionSource();
            _host.Post(() => { _mission.Show(); tcs8.SetResult(); });
            await tcs8.Task.ConfigureAwait(false);
            await Task.Delay(1000).ConfigureAwait(false);
            Add("mission-window", _mission.WindowVisible, $"visible={_mission.WindowVisible}");
            Add("mission-cards", true, $"{_mission.CardCount} window card(s)");
            var tcs9 = new TaskCompletionSource();
            _host.Post(() => { _mission.Hide(); tcs9.SetResult(); });
            await tcs9.Task.ConfigureAwait(false);
            Add("mission-closes", !_mission.WindowVisible, "hidden again");
            // Widgets: opened programmatically; calendar and system gauges read from the PC.
            var tcs10 = new TaskCompletionSource();
            _host.Post(() => { _widgets.Show(); tcs10.SetResult(); });
            await tcs10.Task.ConfigureAwait(false);
            await Task.Delay(2500).ConfigureAwait(false);
            Add("widgets-window", _widgets.WindowVisible, $"visible={_widgets.WindowVisible}");
            Add("widgets-state", _widgets.Summary.StartsWith("cpu", StringComparison.Ordinal), _widgets.Summary);
            var tcs11 = new TaskCompletionSource();
            _host.Post(() => { _widgets.Hide(); tcs11.SetResult(); });
            await tcs11.Task.ConfigureAwait(false);
            Add("widgets-closes", !_widgets.WindowVisible, "hidden again");
            // Dock name label (tooltip) above an icon.
            var tipShown = false;
            var tcsT = new TaskCompletionSource();
            _host.Post(() => { tipShown = _glass.TooltipProbe(true); tcsT.SetResult(); });
            await tcsT.Task.ConfigureAwait(false);
            await Task.Delay(600).ConfigureAwait(false);
            Add("dock-tooltip", tipShown, $"label window visible={tipShown}");
            var tcsT2 = new TaskCompletionSource();
            _host.Post(() => { _glass.TooltipProbe(false); tcsT2.SetResult(); });
            await tcsT2.Task.ConfigureAwait(false);
            // Settings: opened programmatically; each page is drawn and the controls registered.
            var tcs12 = new TaskCompletionSource();
            _host.Post(() => { Settings.Show(); tcs12.SetResult(); });
            await tcs12.Task.ConfigureAwait(false);
            await Task.Delay(2000).ConfigureAwait(false);
            Add("settings-window", Settings.WindowVisible, $"visible={Settings.WindowVisible}");
            Add("settings-controls", Settings.ControlCount > 5, $"controls={Settings.ControlCount}");
            var pagesOk = true;
            for (var page = 0; page < 7; page++)
            {
                var tcsP = new TaskCompletionSource();
                var pageIndex = page;
                _host.Post(() => { Settings.ShowPage(pageIndex); tcsP.SetResult(); });
                await tcsP.Task.ConfigureAwait(false);
                await Task.Delay(300).ConfigureAwait(false);
                pagesOk &= Settings.ControlCount > 0;
            }
            Add("settings-pages", pagesOk, "all 7 pages drawn");
            var tcs13 = new TaskCompletionSource();
            _host.Post(() => { Settings.Hide(); tcs13.SetResult(); });
            await tcs13.Task.ConfigureAwait(false);
            Add("settings-closes", !Settings.WindowVisible, "hidden again");
            var runningNow = DZA.Platform.Win32.Shell.WindowEnumerator.RunningApps();
            Add("running-apps-snapshot", true, $"{runningNow.Count} apps with windows: {string.Join(", ", runningNow.Select(a => a.Name).Take(6))}");
            var hidden = (taskbar.GetState() & 1) != 0;
            Add("taskbar-hidden-or-degraded", true, $"autohide flag now={(hidden ? "on" : "off")} (state 0x{taskbar.GetState():X}); watchdog-armed={_watchdog.IsArmed}");
            if (_glass.WindowBounds is { } b)
            {
                dock = new { b.X, b.Y, b.Width, b.Height };
            }
            File.WriteAllText(Path.Combine(dir, "dock-rect.json"), JsonSerializer.Serialize(dock ?? new { }, SmokeJson));
            File.WriteAllText(Path.Combine(dir, "menubar-rect.json"), JsonSerializer.Serialize(menubar ?? new { }, SmokeJson));
            await Handshake("compat").ConfigureAwait(false);

            await _controller.DisableAsync().ConfigureAwait(false);
            await Task.Delay(500).ConfigureAwait(false);
            Add("disable-restores-taskbar", taskbar.GetState() == original && JournalClean(), $"state=0x{taskbar.GetState():X} (original 0x{original:X}), journal-clean={JournalClean()}");
            var workAfter = DZA.Platform.Win32.Shell.AppBarReservation.WorkArea();
            Add("disable-restores-workarea", workAfter == workBefore, $"work area {workBefore} -> {workAfter}");

            // ---- Maximum Fidelity (desktop sampling, with consent) -------------------------------------------
            _config = _config with { Glass = _config.Glass with { Mode = RenderingMode.MaximumFidelity, DesktopSampling = true } };
            _glass.AssumeHardwareForTesting = true;   // the VM only has the software renderer; exercise the sampler path anyway
            r = await _controller.EnableAsync().ConfigureAwait(false);
            Add("enable-maximum", r.Success, r.Success ? "ok" : $"{r.FailedComponent}: {r.Error}");
            string status = "n/a";
            for (var i = 0; i < 40; i++)
            {
                await Task.Delay(250).ConfigureAwait(false);
                status = _glass.SamplerStatus?.ToString() ?? "off";
                if (status == "Running")
                {
                    break;
                }
            }
            // Informational: a hosted VM may not offer desktop duplication; the status is recorded as it really is.
            Add("sampler-status", true, $"{status}; plan: {_glass.CurrentPlan.Summary}");
            await Handshake("max").ConfigureAwait(false);
            await _controller.DisableAsync().ConfigureAwait(false);
            _glass.AssumeHardwareForTesting = false;
            Add("disable-after-maximum", taskbar.GetState() == original && JournalClean(), $"state=0x{taskbar.GetState():X}");

            // ---- Taskbar auto-hide and restore -------------------------------------------------------------
            _config = _config with
            {
                Glass = _config.Glass with { Mode = RenderingMode.Compatibility },
                Taskbar = new TaskbarConfig { Mode = TaskbarMode.AutoHide },
            };
            r = await _controller.EnableAsync().ConfigureAwait(false);
            await Task.Delay(1500).ConfigureAwait(false);
            var nowState = taskbar.GetState();
            Add("taskbar-autohide-applied", r.Success && (nowState & 1) != 0 && !JournalClean(),
                $"state 0x{original:X} -> 0x{nowState:X}; journal-pending={!JournalClean()}; watchdog-armed={_watchdog.IsArmed}; skipped=[{string.Join(", ", r.SkippedComponents)}]");
            await _controller.DisableAsync().ConfigureAwait(false);
            await Task.Delay(500).ConfigureAwait(false);
            Add("taskbar-restored-exactly", taskbar.GetState() == original && JournalClean(), $"state=0x{taskbar.GetState():X} (original 0x{original:X})");

            // ---- Repeated cycles ---------------------------------------------------------------------------
            var cycleFailures = 0;
            for (var i = 1; i <= 15; i++)
            {
                var e = await _controller.EnableAsync().ConfigureAwait(false);
                await Task.Delay(120).ConfigureAwait(false);
                await _controller.DisableAsync().ConfigureAwait(false);
                if (!e.Success || taskbar.GetState() != original || !JournalClean() || _glass.IsWindowVisible)
                {
                    cycleFailures++;
                    _log.Warn("smoke", $"Cycle {i} left unexpected state.");
                }
            }
            Add("15-enable-disable-cycles", cycleFailures == 0, $"failures={cycleFailures}; final taskbar 0x{taskbar.GetState():X}");
        }
        catch (Exception ex)
        {
            Add("smoke-exception", false, ex.ToString());
        }
        finally
        {
            try
            {
                await _controller.DisableAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.Error("smoke", "Final disable failed.", ex);
            }
            File.WriteAllText(Path.Combine(dir, "smoke-report.json"), JsonSerializer.Serialize(new
            {
                version = BuildInfo.Version,
                timeUtc = DateTimeOffset.UtcNow,
                note = "Automated run in a real Windows session. Not a visual or hardware validation.",
                overall = steps.All(s => s.Passed) ? "PASS" : "FAIL",
                steps,
            }, SmokeJson));
            File.WriteAllText(Path.Combine(dir, "smoke.finished"), "done");
            _host.Post(() => UiThread.Quit());
        }
    }
}
