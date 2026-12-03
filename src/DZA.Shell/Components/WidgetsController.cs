using System.Globalization;
using System.Numerics;
using DZA.Core.Calendar;
using DZA.Glass;
using DZA.Platform.Win32.Rendering;
using DZA.Platform.Win32.Shell;

namespace DZA.Shell.Components;

/// <summary>
/// The widgets panel (click the clock): today's date, a month calendar you can page through, and live system gauges (CPU, memory,
/// system drive, battery). Everything shown is read from the PC; nothing is sent anywhere. Notifications from other apps are not
/// shown here: Windows gives third-party desktop apps no supported way to read them (use Windows' own notification centre, Win+N).
/// </summary>
public sealed class WidgetsController : IDisposable
{
    private const string Face = "Segoe UI";
    private const string Icons = "Segoe MDL2 Assets";
    private const float PanelWidthDp = 340, PanelHeightDp = 548, MarginDp = 36;
    private const uint Accent = 0xFF453A;

    private sealed record Region(string Id, float X, float Y, float W, float H)
    {
        public bool Contains(float px, float py) => px >= X && px <= X + W && py >= Y && py <= Y + H;
    }

    private readonly IGlassHost _glass;
    private readonly SystemStats _stats = new();
    private readonly System.Threading.Timer _timer;
    private OverlayTexture? _overlay;
    private PanelContent? _content;
    private GlassWindow? _window;
    private TextCanvas? _canvas;
    private List<Region> _regions = [];
    private float _scale = 1;
    private int _winW, _winH;
    private bool _visible;
    private int _year, _month;
    private SystemSnapshot? _snapshot;
    private string? _hover;
    private string? _pressed;

    public WidgetsController(IGlassHost glass)
    {
        _glass = glass;
        _glass.Destroying += Teardown;
        _timer = new System.Threading.Timer(_ => _glass.Host.Post(Tick), null, Timeout.Infinite, Timeout.Infinite);
    }

    public bool IsVisible => _visible;
    public bool WindowVisible => _window?.IsVisible ?? false;
    public string Summary => _snapshot is { } s ? $"cpu {s.CpuPercent:0}% memory {s.MemoryPercent:0}% disk free {s.DiskFreeBytes / 1_000_000_000}GB month {_year}-{_month:00}" : "no data yet";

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
        var today = DateTime.Today;
        _year = today.Year;
        _month = today.Month;
        _snapshot = _stats.Read();
        _visible = true;
        var barHeight = (int)Math.Round(26 * _scale);
        var x = monitor.Bounds.Right - (int)Math.Round(8 * _scale) - (int)Math.Round((MarginDp + PanelWidthDp) * _scale);
        var y = monitor.Bounds.Top + barHeight + (int)Math.Round(4 * _scale) - (int)Math.Round(MarginDp * _scale);
        _window!.Dark = _glass.IsDark;
        _window.SetBounds(_window.CurrentOptionsWithPosition(x, y));
        _content!.SetOpen(true);
        _content.SetPills();
        _window.Show();
        _window.Activate();
        Draw();
        _timer.Change(2000, 2000);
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

    private void Tick()
    {
        if (!_visible)
        {
            return;
        }
        _snapshot = _stats.Read();
        Draw();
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
        _content.Moved += (x, y) =>
        {
            var id = _regions.FirstOrDefault(r => r.Contains(x, y))?.Id;
            if (id != _hover)
            {
                _hover = id;
                var r = _regions.FirstOrDefault(q => q.Id == id);
                if (r is null)
                {
                    _content.SetPills();
                }
                else
                {
                    _content.SetPills(new PillSpec(new Vector4(r.X, r.Y, r.W, r.H), r.H / 2, 1));
                }
            }
        };
        _content.Left += () => { _hover = null; _content.SetPills(); };
        _content.Down += (x, y, b) => _pressed = b == PointerButton.Left ? _regions.FirstOrDefault(r => r.Contains(x, y))?.Id : null;
        _content.Up += (x, y, b) =>
        {
            var pressed = _pressed;
            _pressed = null;
            if (b != PointerButton.Left || pressed is null || _regions.FirstOrDefault(r => r.Contains(x, y))?.Id != pressed)
            {
                return;
            }
            switch (pressed)
            {
                case "prev":
                    (_year, _month) = CalendarMonth.Shift(_year, _month, -1);
                    break;
                case "next":
                    (_year, _month) = CalendarMonth.Shift(_year, _month, 1);
                    break;
                case "today":
                    _year = DateTime.Today.Year;
                    _month = DateTime.Today.Month;
                    break;
            }
            Draw();
        };
        _content.KeyPressed += vk => { if (vk == 0x1B) { Hide(); } };
        _window = _glass.CreateWindow(_content, monitor.Bounds.Left, monitor.Bounds.Top, _winW, _winH, activatable: true);
        _window.Deactivated += () => _glass.Host.Post(Hide);
    }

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
        var c = _canvas;
        c.Clear();
        var regions = new List<Region>();
        var ox = MarginDp * s;
        var oy = MarginDp * s;
        float X(float dp) => ox + (dp * s);
        float Y(float dp) => oy + (dp * s);
        var culture = CultureInfo.CurrentCulture;
        var now = DateTime.Now;

        // Header: weekday, date.
        c.DrawText(now.ToString("dddd", culture).ToUpper(culture), Face, (int)Math.Round(12 * s), 600, (int)X(22), (int)Y(18), Accent, 1f);
        c.DrawText(now.ToString("MMMM d", culture), Face, (int)Math.Round(28 * s), 700, (int)X(22), (int)Y(34), fg);
        var timeText = now.ToString("t", culture);
        var (tw, _) = c.Measure(timeText, Face, (int)Math.Round(28 * s), 300);
        c.DrawText(timeText, Face, (int)Math.Round(28 * s), 300, (int)(X(318) - tw), (int)Y(34), fg, 0.75f);

        // Calendar card.
        UiShapes.RoundRect(c, X(14), Y(88), 312 * s, 252 * s, 18 * s, card, cardAlpha);
        var title = new DateTime(_year, _month, 1).ToString("MMMM yyyy", culture);
        c.DrawText(title, Face, (int)Math.Round(15 * s), 600, (int)X(28), (int)Y(100), fg);
        UiShapes.CenteredText(c, "", Icons, (int)Math.Round(14 * s), 400, X(270), Y(110), fg, 0.9f);
        UiShapes.CenteredText(c, "", Icons, (int)Math.Round(14 * s), 400, X(304), Y(110), fg, 0.9f);
        regions.Add(new Region("prev", X(254), Y(96), 32 * s, 28 * s));
        regions.Add(new Region("next", X(288), Y(96), 32 * s, 28 * s));
        regions.Add(new Region("today", X(28), Y(98), 160 * s, 24 * s));

        var first = culture.DateTimeFormat.FirstDayOfWeek;
        var colW = 296f / 7;
        var order = CalendarMonth.WeekdayOrder(first);
        for (var i = 0; i < 7; i++)
        {
            var letter = culture.DateTimeFormat.GetShortestDayName(order[i]);
            UiShapes.CenteredText(c, letter, Face, (int)Math.Round(11 * s), 600, X(22 + (colW * i) + (colW / 2)), Y(138), fg, 0.5f);
        }
        var grid = CalendarMonth.Build(_year, _month, DateOnly.FromDateTime(DateTime.Today), first);
        for (var i = 0; i < 42; i++)
        {
            var day = grid[i];
            var cx = X(22 + (colW * (i % 7)) + (colW / 2));
            var cy = Y(160 + ((i / 7) * 28.5f));
            if (day.IsToday)
            {
                UiShapes.Circle(c, cx, cy, 12 * s, Accent);
            }
            UiShapes.CenteredText(c, day.Date.Day.ToString(culture), Face, (int)Math.Round(13 * s), day.IsToday ? 700 : 400, cx, cy,
                day.IsToday ? 0xFFFFFFu : fg, day.IsToday ? 1f : day.InMonth ? (day.IsWeekend ? 0.6f : 0.95f) : 0.25f);
        }

        // System card.
        UiShapes.RoundRect(c, X(14), Y(348), 312 * s, 140 * s, 18 * s, card, cardAlpha);
        c.DrawText("This PC", Face, (int)Math.Round(13 * s), 600, (int)X(28), (int)Y(358), fg, 0.8f);
        var snap = _snapshot;
        void Gauge(float y, string label, double percent, string value, uint color)
        {
            c.DrawText(label, Face, (int)Math.Round(12 * s), 400, (int)X(28), (int)Y(y), fg, 0.85f);
            var (vw, _) = c.Measure(value, Face, (int)Math.Round(12 * s), 400);
            c.DrawText(value, Face, (int)Math.Round(12 * s), 400, (int)(X(312) - vw), (int)Y(y), fg, 0.6f);
            UiShapes.RoundRect(c, X(28), Y(y + 19), 284 * s, 5 * s, 2.5f * s, fg, 0.14f);
            UiShapes.RoundRect(c, X(28), Y(y + 19), Math.Max(5 * s, 284 * s * (float)Math.Clamp(percent / 100, 0, 1)), 5 * s, 2.5f * s, color);
        }
        if (snap is not null)
        {
            Gauge(380, "CPU", snap.CpuPercent, $"{snap.CpuPercent:0}%", 0x2F7BFF);
            Gauge(410, "Memory", snap.MemoryPercent, $"{snap.MemoryPercent:0}% of {snap.MemoryTotalBytes / 1_073_741_824.0:0.#} GB", 0x30D158);
            var usedDisk = snap.DiskTotalBytes == 0 ? 0 : 100.0 * (snap.DiskTotalBytes - snap.DiskFreeBytes) / snap.DiskTotalBytes;
            Gauge(440, "System drive", usedDisk, $"{snap.DiskFreeBytes / 1_073_741_824.0:0} GB free", 0xFF9F0A);
        }
        var battery = PowerInfo.Battery();
        c.DrawText(battery is null ? "Battery: none (desktop PC)" : $"Battery {battery.Percent}% - {(battery.Charging ? "charging" : battery.PluggedIn ? "plugged in" : "on battery")}",
            Face, (int)Math.Round(12 * s), 400, (int)X(28), (int)Y(468), fg, 0.6f);

        // Notifications note.
        c.DrawText("Notifications from other apps stay in Windows'", Face, (int)Math.Round(11 * s), 400, (int)X(22), (int)Y(500), fg, 0.5f);
        c.DrawText("own notification centre (Win+N).", Face, (int)Math.Round(11 * s), 400, (int)X(22), (int)Y(516), fg, 0.5f);

        _regions = regions;
        _overlay.Set(c.Pixels);
    }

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
