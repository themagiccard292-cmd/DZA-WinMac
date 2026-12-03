using System.Diagnostics;
using System.Numerics;
using DZA.Core.Logging;
using DZA.Glass;
using DZA.Platform.Win32.Rendering;
using DZA.Platform.Win32.Shell;

namespace DZA.Shell.Components;

/// <summary>
/// Control Center: a glass panel under the menu bar with the controls Windows lets an app drive through documented APIs:
/// Wi-Fi and Bluetooth radios, appearance (dark / light), the default speaker's volume and mute, what is playing (with
/// play / pause / skip), and shortcuts into the matching Windows Settings pages. Controls that do not exist on this PC are
/// shown as unavailable rather than faked.
/// </summary>
public sealed class ControlCenterController : IDisposable
{
    private const string Face = "Segoe UI";
    private const string Icons = "Segoe MDL2 Assets";
    private const float PanelWidthDp = 340, PanelHeightDp = 432, MarginDp = 36;
    private const uint Accent = 0x2F7BFF;

    private sealed record Region(string Id, float X, float Y, float W, float H)
    {
        public bool Contains(float px, float py) => px >= X && px <= X + W && py >= Y && py <= Y + H;
    }

    private readonly IGlassHost _glass;
    private readonly Action<bool> _setDark;
    private readonly System.Threading.Timer _timer;
    private OverlayTexture? _overlay;
    private PanelContent? _content;
    private GlassWindow? _window;
    private TextCanvas? _canvas;
    private List<Region> _regions = [];
    private float _scale = 1;
    private int _winW, _winH;
    private bool _visible;
    private bool? _wifi, _bluetooth;
    private bool _wifiKnown, _btKnown;
    private (float Volume, bool Muted)? _audio;
    private MediaInfo? _media;
    private string? _pressed;
    private bool _sliding;
    private string? _hover;
    private int _refreshing;

    public ControlCenterController(IGlassHost glass, Action<bool> setDark)
    {
        _glass = glass;
        _setDark = setDark;
        _glass.Destroying += Teardown;
        _timer = new System.Threading.Timer(_ => _glass.Host.Post(() => { if (_visible) { Refresh(); } }), null, Timeout.Infinite, Timeout.Infinite);
    }

    public bool IsVisible => _visible;
    public bool WindowVisible => _window?.IsVisible ?? false;

    /// <summary>Summary for diagnostics and the smoke test.</summary>
    public string Summary => $"wifi={Show3(_wifi, _wifiKnown)} bluetooth={Show3(_bluetooth, _btKnown)} volume={(_audio is { } a ? $"{a.Volume:P0}{(a.Muted ? " muted" : string.Empty)}" : "n/a")} media={(_media?.Title ?? "none")}";

    private static string Show3(bool? v, bool known) => !known ? "?" : v is null ? "unavailable" : v.Value ? "on" : "off";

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

    public void Show()
    {
        if (!_glass.IsActive || _glass.Device is null || _glass.Monitor is not { } monitor)
        {
            return;
        }
        EnsureWindow(monitor);
        _visible = true;
        var barHeight = (int)Math.Round(26 * _scale);
        var x = monitor.Bounds.Right - (int)Math.Round(8 * _scale) - (int)Math.Round((MarginDp + PanelWidthDp) * _scale);
        var y = monitor.Bounds.Top + barHeight + (int)Math.Round(4 * _scale) - (int)Math.Round(MarginDp * _scale);
        _window!.Dark = _glass.IsDark;
        _window.SetBounds(_window.CurrentOptionsWithPosition(x, y));
        _content!.SetOpen(true);
        _window.Show();
        _window.Activate();
        Refresh();
        Redraw();
        _timer.Change(2500, 2500);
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

    /// <summary>Redraws after an appearance change while open.</summary>
    public void Redraw()
    {
        if (_visible)
        {
            Draw();
        }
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
            CornerRadius = 26 * _scale,
            Bezel = 20 * _scale,
            ShadowSize = 28 * _scale,
        };
        _content.Moved += OnMoved;
        _content.Left += () => { _hover = null; ApplyHover(); };
        _content.Down += OnDown;
        _content.Up += OnUp;
        _content.KeyPressed += vk => { if (vk == 0x1B) { Hide(); } };
        _window = _glass.CreateWindow(_content, monitor.Bounds.Left, monitor.Bounds.Top, _winW, _winH, activatable: true);
        _window.Deactivated += () => _glass.Host.Post(Hide);
    }

    // ---- state ---------------------------------------------------------------------------------------------------

    private void Refresh()
    {
        _audio = AudioEndpoint.Read();
        if (Interlocked.Exchange(ref _refreshing, 1) == 1)
        {
            return;
        }
        Task.Run(async () =>
        {
            try
            {
                var wifi = await SystemRadios.GetAsync(RadioKind.WiFi).ConfigureAwait(false);
                var bt = await SystemRadios.GetAsync(RadioKind.Bluetooth).ConfigureAwait(false);
                var media = await NowPlaying.GetAsync().ConfigureAwait(false);
                _glass.Host.Post(() =>
                {
                    _wifi = wifi;
                    _bluetooth = bt;
                    _wifiKnown = _btKnown = true;
                    _media = media;
                    Redraw();
                });
            }
            finally
            {
                Interlocked.Exchange(ref _refreshing, 0);
            }
        });
    }

    // ---- input ---------------------------------------------------------------------------------------------------

    private Region? At(float x, float y) => _regions.FirstOrDefault(r => r.Contains(x, y));

    private void OnMoved(float x, float y)
    {
        if (_sliding)
        {
            SetVolumeFromX(x);
            return;
        }
        var id = At(x, y)?.Id;
        if (id != _hover)
        {
            _hover = id;
            ApplyHover();
        }
    }

    private void ApplyHover()
    {
        if (_content is null)
        {
            return;
        }
        var r = _hover is null || _hover == "slider" ? null : _regions.FirstOrDefault(q => q.Id == _hover);
        if (r is null)
        {
            _content.SetPills();
            return;
        }
        _content.SetPills(new PillSpec(new Vector4(r.X, r.Y, r.W, r.H), 12 * _scale, 1));
    }

    private void OnDown(float x, float y, PointerButton button)
    {
        if (button != PointerButton.Left)
        {
            return;
        }
        _pressed = At(x, y)?.Id;
        if (_pressed == "slider")
        {
            _sliding = true;
            SetVolumeFromX(x);
        }
    }

    private void OnUp(float x, float y, PointerButton button)
    {
        var pressed = _pressed;
        _pressed = null;
        if (_sliding)
        {
            _sliding = false;
            return;
        }
        if (button != PointerButton.Left || pressed is null || At(x, y)?.Id != pressed)
        {
            return;
        }
        Click(pressed);
    }

    private void SetVolumeFromX(float x)
    {
        var slider = _regions.FirstOrDefault(r => r.Id == "slider");
        if (slider is null)
        {
            return;
        }
        var v = Math.Clamp((x - slider.X) / slider.W, 0f, 1f);
        if (_audio is { } a && Math.Abs(a.Volume - v) < 0.005f)
        {
            return;
        }
        AudioEndpoint.SetVolume(v);
        _audio = (v, _audio?.Muted ?? false);
        Draw();
    }

    private void Click(string id)
    {
        switch (id)
        {
            case "wifi":
                Toggle(RadioKind.WiFi, _wifi);
                break;
            case "bt":
                Toggle(RadioKind.Bluetooth, _bluetooth);
                break;
            case "dark":
                _setDark(!_glass.IsDark);
                _glass.Host.Post(() => { _window!.Dark = _glass.IsDark; Redraw(); });
                break;
            case "mute":
                if (_audio is { } a)
                {
                    AudioEndpoint.SetMute(!a.Muted);
                    _audio = (a.Volume, !a.Muted);
                    Draw();
                }
                break;
            case "play":
                _ = NowPlaying.TogglePlayPauseAsync().ContinueWith(_ => _glass.Host.Post(Refresh), TaskScheduler.Default);
                break;
            case "next":
                _ = NowPlaying.NextAsync().ContinueWith(_ => _glass.Host.Post(Refresh), TaskScheduler.Default);
                break;
            case "prev":
                _ = NowPlaying.PreviousAsync().ContinueWith(_ => _glass.Host.Post(Refresh), TaskScheduler.Default);
                break;
            case "l0":
                OpenSettings("ms-settings:display");
                break;
            case "l1":
                OpenSettings("ms-settings:sound");
                break;
            case "l2":
                OpenSettings("ms-settings:network");
                break;
            case "l3":
                OpenSettings("ms-settings:notifications");
                break;
        }
    }

    private void Toggle(RadioKind kind, bool? current)
    {
        if (current is null)
        {
            return;
        }
        Task.Run(async () =>
        {
            var ok = await SystemRadios.SetAsync(kind, !current.Value).ConfigureAwait(false);
            if (!ok)
            {
                _glass.Log.Warn("controlcenter", $"Windows did not allow changing {kind}.");
            }
            _glass.Host.Post(Refresh);
        });
    }

    private void OpenSettings(string uri)
    {
        Hide();
        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _glass.Log.Warn("controlcenter", $"Could not open {uri}: {ex.Message}");
        }
    }

    // ---- drawing -------------------------------------------------------------------------------------------------

    private void Draw()
    {
        if (_canvas is null || _overlay is null)
        {
            return;
        }
        var s = _scale;
        var dark = _glass.IsDark;
        var fg = dark ? 0xFFFFFFu : 0x16161Au;
        var card = dark ? 0xFFFFFFu : 0x000000u;
        var cardAlpha = dark ? 0.10f : 0.055f;
        var off = dark ? 0xFFFFFFu : 0x000000u;
        var offAlpha = dark ? 0.20f : 0.14f;
        var c = _canvas;
        c.Clear();
        var regions = new List<Region>();
        var ox = MarginDp * s;
        var oy = MarginDp * s;
        float X(float dp) => ox + (dp * s);
        float Y(float dp) => oy + (dp * s);
        void Card(float x, float y, float w, float h) => UiShapes.RoundRect(c, X(x), Y(y), w * s, h * s, 18 * s, card, cardAlpha);
        var small = (int)Math.Round(12 * s);
        var body = (int)Math.Round(14 * s);
        var glyphPx = (int)Math.Round(17 * s);

        void Toggle(string id, string glyph, string label, string sub, bool on, bool enabled, float x, float y, float w)
        {
            var r = 18f;
            var cx = X(x + 12 + r);
            var cy = Y(y + 28);
            UiShapes.Circle(c, cx, cy, r * s, on && enabled ? Accent : off, on && enabled ? 1f : offAlpha);
            UiShapes.CenteredText(c, glyph, Icons, glyphPx, 400, cx, cy, on && enabled ? 0xFFFFFF : fg, enabled ? 1f : 0.4f);
            var tx = (int)X(x + 12 + (2 * r) + 10);
            c.DrawText(label, Face, body, 600, tx, (int)Y(y + 10), fg, enabled ? 1f : 0.5f);
            c.DrawText(sub, Face, small, 400, tx, (int)Y(y + 30), fg, 0.55f);
            if (enabled)
            {
                regions.Add(new Region(id, X(x), Y(y), w * s, 56 * s));
            }
        }

        // Connectivity card.
        Card(14, 14, 312, 112);
        Toggle("wifi", "", "Wi-Fi", Describe(_wifi, _wifiKnown), _wifi == true, _wifi is not null, 14, 14, 312);
        Toggle("bt", "", "Bluetooth", Describe(_bluetooth, _btKnown), _bluetooth == true, _bluetooth is not null, 14, 70, 312);

        // Appearance and mute.
        Card(14, 134, 152, 76);
        Toggle("dark", "", "Dark Mode", dark ? "On" : "Off", dark, true, 14, 134 + 8, 152);
        Card(174, 134, 152, 76);
        var muted = _audio?.Muted ?? false;
        Toggle("mute", muted ? "" : "", "Mute", _audio is null ? "No speaker" : muted ? "On" : "Off", muted, _audio is not null, 174, 134 + 8, 152);

        // Sound.
        Card(14, 218, 312, 64);
        c.DrawText("Sound", Face, body, 600, (int)X(28), (int)Y(228), fg);
        var sx = X(28);
        var sy = Y(256);
        var sw = 284 * s;
        var level = _audio is { } au ? (au.Muted ? 0f : au.Volume) : 0f;
        UiShapes.RoundRect(c, sx, sy - (5 * s), sw, 10 * s, 5 * s, off, offAlpha);
        if (level > 0.001f)
        {
            UiShapes.RoundRect(c, sx, sy - (5 * s), Math.Max(10 * s, sw * level), 10 * s, 5 * s, 0xFFFFFF, 0.95f);
        }
        if (_audio is not null)
        {
            regions.Add(new Region("slider", sx, sy - (14 * s), sw, 28 * s));
        }

        // Now Playing.
        Card(14, 290, 312, 76);
        if (_media is { } m)
        {
            c.DrawText(Trim(m.Title, 30), Face, body, 600, (int)X(28), (int)Y(300), fg);
            c.DrawText(Trim(string.IsNullOrWhiteSpace(m.Artist) ? m.Source : m.Artist, 36), Face, small, 400, (int)X(28), (int)Y(320), fg, 0.55f);
            var by = Y(346);
            UiShapes.CenteredText(c, "", Icons, glyphPx, 400, X(213), by, fg);
            UiShapes.CenteredText(c, m.Playing ? "" : "", Icons, (int)(glyphPx * 1.2), 400, X(247), by, fg);
            UiShapes.CenteredText(c, "", Icons, glyphPx, 400, X(281), by, fg);
            regions.Add(new Region("prev", X(197), Y(330), 32 * s, 32 * s));
            regions.Add(new Region("play", X(231), Y(330), 32 * s, 32 * s));
            regions.Add(new Region("next", X(265), Y(330), 32 * s, 32 * s));
        }
        else
        {
            c.DrawText("Not Playing", Face, body, 600, (int)X(28), (int)Y(312), fg, 0.8f);
            c.DrawText("Start music or a video to control it here.", Face, small, 400, (int)X(28), (int)Y(334), fg, 0.55f);
        }

        // Shortcuts into Windows Settings.
        var labels = new[] { "Display", "Sound", "Network", "Alerts" };
        var bw = (312 - (3 * 6)) / 4f;
        for (var i = 0; i < 4; i++)
        {
            var bx = 14 + (i * (bw + 6));
            Card(bx, 374, bw, 44);
            UiShapes.CenteredText(c, labels[i], Face, small, 500, X(bx + (bw / 2)), Y(396), fg);
            regions.Add(new Region("l" + i, X(bx), Y(374), bw * s, 44 * s));
        }

        _regions = regions;
        _overlay.Set(c.Pixels);
    }

    private static string Describe(bool? v, bool known) => !known ? "Checking…" : v is null ? "Not available" : v.Value ? "On" : "Off";

    private static string Trim(string t, int max) => t.Length <= max ? t : t[..(max - 1)] + "…";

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
