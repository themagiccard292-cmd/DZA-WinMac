using DZA.Core.Logging;
using System.Diagnostics;
using System.Numerics;
using DZA.Core.Configuration;
using DZA.Glass;
using DZA.Platform.Win32.Rendering;

namespace DZA.Shell.Components;

/// <summary>What the settings window needs from the app. Every change is the user's explicit choice and is persisted immediately.</summary>
public interface ISettingsBackend
{
    AppConfig Config { get; }
    bool EnvironmentActive { get; }
    string VersionText { get; }
    string UpdateStatusText { get; }
    string LogDirectory { get; }
    void Update(Func<AppConfig, AppConfig> change);
    void SetGlassMode(RenderingMode mode);
    void SetEnvironment(bool active);
    void SetAutoStart(bool enabled);
    bool AutoStartEnabled { get; }
    void CheckForUpdates();
    void EmergencyRestore();
    void ResetDock();
}

/// <summary>
/// The Liquid Glass settings window: a sidebar and pages for General, Appearance, Glass, Dock, Shortcuts, Updates and About.
/// Controls are drawn by the shared CPU canvas over a glass panel; each control applies and saves immediately.
/// </summary>
public sealed class SettingsController : IDisposable
{
    private const string Face = "Segoe UI";
    private const string Icons = "Segoe MDL2 Assets";
    private const float PanelWidthDp = 800, PanelHeightDp = 560, MarginDp = 36, SidebarDp = 200;
    private const uint Accent = 0x2F7BFF;

    private sealed record Control(string Id, float X, float Y, float W, float H, bool Slider, Action<float> Act);

    private static readonly (string Name, string Glyph)[] Pages =
    [
        ("General", ""), ("Appearance", ""), ("Glass", ""), ("Dock", ""),
        ("Shortcuts", ""), ("Updates", ""), ("About", ""),
    ];

    private readonly IGlassHost _glass;
    private readonly ISettingsBackend _backend;
    private readonly System.Threading.Timer _timer;
    private OverlayTexture? _overlay;
    private PanelContent? _content;
    private GlassWindow? _window;
    private TextCanvas? _canvas;
    private List<Control> _controls = [];
    private float _scale = 1;
    private int _winW, _winH;
    private bool _visible;
    private int _page;
    private string? _hover;
    private Control? _pressed;
    private bool _sliding;
    private string _status = string.Empty;

    public SettingsController(IGlassHost glass, ISettingsBackend backend)
    {
        _glass = glass;
        _backend = backend;
        _glass.Destroying += Teardown;
        _timer = new System.Threading.Timer(_ => _glass.Host.Post(() => { if (_visible) { Draw(); } }), null, Timeout.Infinite, Timeout.Infinite);
    }

    public bool IsVisible => _visible;
    public bool WindowVisible => _window?.IsVisible ?? false;
    public int ControlCount => _controls.Count;

    public void Toggle()
    {
        if (_visible)
        {
            Hide();
        }
        else
        {
            Show();
        }
    }

    public void ShowPage(int page)
    {
        _page = Math.Clamp(page, 0, Pages.Length - 1);
        if (_visible)
        {
            Draw();
        }
        else
        {
            Show();
        }
    }

    public void Show()
    {
        if (!_glass.IsActive || _glass.Device is null || _glass.Monitor is not { } monitor)
        {
            return;
        }
        EnsureWindow(monitor);
        _visible = true;
        var x = monitor.Bounds.Left + ((monitor.Bounds.Width - _winW) / 2);
        var y = monitor.Bounds.Top + ((monitor.Bounds.Height - _winH) / 2);
        _window!.Dark = _glass.IsDark;
        _window.SetBounds(_window.CurrentOptionsWithPosition(x, y));
        _content!.SetOpen(true);
        _content.SetPills();
        _window.Show();
        _window.Activate();
        Draw();
        _timer.Change(1500, 1500);
    }

    public void Hide()
    {
        if (!_visible)
        {
            return;
        }
        _visible = false;
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        _window?.Hide();
    }

    private void EnsureWindow(DZA.Platform.Win32.Display.MonitorDescriptor monitor)
    {
        if (_window is not null)
        {
            return;
        }
        _scale = (float)monitor.Scale;
        _winW = (int)Math.Round((PanelWidthDp + (2 * MarginDp)) * _scale);
        _winH = (int)Math.Round((PanelHeightDp + (2 * MarginDp)) * _scale);
        _overlay = new OverlayTexture(_glass.Device!, _winW, _winH);
        _canvas = new TextCanvas(_winW, _winH);
        _content = new PanelContent(_overlay, _winW, _winH, _scale)
        {
            PanelRect = new Vector4(MarginDp * _scale, MarginDp * _scale, PanelWidthDp * _scale, PanelHeightDp * _scale),
            CornerRadius = 28 * _scale,
            Bezel = 22 * _scale,
            ShadowSize = 30 * _scale,
        };
        _content.Moved += OnMoved;
        _content.Left += () => { _hover = null; _content.SetPills(); };
        _content.Down += OnDown;
        _content.Up += OnUp;
        _content.KeyPressed += vk => { if (vk == 0x1B) { Hide(); } };
        // A settings window stays open when it loses focus (users switch back and forth); close with Esc or the x.
        _window = _glass.CreateWindow(_content, monitor.Bounds.Left, monitor.Bounds.Top, _winW, _winH, activatable: true);
    }

    // ---- input -------------------------------------------------------------------------------------------------

    private Control? At(float x, float y) => _controls.FirstOrDefault(c => x >= c.X && x <= c.X + c.W && y >= c.Y && y <= c.Y + c.H);

    private void OnMoved(float x, float y)
    {
        if (_sliding && _pressed is { } slider)
        {
            slider.Act(Math.Clamp((x - slider.X) / slider.W, 0f, 1f));
            return;
        }
        var id = At(x, y)?.Id;
        if (id == _hover)
        {
            return;
        }
        _hover = id;
        var c = _controls.FirstOrDefault(q => q.Id == id);
        if (c is null || c.Slider)
        {
            _content!.SetPills();
        }
        else
        {
            _content!.SetPills(new PillSpec(new Vector4(c.X, c.Y, c.W, c.H), Math.Min(c.H / 2, 12 * _scale), 1));
        }
    }

    private void OnDown(float x, float y, PointerButton button)
    {
        if (button != PointerButton.Left)
        {
            return;
        }
        _pressed = At(x, y);
        if (_pressed is { Slider: true } s)
        {
            _sliding = true;
            s.Act(Math.Clamp((x - s.X) / s.W, 0f, 1f));
        }
    }

    private void OnUp(float x, float y, PointerButton button)
    {
        var pressed = _pressed;
        _pressed = null;
        if (_sliding)
        {
            _sliding = false;
            Draw();
            return;
        }
        if (button != PointerButton.Left || pressed is null || At(x, y)?.Id != pressed.Id)
        {
            return;
        }
        pressed.Act(0);
        Draw();
    }

    // ---- drawing -----------------------------------------------------------------------------------------------

    private void Draw()
    {
        if (_canvas is null || _overlay is null)
        {
            return;
        }
        var s = _scale;
        var dark = _glass.IsDark;
        var fg = dark ? 0xFFFFFFu : 0x16161Au;
        var veil = dark ? 0xFFFFFFu : 0x000000u;
        var c = _canvas;
        c.Clear();
        var controls = new List<Control>();
        var ox = MarginDp * s;
        var oy = MarginDp * s;
        float X(float dp) => ox + (dp * s);
        float Y(float dp) => oy + (dp * s);
        var cfg = _backend.Config;

        // Sidebar.
        UiShapes.RoundRect(c, X(12), Y(12), (SidebarDp - 12) * s, (PanelHeightDp - 24) * s, 20 * s, veil, dark ? 0.07f : 0.045f);
        c.DrawText("Settings", Face, (int)Math.Round(20 * s), 700, (int)X(30), (int)Y(26), fg);
        for (var i = 0; i < Pages.Length; i++)
        {
            var ry = 72 + (i * 40);
            var selected = i == _page;
            if (selected)
            {
                UiShapes.RoundRect(c, X(20), Y(ry), (SidebarDp - 28) * s, 34 * s, 10 * s, Accent);
            }
            UiShapes.CenteredText(c, Pages[i].Glyph, Icons, (int)Math.Round(15 * s), 400, X(40), Y(ry + 17), selected ? 0xFFFFFFu : fg, selected ? 1f : 0.85f);
            c.DrawText(Pages[i].Name, Face, (int)Math.Round(14 * s), selected ? 600 : 400, (int)X(60), (int)Y(ry + 8), selected ? 0xFFFFFFu : fg);
            var index = i;
            controls.Add(new Control("page" + i, X(20), Y(ry), (SidebarDp - 28) * s, 34 * s, false, _ => { _page = index; }));
        }

        // Close button (top right).
        UiShapes.Circle(c, X(PanelWidthDp - 26), Y(26), 11 * s, veil, dark ? 0.2f : 0.12f);
        UiShapes.CenteredText(c, "×", Face, (int)Math.Round(17 * s), 400, X(PanelWidthDp - 26), Y(26) - (1 * s), fg, 0.9f);
        controls.Add(new Control("close", X(PanelWidthDp - 40), Y(12), 28 * s, 28 * s, false, _ => Hide()));

        var cx = SidebarDp + 24;           // content left (dp)
        var cw = PanelWidthDp - cx - 28;   // content width (dp)
        c.DrawText(Pages[_page].Name, Face, (int)Math.Round(24 * s), 700, (int)X(cx), (int)Y(24), fg);
        var y = 78f;

        void Group(string title)
        {
            c.DrawText(title.ToUpperInvariant(), Face, (int)Math.Round(11 * s), 600, (int)X(cx), (int)Y(y), fg, 0.5f);
            y += 22;
        }
        void Label(string text, string? sub, float rowY, float maxWidth = 330)
        {
            c.DrawText(text, Face, (int)Math.Round(14 * s), 500, (int)X(cx + 14), (int)Y(rowY + (sub is null ? 12 : 8)), fg);
            if (sub is not null)
            {
                c.DrawText(Trim(sub, (int)(maxWidth / 6.3f)), Face, (int)Math.Round(12 * s), 400, (int)X(cx + 14), (int)Y(rowY + 29), fg, 0.55f);
            }
        }
        float RowCard(float h)
        {
            UiShapes.RoundRect(c, X(cx), Y(y), cw * s, h * s, 14 * s, veil, dark ? 0.08f : 0.05f);
            var top = y;
            y += h + 8;
            return top;
        }
        void Toggle(string id, float rowY, bool on, Action<bool> set)
        {
            var tx = cx + cw - 14 - 46;
            UiShapes.RoundRect(c, X(tx), Y(rowY + 14), 46 * s, 26 * s, 13 * s, on ? Accent : veil, on ? 1f : dark ? 0.22f : 0.16f);
            UiShapes.Circle(c, X(tx + (on ? 33 : 13)), Y(rowY + 27), 10 * s, 0xFFFFFF);
            controls.Add(new Control(id, X(tx), Y(rowY + 12), 46 * s, 30 * s, false, _ => set(!on)));
        }
        void Segmented(string id, float rowY, string[] options, int selected, Action<int> set, float width = 300)
        {
            var sx = cx + cw - 14 - width;
            var segW = width / options.Length;
            UiShapes.RoundRect(c, X(sx), Y(rowY + 12), width * s, 30 * s, 9 * s, veil, dark ? 0.12f : 0.08f);
            for (var i = 0; i < options.Length; i++)
            {
                if (i == selected)
                {
                    UiShapes.RoundRect(c, X(sx + (i * segW) + 2), Y(rowY + 14), (segW - 4) * s, 26 * s, 7 * s, Accent);
                }
                UiShapes.CenteredText(c, options[i], Face, (int)Math.Round(12 * s), i == selected ? 600 : 400, X(sx + (i * segW) + (segW / 2)), Y(rowY + 27), i == selected ? 0xFFFFFFu : fg);
                var index = i;
                controls.Add(new Control($"{id}{i}", X(sx + (i * segW)), Y(rowY + 12), segW * s, 30 * s, false, _ => set(index)));
            }
        }
        void Slider(string id, float rowY, double value, double min, double max, Action<double> set)
        {
            var width = 220f;
            var sx = cx + cw - 14 - width - 44;
            var frac = (float)Math.Clamp((value - min) / (max - min), 0, 1);
            UiShapes.RoundRect(c, X(sx), Y(rowY + 22), width * s, 8 * s, 4 * s, veil, dark ? 0.2f : 0.14f);
            UiShapes.RoundRect(c, X(sx), Y(rowY + 22), Math.Max(8 * s, width * s * frac), 8 * s, 4 * s, Accent);
            UiShapes.Circle(c, X(sx) + (width * s * frac), Y(rowY + 26), 9 * s, 0xFFFFFF);
            var text = value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
            c.DrawText(text, Face, (int)Math.Round(12 * s), 400, (int)X(sx + width + 12), (int)Y(rowY + 18), fg, 0.7f);
            controls.Add(new Control(id, X(sx), Y(rowY + 10), width * s, 32 * s, true, f => { set(min + ((max - min) * f)); Draw(); }));
        }
        void Button(string id, float rowY, string text, Action act, float width = 150, bool danger = false)
        {
            var bx = cx + cw - 14 - width;
            UiShapes.RoundRect(c, X(bx), Y(rowY + 11), width * s, 32 * s, 9 * s, danger ? 0xFF453Au : veil, danger ? 1f : dark ? 0.16f : 0.1f);
            UiShapes.CenteredText(c, text, Face, (int)Math.Round(12.5f * s), 500, X(bx + (width / 2)), Y(rowY + 27), danger ? 0xFFFFFFu : fg);
            controls.Add(new Control(id, X(bx), Y(rowY + 11), width * s, 32 * s, false, _ => act()));
        }

        switch (_page)
        {
            case 0:   // General
            {
                Group("macOS mode");
                var r = RowCard(54);
                Label("macOS mode", "Dock, menu bar and the other desktop features. Off = plain Windows.", r);
                Toggle("env", r, _backend.EnvironmentActive, _backend.SetEnvironment);
                r = RowCard(54);
                Label("Open at login", "Starts DZA WinMac when you sign in to Windows.", r);
                Toggle("autostart", r, _backend.AutoStartEnabled, _backend.SetAutoStart);
                y += 10;
                Group("Windows taskbar");
                r = RowCard(54);
                Label("While macOS mode is on", "Auto-hide uses the supported Windows setting and is restored exactly.", r);
                Segmented("taskbar", r, ["Auto-hide", "Leave as is"], cfg.Taskbar.Mode == TaskbarMode.AutoHide ? 0 : 1,
                    i => _backend.Update(cfg0 => cfg0 with { Taskbar = cfg0.Taskbar with { Mode = i == 0 ? TaskbarMode.AutoHide : TaskbarMode.Compatibility } }), 220);
                c.DrawText("The taskbar setting applies the next time macOS mode is switched on.", Face, (int)Math.Round(11.5f * s), 400, (int)X(cx + 4), (int)Y(y), fg, 0.5f);
                break;
            }
            case 1:   // Appearance
            {
                Group("Theme");
                var r = RowCard(54);
                Label("Appearance", "Auto follows the Windows light/dark setting.", r);
                Segmented("appearance", r, ["Auto", "Light", "Dark"], (int)cfg.Appearance.Mode,
                    i => _backend.Update(cfg0 => cfg0 with { Appearance = cfg0.Appearance with { Mode = (AppearanceMode)i } }), 240);
                r = RowCard(54);
                Label("Reduce motion", "Fewer animations (applied to new surfaces).", r);
                Toggle("reducemotion", r, cfg.Appearance.ReducedMotion, v => _backend.Update(cfg0 => cfg0 with { Appearance = cfg0.Appearance with { ReducedMotion = v } }));
                break;
            }
            case 2:   // Glass
            {
                Group("Rendering mode");
                var r = RowCard(54);
                Label("Glass quality", "Compatibility never reads the screen. Maximum Fidelity asks first.", r);
                Segmented("mode", r, ["Compat", "Maximum", "Perform"], cfg.Glass.Mode switch { RenderingMode.Compatibility => 0, RenderingMode.MaximumFidelity => 1, _ => 2 },
                    i => _backend.SetGlassMode(i switch { 0 => RenderingMode.Compatibility, 1 => RenderingMode.MaximumFidelity, _ => RenderingMode.Performance }), 300);
                y += 10;
                Group("Look");
                r = RowCard(54);
                Label("Refraction", "How strongly the glass bends what is behind it.", r);
                Slider("refraction", r, cfg.Glass.RefractionStrength, 0, 2, v => _backend.Update(cfg0 => cfg0 with { Glass = cfg0.Glass with { RefractionStrength = Math.Round(v, 2) } }));
                r = RowCard(54);
                Label("Blur", "Frosting of the glass.", r);
                Slider("blur", r, cfg.Glass.BlurStrength, 0, 2, v => _backend.Update(cfg0 => cfg0 with { Glass = cfg0.Glass with { BlurStrength = Math.Round(v, 2) } }));
                r = RowCard(54);
                Label("Transparency", "Higher = more see-through.", r);
                Slider("transparency", r, cfg.Glass.Transparency, 0, 1.5, v => _backend.Update(cfg0 => cfg0 with { Glass = cfg0.Glass with { Transparency = Math.Round(v, 2) } }));
                break;
            }
            case 3:   // Dock
            {
                Group("Dock");
                var r = RowCard(54);
                Label("Reset Dock", "Back to the default apps. Your Windows apps are not touched.", r);
                Button("resetdock", r, "Reset Dock", () => { _backend.ResetDock(); _status = "Dock reset to the default apps."; });
                c.DrawText("Drag icons in the Dock to reorder; right-click one to keep, remove or quit it.", Face, (int)Math.Round(12 * s), 400, (int)X(cx + 4), (int)Y(y + 4), fg, 0.55f);
                if (_status.Length > 0)
                {
                    c.DrawText(_status, Face, (int)Math.Round(12 * s), 500, (int)X(cx + 4), (int)Y(y + 28), Accent);
                }
                break;
            }
            case 4:   // Shortcuts
            {
                Group("Keyboard shortcuts (change them in the config file for now)");
                (string, string)[] keys =
                [
                    ("Spotlight", cfg.Shortcuts.Spotlight), ("Launcher", cfg.Shortcuts.Launcher), ("Mission Control", cfg.Shortcuts.MissionControl),
                    ("Show Desktop", cfg.Shortcuts.ShowDesktop), ("Switch macOS mode on/off", cfg.Shortcuts.ToggleEnvironment), ("Emergency: restore Windows", cfg.Shortcuts.EmergencyRestore),
                ];
                foreach (var (name, chord) in keys)
                {
                    var r = RowCard(40);
                    c.DrawText(name, Face, (int)Math.Round(14 * s), 500, (int)X(cx + 14), (int)Y(r + 10), fg);
                    var (w, _) = c.Measure(chord, Face, (int)Math.Round(12.5f * s), 500);
                    var kx = X(cx + cw - 14) - w - (20 * s);
                    UiShapes.RoundRect(c, kx, Y(r + 7), w + (20 * s), 26 * s, 8 * s, veil, dark ? 0.16f : 0.1f);
                    c.DrawText(chord, Face, (int)Math.Round(12.5f * s), 500, (int)(kx + (10 * s)), (int)Y(r + 12), fg, 0.9f);
                }
                break;
            }
            case 5:   // Updates
            {
                Group("Updates");
                var r = RowCard(54);
                Label("Status", _backend.UpdateStatusText, r, 380);
                Button("checkupdates", r, "Check now", _backend.CheckForUpdates, 120);
                r = RowCard(54);
                Label("Check automatically", "Signed updates only; a failed update rolls back by itself.", r);
                Toggle("autoupdate", r, cfg.Update.CheckAutomatically, v => _backend.Update(cfg0 => cfg0 with { Update = cfg0.Update with { CheckAutomatically = v } }));
                r = RowCard(54);
                Label("Channel", "Stable is recommended.", r);
                Segmented("channel", r, ["Stable", "Beta", "Developer"], (int)cfg.Update.Channel,
                    i => _backend.Update(cfg0 => cfg0 with { Update = cfg0.Update with { Channel = (UpdateChannel)i } }), 240);
                break;
            }
            default:  // About
            {
                c.DrawText(_backend.VersionText, Face, (int)Math.Round(15 * s), 600, (int)X(cx), (int)Y(y), fg);
                y += 26;
                c.DrawText("A reversible macOS-style desktop layer. Windows stays Windows underneath.", Face, (int)Math.Round(12.5f * s), 400, (int)X(cx), (int)Y(y), fg, 0.65f);
                y += 36;
                Group("Safety");
                var r = RowCard(54);
                Label("Restore Windows now", "Undoes everything this app changed. Also: Ctrl+Alt+Shift+R.", r);
                Button("restore", r, "Restore", _backend.EmergencyRestore, 120, danger: true);
                r = RowCard(54);
                Label("Logs and diagnostics", _backend.LogDirectory, r, 380);
                Button("openlogs", r, "Open folder", () => OpenFolder(_backend.LogDirectory), 120);
                break;
            }
        }

        _controls = controls;
        _overlay.Set(c.Pixels);
    }

    private void OpenFolder(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = false })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _glass.Log.Warn("settings", $"Could not open {path}: {ex.Message}");
        }
    }

    private static string Trim(string text, int max) => text.Length <= max ? text : text[..Math.Max(1, max - 1)] + "…";

    private void Teardown()
    {
        Hide();
        _timer.Change(Timeout.Infinite, Timeout.Infinite);
        _window = null;
        _content = null;
        _overlay?.Dispose();
        _overlay = null;
        _canvas?.Dispose();
        _canvas = null;
    }

    public void Dispose()
    {
        _glass.Destroying -= Teardown;
        _timer.Dispose();
        Teardown();
    }
}
