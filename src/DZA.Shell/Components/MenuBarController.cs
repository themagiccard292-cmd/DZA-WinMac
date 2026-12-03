using System.Diagnostics;
using System.Globalization;
using DZA.Core.Dock;
using DZA.Core.Logging;
using DZA.Glass;
using DZA.Platform.Win32.Rendering;
using DZA.Platform.Win32.Shell;
using DZA.Platform.Win32.Windowing;

namespace DZA.Shell.Components;

/// <summary>
/// The macOS-style menu bar: logo menu, active application name and its Window menu on the left; battery, search, Control
/// Center and the clock on the right. Everything shown is real (foreground app, battery, time). Text and glyphs are drawn
/// into an overlay by <see cref="TextCanvas"/>; nothing in any other application is touched.
/// </summary>
public sealed class MenuBarController : IDisposable
{
    private const int IdLogo = 0, IdApp = 1, IdWindow = 2, IdHelp = 3, IdBattery = 10, IdSearch = 11, IdControl = 12, IdClock = 13, IdClose = 20, IdMinimize = 21, IdZoom = 22;
    private const string Face = "Segoe UI";

    private readonly HostWindow _host;
    private readonly BarContent _content;
    private readonly OverlayTexture _overlay;
    private readonly Func<bool> _isDark;
    private readonly float _scale;
    private readonly int _barHeight;
    private readonly Func<(int X, int Y)> _windowOrigin;
    private readonly IDiagnosticLog _log;
    private readonly TextCanvas _canvas;
    private readonly Timer _timer;
    private readonly string _selfId = DockApp.MakeId(Environment.ProcessPath ?? string.Empty);
    private string _appId = string.Empty;
    private string _appName = "Desktop";
    private string _clock = string.Empty;
    private BatteryInfo? _battery;
    private int _refreshing;
    private int _trafficHover = -1;
    private volatile bool _disposed;

    public MenuBarController(HostWindow host, BarContent content, OverlayTexture overlay, Func<bool> isDark, float scale,
        int barHeight, Func<(int X, int Y)> windowOrigin, IDiagnosticLog log)
    {
        _host = host;
        _content = content;
        _overlay = overlay;
        _isDark = isDark;
        _scale = scale;
        _barHeight = barHeight;
        _windowOrigin = windowOrigin;
        _log = log;
        _canvas = new TextCanvas(overlay.Width, overlay.Height);
        _content.Clicked += (id, left, right) => OnClicked(id, left, right);
        _content.HoverIdChanged += id =>
        {
            var h = id is >= IdClose and <= IdZoom ? id : -1;
            if (h != _trafficHover)
            {
                _trafficHover = h;
                Draw();
            }
        };
        _timer = new Timer(_ => RequestRefresh(), null, TimeSpan.Zero, TimeSpan.FromSeconds(3));
    }

    public Action? SearchRequested { get; set; }
    public Action? ControlCenterRequested { get; set; }
    public Action? ClockRequested { get; set; }
    public Action? LauncherRequested { get; set; }
    public Action? MissionControlRequested { get; set; }
    public Action? SettingsRequested { get; set; }

    /// <summary>The text of the bar as last drawn (for diagnostics and the smoke test).</summary>
    public string Summary => $"{_appName} | {_clock}" + (_battery is { } b ? $" | battery {b.Percent}%" : string.Empty);

    public int NonEmptyPixels { get; private set; }

    public void RequestRefresh()
    {
        if (_disposed || Interlocked.Exchange(ref _refreshing, 1) == 1)
        {
            return;
        }
        Task.Run(() =>
        {
            try
            {
                var id = WindowEnumerator.ForegroundAppId();
                var name = id is not null && id != _selfId ? WindowEnumerator.FriendlyName(id) : null;
                var now = DateTime.Now;
                var clock = now.ToString("ddd MMM d", CultureInfo.CurrentCulture) + "  " + now.ToString("t", CultureInfo.CurrentCulture);
                var battery = PowerInfo.Battery();
                if (!_disposed)
                {
                    _host.Post(() => Apply(id is not null && id != _selfId ? id : null, name, clock, battery));
                }
            }
            catch (Exception ex)
            {
                _log.Warn("menubar", $"Refresh failed: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _refreshing, 0);
            }
        });
    }

    /// <summary>Redraws after an appearance change.</summary>
    public void Redraw() => Draw();

    private void Apply(string? appId, string? appName, string clock, BatteryInfo? battery)
    {
        if (_disposed)
        {
            return;
        }
        var changed = false;
        if (appId is not null && appId != _appId)
        {
            _appId = appId;
            _appName = appName ?? "Desktop";
            changed = true;
        }
        if (clock != _clock)
        {
            _clock = clock;
            changed = true;
        }
        if (battery != _battery)
        {
            _battery = battery;
            changed = true;
        }
        if (changed || NonEmptyPixels == 0)
        {
            Draw();
        }
    }

    private void Draw()
    {
        var s = _scale;
        var dark = _isDark();
        var fg = dark ? 0xFFFFFFu : 0x16161Au;
        var px = (int)Math.Round(13 * s);
        var hit = new List<BarHit>();
        var c = _canvas;
        c.Clear();

        int TextY(int h) => Math.Max(0, ((_barHeight - h) / 2) - (int)Math.Round(0.5 * s));
        var pad = (int)Math.Round(9 * s);
        var gap = (int)Math.Round(2 * s);

        // ---- left group
        var x = (int)Math.Round(8 * s);
        if (_appId.Length > 0 && _appId != _selfId && _appName != "Desktop")
        {
            // Close / minimise / zoom for the front window (macOS shows these in the menu bar for full-screen windows).
            var d = 12 * s;
            var gapT = 8 * s;
            var cy = _barHeight / 2f;
            (int Id, uint Color, string Glyph)[] lights = [(IdClose, 0xFF5F57, "×"), (IdMinimize, 0xFEBC2E, "–"), (IdZoom, 0x28C840, "+")];
            var cx = x + (6 * s) + (d / 2);
            foreach (var (id, color, glyph) in lights)
            {
                UiShapes.Circle(c, cx, cy, (d / 2) + (0.6f * s), 0x000000, dark ? 0.35f : 0.22f);   // thin rim
                UiShapes.Circle(c, cx, cy, d / 2, color);
                UiShapes.Circle(c, cx, cy - (d * 0.14f), d * 0.30f, 0xFFFFFF, 0.22f);                  // soft top light
                if (_trafficHover >= IdClose)
                {
                    UiShapes.CenteredText(c, glyph, Face, (int)Math.Round(11 * s), 700, cx, cy - (0.5f * s), 0x3A1A00, 0.8f);
                }
                hit.Add(new BarHit(id, cx - (d / 2) - (gapT / 2), d + gapT));
                cx += d + gapT;
            }
            x = (int)(cx - (d / 2) + (2 * s));
        }
        void LeftText(int id, string text, int weight)
        {
            var (w, h) = c.Measure(text, Face, px, weight);
            c.DrawText(text, Face, px, weight, x + pad, TextY(h), fg);
            hit.Add(new BarHit(id, x, w + (2 * pad)));
            x += w + (2 * pad) + gap;
        }
        LeftText(IdLogo, "DZA", 800);
        LeftText(IdApp, _appName.Length > 28 ? _appName[..28] + "…" : _appName, 700);
        LeftText(IdWindow, "Window", 400);
        LeftText(IdHelp, "Help", 400);

        // ---- right group (laid out from the right edge)
        var right = overlayWidth() - (int)Math.Round(8 * s);
        void RightText(int id, string text)
        {
            var (w, h) = c.Measure(text, Face, px, 400);
            var left = right - w - (2 * pad);
            c.DrawText(text, Face, px, 400, left + pad, TextY(h), fg);
            hit.Add(new BarHit(id, left, w + (2 * pad)));
            right = left - gap;
        }
        void RightIcon(int id, int w, int h, Action<int, int> paint)
        {
            var left = right - w - (2 * pad);
            paint(left + pad, (_barHeight - h) / 2);
            hit.Add(new BarHit(id, left, w + (2 * pad)));
            right = left - gap;
        }

        RightText(IdClock, _clock);
        RightIcon(IdControl, (int)Math.Round(16 * s), (int)Math.Round(16 * s), (ix, iy) => MenuIcons.ControlCenter(c, ix, iy, s, fg));
        RightIcon(IdSearch, (int)Math.Round(16 * s), (int)Math.Round(16 * s), (ix, iy) => MenuIcons.Magnifier(c, ix, iy, s, fg));
        if (_battery is { } battery)
        {
            RightText(IdBattery, string.Empty + battery.Percent + "%");
            // The icon sits to the left of the percentage text, so lay it out as its own item with no hit area of its own.
            var iw = (int)Math.Round(24 * s);
            var ih = (int)Math.Round(12 * s);
            var left = right + gap - 0 - iw - (int)Math.Round(2 * s);
            MenuIcons.Battery(c, left - pad / 2, (_barHeight - ih) / 2, s, fg, battery);
            right = left - pad - gap;
        }

        _content.SetHits(hit);
        NonEmptyPixels = CountNonEmpty(c.Pixels);
        _overlay.Set(c.Pixels);
    }

    private int overlayWidth() => _overlay.Width;

    private static int CountNonEmpty(byte[] pixels)
    {
        var n = 0;
        for (var i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] != 0)
            {
                n++;
            }
        }
        return n;
    }

    // ---- menus ---------------------------------------------------------------------------------------------------

    private void OnClicked(int id, float left, float right)
    {
        _ = right;
        var origin = _windowOrigin();
        var x = origin.X + (int)left;
        var y = origin.Y + _barHeight;
        var app = _appId;
        var name = _appName;
        _host.Post(() =>
        {
            try
            {
                switch (id)
                {
                    case IdLogo:
                        _host.ShowPopupAt(
                        [
                            new TrayMenuItem("About DZA WinMac", () => Dialogs.Info("DZA WinMac", $"DZA WinMac {BuildInfo.Version}\nA reversible macOS-style desktop layer. Windows stays Windows underneath.")),
                            new TrayMenuItem("Launchpad", () => LauncherRequested?.Invoke()),
                            new TrayMenuItem("Mission Control", () => MissionControlRequested?.Invoke()),
                            new TrayMenuItem("System Settings…", () => { if (SettingsRequested is { } open) { open(); } else { OpenSettings(); } }),
                            TrayMenuItem.Separator,
                            new TrayMenuItem("Lock Screen", PowerActions.Lock),
                            new TrayMenuItem("Sleep", PowerActions.Sleep),
                            new TrayMenuItem("Restart…", () => PowerActions.Restart(_log)),
                            new TrayMenuItem("Shut Down…", () => PowerActions.ShutDown(_log)),
                            new TrayMenuItem("Log Out…", () => PowerActions.LogOut(_log)),
                        ], x, y);
                        break;
                    case IdApp:
                        _host.ShowPopupAt(
                        [
                            new TrayMenuItem($"Hide {name}", () => WindowEnumerator.Hide(app), app.Length > 0),
                            TrayMenuItem.Separator,
                            new TrayMenuItem($"Quit {name}", () => WindowEnumerator.Quit(app), app.Length > 0),
                        ], x, y);
                        break;
                    case IdWindow:
                        _host.ShowPopupAt(
                        [
                            new TrayMenuItem("Minimize", () => WindowEnumerator.Minimize(app), app.Length > 0),
                            new TrayMenuItem("Zoom", () => WindowEnumerator.Zoom(app), app.Length > 0),
                            TrayMenuItem.Separator,
                            new TrayMenuItem("Close Window", () => WindowEnumerator.CloseFrontWindow(app), app.Length > 0),
                        ], x, y);
                        break;
                    case IdHelp:
                        _host.ShowPopupAt(
                        [
                            new TrayMenuItem("Keyboard shortcuts: Ctrl+Alt+M toggles DZA WinMac; Ctrl+Alt+Shift+R restores Windows immediately.", null, false),
                        ], x, y);
                        break;
                    case IdBattery:
                        var b = _battery;
                        _host.ShowPopupAt(
                        [
                            new TrayMenuItem(b is null ? "No battery" : $"Battery: {b.Percent}% - {(b.Charging ? "charging" : b.PluggedIn ? "plugged in" : "on battery")}", null, false),
                        ], x, y);
                        break;
                    case IdClose:
                        WindowEnumerator.CloseFrontWindow(app);
                        break;
                    case IdMinimize:
                        WindowEnumerator.Minimize(app);
                        break;
                    case IdZoom:
                        WindowEnumerator.Zoom(app);
                        break;
                    case IdSearch:
                        SearchRequested?.Invoke();
                        break;
                    case IdControl:
                        ControlCenterRequested?.Invoke();
                        break;
                    case IdClock:
                        ClockRequested?.Invoke();
                        break;
                }
            }
            catch (Exception ex)
            {
                _log.Warn("menubar", $"Menu action failed: {ex.Message}");
            }
        });
    }

    private static void OpenSettings()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // Windows Settings is not available; nothing to do.
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Dispose();
        _canvas.Dispose();
    }
}

/// <summary>Menu bar glyphs drawn from simple signed-distance shapes (no icon font needed, crisp at any scale).</summary>
public static class MenuIcons
{
    private static float RoundBox(float x, float y, float cx, float cy, float hx, float hy, float r)
    {
        var qx = Math.Abs(x - cx) - hx + r;
        var qy = Math.Abs(y - cy) - hy + r;
        return (MathF.Sqrt((Math.Max(qx, 0) * Math.Max(qx, 0)) + (Math.Max(qy, 0) * Math.Max(qy, 0))) + Math.Min(Math.Max(qx, qy), 0)) - r;
    }

    private static float Segment(float x, float y, float ax, float ay, float bx, float by)
    {
        var pax = x - ax;
        var pay = y - ay;
        var bax = bx - ax;
        var bay = by - ay;
        var h = Math.Clamp(((pax * bax) + (pay * bay)) / ((bax * bax) + (bay * bay)), 0f, 1f);
        var dx = pax - (bax * h);
        var dy = pay - (bay * h);
        return MathF.Sqrt((dx * dx) + (dy * dy));
    }

    public static void Magnifier(TextCanvas c, int x, int y, float s, uint rgb)
    {
        var size = (int)Math.Ceiling(16 * s);
        var t = 1.7f * s;
        c.Fill(x, y, size, size, (px, py) =>
        {
            var ring = Math.Abs(MathF.Sqrt(((px - (6.6f * s)) * (px - (6.6f * s))) + ((py - (6.6f * s)) * (py - (6.6f * s)))) - (4.7f * s)) - (t / 2);
            var handle = Segment(px, py, 10.3f * s, 10.3f * s, 14.2f * s, 14.2f * s) - (t / 2);
            return Math.Min(ring, handle);
        }, rgb);
    }

    public static void ControlCenter(TextCanvas c, int x, int y, float s, uint rgb)
    {
        var size = (int)Math.Ceiling(16 * s);
        var t = 1.4f * s;
        c.Fill(x, y, size, size, (px, py) =>
        {
            // Two toggle capsules, each with a knob on opposite sides.
            var top = Math.Abs(RoundBox(px, py, 8 * s, 4.2f * s, 7 * s, 2.9f * s, 2.9f * s)) - (t / 2);
            var bottom = Math.Abs(RoundBox(px, py, 8 * s, 11.8f * s, 7 * s, 2.9f * s, 2.9f * s)) - (t / 2);
            var knobTop = MathF.Sqrt(((px - (11.4f * s)) * (px - (11.4f * s))) + ((py - (4.2f * s)) * (py - (4.2f * s)))) - (1.5f * s);
            var knobBottom = MathF.Sqrt(((px - (4.6f * s)) * (px - (4.6f * s))) + ((py - (11.8f * s)) * (py - (11.8f * s)))) - (1.5f * s);
            return Math.Min(Math.Min(top, bottom), Math.Min(knobTop, knobBottom));
        }, rgb);
    }

    public static void Battery(TextCanvas c, int x, int y, float s, uint rgb, BatteryInfo battery)
    {
        var w = (int)Math.Ceiling(24 * s);
        var h = (int)Math.Ceiling(12 * s);
        var t = 1.2f * s;
        c.Fill(x, y, w, h, (px, py) =>
        {
            var body = Math.Abs(RoundBox(px, py, 10.2f * s, 6 * s, 10.2f * s, 5.4f * s, 3 * s)) - (t / 2);
            var nub = RoundBox(px, py, 22.3f * s, 6 * s, 1.0f * s, 2.2f * s, 0.9f * s);
            return Math.Min(body, nub);
        }, rgb, 0.85f);
        var fill = Math.Clamp(battery.Percent / 100f, 0.04f, 1f);
        var fillWidth = 16.4f * s * fill;
        var color = battery.Charging ? 0x30D158u : battery.Percent <= 20 && !battery.PluggedIn ? 0xFF453Au : rgb;
        c.Fill(x, y, w, h, (px, py) => RoundBox(px, py, (2.6f * s) + (fillWidth / 2), 6 * s, fillWidth / 2, 3.4f * s, 1.5f * s), color);
    }
}
