using System.Diagnostics;
using System.Numerics;
using DZA.Core.Logging;
using DZA.Core.Search;
using DZA.Glass;
using DZA.Platform.Win32.Rendering;
using DZA.Platform.Win32.Shell;

namespace DZA.Shell.Components;

/// <summary>
/// The launcher (Launchpad): a full-screen frosted glass sheet with every installed application as a paged icon grid.
/// Type to filter, wheel or arrow keys to change page, click to open, Esc or a click on the empty area to close.
/// The list is Windows' own Start Menu list; nothing is indexed to disk.
/// </summary>
public sealed class LauncherController : IDisposable
{
    private const string Face = "Segoe UI";
    private const int Columns = 7;

    private readonly IGlassHost _glass;
    private readonly IconCache _icons;
    private OverlayTexture? _overlay;
    private PanelContent? _content;
    private GlassWindow? _window;
    private TextCanvas? _canvas;
    private IReadOnlyList<Candidate> _apps = [];
    private IReadOnlyList<Candidate> _filtered = [];
    private DateTime _loadedAt = DateTime.MinValue;
    private int _loading;
    private string _query = string.Empty;
    private int _page;
    private int _hover = -1;
    private bool _visible;
    private int _redrawQueued;
    private float _scale = 1;
    private int _w, _h, _rows;
    private float _cellW, _cellH, _gridX, _gridY, _icon;
    private float _searchX, _searchY, _searchW, _searchH;
    private Vector2 _origin;

    public LauncherController(IGlassHost glass, IconCache icons)
    {
        _glass = glass;
        _icons = icons;
        _glass.Destroying += Teardown;
    }

    public bool IsVisible => _visible;
    public bool WindowVisible => _window?.IsVisible ?? false;
    public int AppCount => _apps.Count;
    public int PageCount => Math.Max(1, (int)Math.Ceiling(_filtered.Count / (double)PageSize));
    private int PageSize => Columns * _rows;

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

    public void TypeForTesting(string text)
    {
        foreach (var ch in text)
        {
            OnChar(ch);
        }
    }

    public int FilteredCount => _filtered.Count;

    public void Show()
    {
        if (!_glass.IsActive || _glass.Device is null || _glass.Monitor is not { } monitor)
        {
            return;
        }
        EnsureWindow(monitor);
        LoadApps();
        _query = string.Empty;
        _page = 0;
        _hover = -1;
        ApplyFilter();
        _visible = true;
        _window!.Dark = _glass.IsDark;
        _window.SetBounds(_window.CurrentOptionsWithPosition(monitor.Bounds.Left, monitor.Bounds.Top));
        _content!.SetOpen(true);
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
        _cellW = Math.Min(150 * s, _w * 0.8f / Columns);
        _cellH = _cellW * 1.08f;
        _icon = Math.Min(_cellW * 0.52f, 84 * s);
        _searchW = 300 * s;
        _searchH = 34 * s;
        _searchX = (_w - _searchW) / 2;
        _searchY = Math.Max(24 * s, _h * 0.06f);
        _rows = Math.Clamp((int)((_h - _searchY - _searchH - (150 * s)) / _cellH), 2, 5);
        var gridW = Columns * _cellW;
        var gridH = _rows * _cellH;
        _gridX = (_w - gridW) / 2;
        _gridY = Math.Max(_searchY + _searchH + (36 * s), ((_h - gridH) / 2) + (24 * s));

        var ox = (int)(_gridX - (30 * s));
        var oy = (int)(_searchY - (10 * s));
        var ow = (int)(gridW + (60 * s));
        var oh = (int)((_gridY + gridH + (60 * s)) - oy);
        _origin = new Vector2(ox, oy);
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
            TransparencyFactor = 0.4f,
            BlurFactor = 2f,
        };
        _content.Moved += OnMoved;
        _content.Left += () => { if (_hover != -1) { _hover = -1; UpdateHover(); } };
        _content.Up += OnUp;
        _content.Wheel += delta => ChangePage(delta > 0 ? -1 : 1);
        _content.Typed += OnChar;
        _content.KeyPressed += OnKey;
        _window = _glass.CreateWindow(_content, monitor.Bounds.Left, monitor.Bounds.Top, _w, _h, activatable: true);
        _window.Deactivated += () => _glass.Host.Post(Hide);
    }

    private void LoadApps()
    {
        if (DateTime.UtcNow - _loadedAt < TimeSpan.FromSeconds(90) && _apps.Count > 0)
        {
            return;
        }
        if (Interlocked.Exchange(ref _loading, 1) == 1)
        {
            return;
        }
        Task.Run(() =>
        {
            try
            {
                var apps = AppIndex.Applications();
                _glass.Host.Post(() =>
                {
                    _apps = apps;
                    _loadedAt = DateTime.UtcNow;
                    if (_visible)
                    {
                        ApplyFilter();
                        Redraw();
                    }
                });
            }
            catch (Exception ex)
            {
                _glass.Log.Warn("launcher", $"Could not read the application list: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _loading, 0);
            }
        });
    }

    private void ApplyFilter()
    {
        _filtered = _query.Length == 0
            ? _apps
            : [.. _apps.Select(a => (App: a, Score: SpotlightEngine.Score(_query, a.Name))).Where(x => x.Score > 0).OrderByDescending(x => x.Score).Select(x => x.App)];
        _page = Math.Clamp(_page, 0, PageCount - 1);
    }

    // ---- input -------------------------------------------------------------------------------------------------

    private int CellAt(float x, float y)
    {
        if (x < _gridX || y < _gridY)
        {
            return -1;
        }
        var col = (int)((x - _gridX) / _cellW);
        var row = (int)((y - _gridY) / _cellH);
        if (col >= Columns || row >= _rows)
        {
            return -1;
        }
        var index = (_page * PageSize) + (row * Columns) + col;
        return index < _filtered.Count ? (row * Columns) + col : -1;
    }

    private void OnMoved(float x, float y)
    {
        var cell = CellAt(x, y);
        if (cell != _hover)
        {
            _hover = cell;
            UpdateHover();
        }
    }

    private void UpdateHover()
    {
        if (_content is null)
        {
            return;
        }
        if (_hover < 0)
        {
            _content.SetPills();
            return;
        }
        var col = _hover % Columns;
        var row = _hover / Columns;
        _content.SetPills(new PillSpec(new Vector4(_gridX + (col * _cellW) + (6 * _scale), _gridY + (row * _cellH) + (4 * _scale), _cellW - (12 * _scale), _cellH - (8 * _scale)), 18 * _scale, 1));
    }

    private void OnUp(float x, float y, PointerButton button)
    {
        if (button != PointerButton.Left)
        {
            return;
        }
        var cell = CellAt(x, y);
        if (cell >= 0)
        {
            Launch(_filtered[(_page * PageSize) + cell]);
        }
        else if (!(x >= _searchX && x <= _searchX + _searchW && y >= _searchY && y <= _searchY + _searchH))
        {
            var dotsY = _gridY + (_rows * _cellH);
            if (PageCount > 1 && y >= dotsY && y <= dotsY + (40 * _scale))
            {
                ChangePage(x > _w / 2f ? 1 : -1);
                return;
            }
            Hide();   // a click on the empty glass closes it, like Launchpad
        }
    }

    private void OnChar(char c)
    {
        if (c < 32 || c == 127 || _query.Length >= 40)
        {
            return;
        }
        _query += c;
        _page = 0;
        _hover = -1;
        UpdateHover();
        ApplyFilter();
        Redraw();
    }

    private void OnKey(int vk)
    {
        switch (vk)
        {
            case 0x1B:
                if (_query.Length > 0)
                {
                    _query = string.Empty;
                    ApplyFilter();
                    Redraw();
                }
                else
                {
                    Hide();
                }
                break;
            case 0x08:
                if (_query.Length > 0)
                {
                    _query = _query[..^1];
                    _page = 0;
                    ApplyFilter();
                    Redraw();
                }
                break;
            case 0x0D:
                if (_filtered.Count > 0)
                {
                    Launch(_filtered[0]);
                }
                break;
            case 0x27:
            case 0x22:
                ChangePage(1);
                break;
            case 0x25:
            case 0x21:
                ChangePage(-1);
                break;
        }
    }

    private void ChangePage(int delta)
    {
        var next = Math.Clamp(_page + delta, 0, PageCount - 1);
        if (next != _page)
        {
            _page = next;
            _hover = -1;
            UpdateHover();
            Redraw();
        }
    }

    private void Launch(Candidate app)
    {
        Hide();
        try
        {
            Process.Start(new ProcessStartInfo(app.Target) { UseShellExecute = true })?.Dispose();
            _glass.Log.Info("launcher", "Opened an application from the launcher.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            _glass.Log.Warn("launcher", $"Could not open {app.Name}: {ex.Message}");
        }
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
        var c = _canvas;
        c.Clear();
        float X(float x) => x - _origin.X;
        float Y(float y) => y - _origin.Y;

        // Search field.
        UiShapes.RoundRect(c, X(_searchX), Y(_searchY), _searchW, _searchH, _searchH / 2, dark ? 0xFFFFFFu : 0x000000u, dark ? 0.16f : 0.09f);
        MenuIcons.Magnifier(c, (int)X(_searchX + (12 * s)), (int)Y(_searchY + (9 * s)), s * 0.95f, fg);
        var qpx = (int)Math.Round(15 * s);
        var tx = (int)X(_searchX + (36 * s));
        if (_query.Length == 0)
        {
            var (_, th) = c.Measure("Search", Face, qpx, 400);
            c.DrawText("Search", Face, qpx, 400, tx, (int)Y(_searchY + ((_searchH - th) / 2)), fg, 0.5f);
        }
        else
        {
            var (_, th) = c.Measure(_query, Face, qpx, 400);
            c.DrawText(_query, Face, qpx, 400, tx, (int)Y(_searchY + ((_searchH - th) / 2)), fg);
        }

        // Icons and names for the current page.
        var namePx = (int)Math.Round(12 * s);
        var first = _page * PageSize;
        for (var i = 0; i < PageSize && first + i < _filtered.Count; i++)
        {
            var app = _filtered[first + i];
            var col = i % Columns;
            var row = i / Columns;
            var cx = _gridX + (col * _cellW) + (_cellW / 2);
            var top = _gridY + (row * _cellH) + (_cellH * 0.12f);
            var size = (int)_icon;
            var ix = (int)X(cx - (size / 2f));
            var iy = (int)Y(top);
            var key = app.IconPath ?? app.Target;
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
            var name = Fit(c, app.Name, namePx, _cellW - (10 * s));
            var (nw, _) = c.Measure(name, Face, namePx, 400);
            c.DrawText(name, Face, namePx, 400, (int)X(cx - (nw / 2f)), (int)Y(top + size + (8 * s)), fg, 0.95f);
        }

        // Page dots.
        if (PageCount > 1)
        {
            var dy = Y(_gridY + (_rows * _cellH) + (22 * s));
            var startX = X((_w / 2f) - ((PageCount - 1) * 9 * s));
            for (var p = 0; p < PageCount; p++)
            {
                UiShapes.Circle(c, startX + (p * 18 * s), dy, 3.5f * s, fg, p == _page ? 0.95f : 0.32f);
            }
        }
        if (_filtered.Count == 0 && _apps.Count > 0)
        {
            UiShapes.CenteredText(c, "No applications match", Face, (int)Math.Round(16 * s), 400, X(_w / 2f), Y(_h / 2f), fg, 0.6f);
        }
        _overlay.Set(c.Pixels);
    }

    private static string Fit(TextCanvas c, string text, int px, float maxWidth)
    {
        if (c.Measure(text, Face, px, 400).Width <= maxWidth)
        {
            return text;
        }
        var t = text;
        while (t.Length > 1 && c.Measure(t + "…", Face, px, 400).Width > maxWidth)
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
