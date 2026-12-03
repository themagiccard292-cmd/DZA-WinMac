using System.Numerics;
using DZA.Core.Dock;
using DZA.Glass;
using DZA.Platform.Win32.Rendering;
using DZA.Platform.Win32.Shell;

namespace DZA.Shell.Components;

/// <summary>
/// Mission Control: a full-screen frosted overview of every open window as a grid of cards (app icon, name, window title).
/// Click a card to bring that window forward, click its x to close it, Esc or an empty click to leave. Also hosts Show Desktop.
/// Cards do not show live window pictures yet - that needs the DWM thumbnail API and a real-GPU test.
/// </summary>
public sealed class MissionControlController : IDisposable
{
    private const string Face = "Segoe UI";
    private const float CardAspect = 1.5f;

    private sealed record Card(AppWindow Window, string AppName, float X, float Y, float W, float H);

    private readonly IGlassHost _glass;
    private readonly IconCache _icons;
    private readonly string _selfId = DockApp.MakeId(Environment.ProcessPath ?? string.Empty);
    private OverlayTexture? _overlay;
    private PanelContent? _content;
    private GlassWindow? _window;
    private TextCanvas? _canvas;
    private List<Card> _cards = [];
    private IReadOnlyList<nint> _hiddenForDesktop = [];
    private Vector2 _origin;
    private float _scale = 1;
    private int _w, _h;
    private int _hover = -1;
    private bool _visible;
    private int _redrawQueued;

    public MissionControlController(IGlassHost glass, IconCache icons)
    {
        _glass = glass;
        _icons = icons;
        _glass.Destroying += Teardown;
    }

    public bool IsVisible => _visible;
    public bool WindowVisible => _window?.IsVisible ?? false;
    public int CardCount => _cards.Count;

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

    /// <summary>Show Desktop: minimises every window; calling it again restores them.</summary>
    public void ToggleShowDesktop()
    {
        if (_hiddenForDesktop.Count > 0)
        {
            WindowEnumerator.Restore(_hiddenForDesktop);
            _hiddenForDesktop = [];
        }
        else
        {
            _hiddenForDesktop = WindowEnumerator.MinimizeAll();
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
        _hover = -1;
        Layout();
        _window!.Dark = _glass.IsDark;
        _window.SetBounds(_window.CurrentOptionsWithPosition(monitor.Bounds.Left, monitor.Bounds.Top));
        _content!.SetOpen(true);
        _content.SetPills();
        _window.Show();
        _window.Activate();
        Redraw();
    }

    public void Hide()
    {
        if (!_visible)
        {
            return;
        }
        _visible = false;
        _window?.Hide();
    }

    private void EnsureWindow(DZA.Platform.Win32.Display.MonitorDescriptor monitor)
    {
        if (_window is not null)
        {
            return;
        }
        var s = _scale = (float)monitor.Scale;
        _w = monitor.Bounds.Width;
        _h = monitor.Bounds.Height;
        var ow = (int)(_w * 0.9f);
        var oh = (int)(_h * 0.86f);
        _origin = new Vector2((_w - ow) / 2f, _h * 0.07f);
        _overlay = new OverlayTexture(_glass.Device!, ow, oh);
        _canvas = new TextCanvas(ow, oh);
        _content = new PanelContent(_overlay, _w, _h, s)
        {
            PanelRect = new Vector4(0, 0, _w, _h),
            CornerRadius = 0,
            Bezel = 2,
            Dispersion = 0,
            ShadowSize = 1,
            OverlayOrigin = _origin,
            RiseScale = 0,
            TransparencyFactor = 0.55f,
            BlurFactor = 1.6f,
        };
        _content.Moved += OnMoved;
        _content.Left += () => { if (_hover != -1) { _hover = -1; UpdateHover(); } };
        _content.Up += OnUp;
        _content.KeyPressed += vk => { if (vk == 0x1B) { Hide(); } };
        _window = _glass.CreateWindow(_content, monitor.Bounds.Left, monitor.Bounds.Top, _w, _h, activatable: true);
        _window.Deactivated += () => _glass.Host.Post(Hide);
    }

    private void Layout()
    {
        var windows = WindowEnumerator.Snapshot();
        var apps = windows.Where(w => DockApp.MakeId(w.ExePath) != _selfId).Take(16).ToList();
        _cards = [];
        if (apps.Count == 0 || _overlay is null)
        {
            return;
        }
        var s = _scale;
        float areaW = _overlay.Width, areaH = _overlay.Height - (60 * s);
        var cols = Math.Clamp((int)Math.Ceiling(Math.Sqrt(apps.Count * areaW / areaH)), 1, apps.Count);
        var rows = (int)Math.Ceiling(apps.Count / (double)cols);
        var gap = 22 * s;
        var cardW = Math.Min(Math.Min((areaW - (gap * (cols + 1))) / cols, ((areaH - (gap * (rows + 1))) / rows) * CardAspect), 340 * s);
        var cardH = cardW / CardAspect;
        var totalW = (cols * cardW) + ((cols - 1) * gap);
        var totalH = (rows * cardH) + ((rows - 1) * gap);
        var startX = _origin.X + ((areaW - totalW) / 2);
        var startY = _origin.Y + (60 * s) + ((areaH - totalH) / 2);
        for (var i = 0; i < apps.Count; i++)
        {
            var col = i % cols;
            var row = i / cols;
            _cards.Add(new Card(apps[i], WindowEnumerator.FriendlyName(apps[i].ExePath),
                startX + (col * (cardW + gap)), startY + (row * (cardH + gap)), cardW, cardH));
        }
    }

    // ---- input -------------------------------------------------------------------------------------------------

    private int CardAt(float x, float y) => _cards.FindIndex(c => x >= c.X && x <= c.X + c.W && y >= c.Y && y <= c.Y + c.H);

    private bool OnClose(Card c, float x, float y)
    {
        var cx = c.X + (16 * _scale);
        var cy = c.Y + (16 * _scale);
        return ((x - cx) * (x - cx)) + ((y - cy) * (y - cy)) <= (13 * _scale * 13 * _scale);
    }

    private void OnMoved(float x, float y)
    {
        var i = CardAt(x, y);
        if (i != _hover)
        {
            _hover = i;
            UpdateHover();
        }
    }

    private void UpdateHover()
    {
        if (_content is null)
        {
            return;
        }
        if (_hover < 0 || _hover >= _cards.Count)
        {
            _content.SetPills();
            return;
        }
        var c = _cards[_hover];
        _content.SetPills(new PillSpec(new Vector4(c.X - (6 * _scale), c.Y - (6 * _scale), c.W + (12 * _scale), c.H + (12 * _scale)), 22 * _scale, 1));
    }

    private void OnUp(float x, float y, PointerButton button)
    {
        if (button != PointerButton.Left)
        {
            return;
        }
        var i = CardAt(x, y);
        if (i < 0)
        {
            Hide();
            return;
        }
        var card = _cards[i];
        if (OnClose(card, x, y))
        {
            WindowEnumerator.CloseWindow(card.Window.Handle);
            Task.Delay(500).ContinueWith(_ => _glass.Host.Post(() =>
            {
                if (_visible)
                {
                    Layout();
                    UpdateHover();
                    Redraw();
                }
            }), TaskScheduler.Default);
            return;
        }
        Hide();
        WindowEnumerator.ActivateWindow(card.Window.Handle);
    }

    // ---- drawing -----------------------------------------------------------------------------------------------

    private void ScheduleRedraw()
    {
        if (Interlocked.Exchange(ref _redrawQueued, 1) == 1)
        {
            return;
        }
        Task.Delay(90).ContinueWith(_ => _glass.Host.Post(() =>
        {
            Interlocked.Exchange(ref _redrawQueued, 0);
            if (_visible)
            {
                Redraw();
            }
        }), TaskScheduler.Default);
    }

    private void Redraw()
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
        float X(float x) => x - _origin.X;
        float Y(float y) => y - _origin.Y;

        var headline = _cards.Count == 0 ? "No open windows" : _cards.Count == 1 ? "1 window" : $"{_cards.Count} windows";
        UiShapes.CenteredText(c, headline, Face, (int)Math.Round(15 * s), 600, _overlay.Width / 2f, 22 * s, fg, 0.75f);

        var namePx = (int)Math.Round(14 * s);
        var titlePx = (int)Math.Round(12 * s);
        foreach (var card in _cards)
        {
            UiShapes.RoundRect(c, X(card.X), Y(card.Y), card.W, card.H, 16 * s, veil, dark ? 0.10f : 0.07f);
            var size = (int)Math.Min(card.H * 0.42f, 76 * s);
            var key = card.Window.ExePath;
            var ix = (int)X(card.X + ((card.W - size) / 2));
            var iy = (int)Y(card.Y + (card.H * 0.17f));
            if (_icons.TryGet(key, out var pixels) && pixels is not null)
            {
                c.DrawImage(pixels, 128, 128, ix, iy, size, size);
            }
            else
            {
                UiShapes.RoundRect(c, ix, iy, size, size, size * 0.225f, fg, 0.12f);
                if (!_icons.TryGet(key, out _))
                {
                    _icons.Request(key, () => _glass.Host.Post(ScheduleRedraw));
                }
            }
            UiShapes.CenteredText(c, Fit(c, card.AppName, namePx, 600, card.W - (24 * s)), Face, namePx, 600, X(card.X + (card.W / 2)), Y(card.Y + (card.H * 0.17f) + size + (16 * s)), fg);
            UiShapes.CenteredText(c, Fit(c, card.Window.Title, titlePx, 400, card.W - (24 * s)), Face, titlePx, 400, X(card.X + (card.W / 2)), Y(card.Y + (card.H * 0.17f) + size + (36 * s)), fg, 0.6f);

            // Close button: a red traffic-light dot.
            UiShapes.Circle(c, X(card.X + (16 * s)), Y(card.Y + (16 * s)), 7.6f * s, 0x000000, 0.22f);
            UiShapes.Circle(c, X(card.X + (16 * s)), Y(card.Y + (16 * s)), 7 * s, 0xFF5F57);
            UiShapes.Circle(c, X(card.X + (16 * s)), Y(card.Y + (16 * s)) - (1.8f * s), 4.2f * s, 0xFFFFFF, 0.22f);
            UiShapes.CenteredText(c, "×", Face, (int)Math.Round(11 * s), 700, X(card.X + (16 * s)), Y(card.Y + (16 * s)) - (0.5f * s), 0x3A1A00, 0.75f);
        }
        _overlay.Set(c.Pixels);
    }

    private static string Fit(TextCanvas c, string text, int px, int weight, float maxWidth)
    {
        if (c.Measure(text, Face, px, weight).Width <= maxWidth)
        {
            return text;
        }
        var t = text;
        while (t.Length > 1 && c.Measure(t + "…", Face, px, weight).Width > maxWidth)
        {
            t = t[..^1];
        }
        return t + "…";
    }

    private void Teardown()
    {
        Hide();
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
        Teardown();
    }
}
