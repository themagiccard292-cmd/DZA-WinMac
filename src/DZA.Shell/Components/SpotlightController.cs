using System.Collections.Concurrent;
using System.Diagnostics;
using DZA.Core.Logging;
using DZA.Core.Search;
using DZA.Glass;
using DZA.Platform.Win32.Rendering;
using DZA.Platform.Win32.Shell;

namespace DZA.Shell.Components;

/// <summary>
/// Spotlight: Ctrl+Alt+Space (or the menu bar's magnifier) opens a glass search field. It finds installed applications, running
/// applications and recent files, evaluates arithmetic, and can search the web in your default browser (only when you pick that row).
/// Typing, selection, Enter and Esc work like macOS. Nothing is indexed to disk and no query leaves the PC unless you choose the web row.
/// </summary>
public sealed class SpotlightController : IDisposable
{
    private const string Face = "Segoe UI";

    private readonly IGlassHost _glass;
    private readonly ConcurrentDictionary<string, byte[]?> _iconCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _recent = [];
    private readonly System.Threading.Timer _blink;
    private OverlayTexture? _overlay;
    private IconAtlas? _atlas;
    private SpotlightContent? _content;
    private GlassWindow? _window;
    private TextCanvas? _canvas;
    private IReadOnlyList<Candidate> _index = [];
    private DateTime _indexedAt = DateTime.MinValue;
    private int _indexing;
    private string _query = string.Empty;
    private IReadOnlyList<SearchResult> _results = [];
    private int _selected;
    private bool _caret = true;
    private float _scale = 1;
    private int _winW, _winH;
    private bool _visible;

    public SpotlightController(IGlassHost glass)
    {
        _glass = glass;
        _glass.Destroying += Teardown;
        _blink = new System.Threading.Timer(_ => _glass.Host.Post(BlinkTick), null, Timeout.Infinite, Timeout.Infinite);
    }

    public bool IsVisible => _visible;
    public string Query => _query;
    public IReadOnlyList<SearchResult> Results => _results;
    public int IndexedCount => _index.Count;

    /// <summary>Test hook (smoke test): types text as if the user had.</summary>
    public void TypeForTesting(string text)
    {
        foreach (var ch in text)
        {
            OnChar(ch);
        }
    }

    public bool WindowVisible => _window?.IsVisible ?? false;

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
        RefreshIndex();
        _query = string.Empty;
        _selected = 0;
        UpdateResults();
        _visible = true;
        var x = monitor.Bounds.Left + ((monitor.Bounds.Width - _winW) / 2);
        var y = monitor.Bounds.Top + (int)(monitor.Bounds.Height * 0.14) - (int)(SpotlightContent.TopMarginDp * _scale);
        _window!.Dark = _glass.IsDark;
        _window.SetBounds(_window.CurrentOptionsWithPosition(x, y));
        _window.Show();
        _window.Activate();
        _blink.Change(530, 530);
        Redraw();
    }

    public void Hide()
    {
        if (!_visible)
        {
            return;
        }
        _visible = false;
        _blink.Change(Timeout.Infinite, Timeout.Infinite);
        _window?.Hide();
    }

    private void EnsureWindow(DZA.Platform.Win32.Display.MonitorDescriptor monitor)
    {
        if (_window is not null)
        {
            return;
        }
        _scale = (float)monitor.Scale;
        _winW = (int)Math.Round((SpotlightContent.PanelWidthDp + 80) * _scale);
        _winH = (int)Math.Round((SpotlightContent.TopMarginDp + SpotlightContent.PanelHeight(SpotlightContent.MaxRows, 1) / 1 + 60) * _scale);
        _overlay = new OverlayTexture(_glass.Device!, _winW, _winH);
        _atlas = new IconAtlas(_glass.Device!);
        _canvas = new TextCanvas(_winW, _winH);
        _content = new SpotlightContent(_overlay, _atlas, _winW, _scale);
        _content.Typed += OnChar;
        _content.KeyPressed += OnKey;
        _content.RowClicked += row => { _selected = row; Execute(); };
        _content.RowHovered += row => { _selected = row; Redraw(); };
        _window = _glass.CreateWindow(_content, monitor.Bounds.Left, monitor.Bounds.Top, _winW, _winH, activatable: true);
        _window.Deactivated += () => _glass.Host.Post(Hide);
    }

    private void RefreshIndex()
    {
        if (DateTime.UtcNow - _indexedAt < TimeSpan.FromSeconds(90) && _index.Count > 0)
        {
            return;
        }
        if (Interlocked.Exchange(ref _indexing, 1) == 1)
        {
            return;
        }
        Task.Run(() =>
        {
            try
            {
                var built = AppIndex.Build();
                _glass.Host.Post(() =>
                {
                    _index = built;
                    _indexedAt = DateTime.UtcNow;
                    if (_visible)
                    {
                        UpdateResults();
                        Redraw();
                    }
                });
            }
            catch (Exception ex)
            {
                _glass.Log.Warn("spotlight", $"Could not read the application list: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _indexing, 0);
            }
        });
    }

    // ---- input -----------------------------------------------------------------------------------------------------

    private void OnChar(char c)
    {
        if (c < 32 || c == 127 || _query.Length >= 80)
        {
            return;
        }
        _query += c;
        _selected = 0;
        UpdateResults();
        Redraw();
    }

    private void OnKey(int vk)
    {
        switch (vk)
        {
            case 0x1B:   // Esc
                Hide();
                break;
            case 0x08:   // Backspace
                if (_query.Length > 0)
                {
                    _query = _query[..^1];
                    _selected = 0;
                    UpdateResults();
                    Redraw();
                }
                break;
            case 0x0D:   // Enter
                Execute();
                break;
            case 0x28:   // Down
            case 0x09:   // Tab
                if (_results.Count > 0)
                {
                    _selected = (_selected + 1) % _results.Count;
                    Redraw();
                }
                break;
            case 0x26:   // Up
                if (_results.Count > 0)
                {
                    _selected = (_selected - 1 + _results.Count) % _results.Count;
                    Redraw();
                }
                break;
        }
    }

    private void UpdateResults()
    {
        _results = SpotlightEngine.Search(_query, _index, _recent);
        _selected = Math.Clamp(_selected, 0, Math.Max(0, _results.Count - 1));
        var slots = new int[_results.Count];
        for (var i = 0; i < _results.Count; i++)
        {
            slots[i] = AssignIcon(i, _results[i]);
        }
        if (_content is not null)
        {
            _content.Layout = new SpotlightLayout(_results.Count, _selected, slots);
        }
    }

    /// <summary>Icon for a row goes into atlas slot = row index. Returns that slot, or -1 for rows drawn with a glyph.</summary>
    private int AssignIcon(int row, SearchResult result)
    {
        if (result.Kind is ResultKind.Calculation or ResultKind.Web || result.IconPath is null)
        {
            _atlas?.Set(row, null);
            return -1;
        }
        var path = result.IconPath;
        if (_iconCache.TryGetValue(path, out var cached))
        {
            _atlas?.Set(row, cached);
            return cached is null ? -1 : row;
        }
        _atlas?.Set(row, null);
        Task.Run(() =>
        {
            var pixels = IconExtractor.Extract(path, IconAtlas.SlotSize);
            _iconCache[path] = pixels;
            _glass.Host.Post(() =>
            {
                if (_visible)
                {
                    UpdateResults();
                    Redraw();
                }
            });
        });
        return -1;
    }

    private void Execute()
    {
        if (_selected < 0 || _selected >= _results.Count)
        {
            return;
        }
        var r = _results[_selected];
        Hide();
        try
        {
            switch (r.Kind)
            {
                case ResultKind.Calculation:
                    CopyToClipboard(r.Target);
                    break;
                default:
                    Process.Start(new ProcessStartInfo(r.Target) { UseShellExecute = true })?.Dispose();
                    _recent.Remove(r.Target);
                    _recent.Insert(0, r.Target);
                    if (_recent.Count > 30)
                    {
                        _recent.RemoveAt(30);
                    }
                    break;
            }
            _glass.Log.Info("spotlight", $"Opened a {r.Kind} result.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            _glass.Log.Warn("spotlight", $"Could not open the result: {ex.Message}");
        }
    }

    private static void CopyToClipboard(string text)
    {
        using var p = Process.Start(new ProcessStartInfo("clip.exe") { RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true });
        p?.StandardInput.Write(text);
        p?.StandardInput.Close();
    }

    private void BlinkTick()
    {
        if (!_visible)
        {
            return;
        }
        _caret = !_caret;
        Redraw();
    }

    // ---- drawing ---------------------------------------------------------------------------------------------------

    private void Redraw()
    {
        if (_canvas is null || _overlay is null || _content is null)
        {
            return;
        }
        var s = _scale;
        var dark = _glass.IsDark;
        var fg = dark ? 0xFFFFFFu : 0x16161Au;
        var c = _canvas;
        c.Clear();
        var px = SpotlightContent.PanelX(_winW, s);
        var top = SpotlightContent.PanelTop(s);
        var pw = SpotlightContent.PanelWidthDp * s;

        // Search row.
        MenuIcons.Magnifier(c, (int)(px + (22 * s)), (int)(top + (23 * s)), s * 1.15f, fg);
        var qSize = (int)Math.Round(24 * s);
        var textX = (int)(px + (58 * s));
        var textY = (int)(top + ((SpotlightContent.SearchHeightDp * s) - qSize * 1.35f) / 2);
        if (_query.Length == 0)
        {
            c.DrawText("Spotlight Search", Face, qSize, 300, textX, textY, fg, 0.45f);
        }
        else
        {
            c.DrawText(_query, Face, qSize, 300, textX, textY, fg);
        }
        if (_caret)
        {
            var (qw, _) = _query.Length == 0 ? (0, 0) : c.Measure(_query, Face, qSize, 300);
            var cx = textX + qw + (int)(1 * s);
            c.Fill(cx, (int)(top + (18 * s)), (int)Math.Ceiling(2 * s), (int)(28 * s), (x, y) => Math.Max(Math.Abs(x - (1 * s)) - (1 * s), Math.Abs(y - (14 * s)) - (14 * s)), 0x2F7BFF);
        }

        if (_results.Count > 0)
        {
            var dividerY = (int)(top + (SpotlightContent.SearchHeightDp * s));
            c.Fill((int)(px + (16 * s)), dividerY, (int)(pw - (32 * s)), 2, (x, y) => Math.Abs(y - 1) - 0.5f, fg, 0.14f);
        }

        var titleSize = (int)Math.Round(15 * s);
        var subSize = (int)Math.Round(12 * s);
        for (var i = 0; i < _results.Count && i < SpotlightContent.MaxRows; i++)
        {
            var r = _results[i];
            var cy = SpotlightContent.RowCenterY(i, s);
            var iconLeft = (int)(px + (18 * s));
            var iconTop = (int)(cy - (17 * s));
            if (r.Kind == ResultKind.Calculation)
            {
                DrawBadge(c, iconLeft, iconTop, (int)(34 * s), 0x2F7BFF, s, "=");
            }
            else if (r.Kind == ResultKind.Web)
            {
                DrawBadge(c, iconLeft, iconTop, (int)(34 * s), 0x6E7480, s, null);
                MenuIcons.Magnifier(c, iconLeft + (int)(8 * s), iconTop + (int)(8 * s), s, 0xFFFFFF);
            }

            var hasSubtitle = r.Subtitle.Length > 0;
            var title = Trim(r.Title, 52);
            var (_, th) = c.Measure(title, Face, titleSize, 400);
            var ty = hasSubtitle ? (int)(cy - th + (2 * s)) : (int)(cy - (th / 2f));
            c.DrawText(title, Face, titleSize, i == _selected ? 600 : 400, (int)(px + (66 * s)), ty, fg);
            if (hasSubtitle)
            {
                c.DrawText(Trim(r.Subtitle, 64), Face, subSize, 400, (int)(px + (66 * s)), (int)(cy + (1 * s)), fg, 0.55f);
            }
            if (i == _selected)
            {
                var hint = r.Kind switch { ResultKind.Calculation => "Copy", ResultKind.Web => "Search", _ => "Open" };
                var (hw, hh) = c.Measure(hint, Face, subSize, 400);
                c.DrawText(hint, Face, subSize, 400, (int)(px + pw - (22 * s) - hw), (int)(cy - (hh / 2f)), fg, 0.55f);
            }
        }
        _overlay.Set(c.Pixels);
    }

    private static void DrawBadge(TextCanvas c, int x, int y, int size, uint rgb, float s, string? glyph)
    {
        c.Fill(x, y, size, size, (px, py) =>
        {
            var qx = Math.Abs(px - (size / 2f)) - (size / 2f) + (8 * s);
            var qy = Math.Abs(py - (size / 2f)) - (size / 2f) + (8 * s);
            return (MathF.Sqrt((Math.Max(qx, 0) * Math.Max(qx, 0)) + (Math.Max(qy, 0) * Math.Max(qy, 0))) + Math.Min(Math.Max(qx, qy), 0)) - (8 * s);
        }, rgb);
        if (glyph is not null)
        {
            var fs = (int)(22 * s);
            var (gw, gh) = c.Measure(glyph, "Segoe UI", fs, 600);
            c.DrawText(glyph, "Segoe UI", fs, 600, x + ((size - gw) / 2), y + ((size - gh) / 2), 0xFFFFFF);
        }
    }

    private static string Trim(string text, int max) => text.Length <= max ? text : text[..(max - 1)] + "…";

    private void Teardown()
    {
        Hide();
        _blink.Change(Timeout.Infinite, Timeout.Infinite);
        // The window itself is destroyed by the host; release what we own on the GPU while the device still exists.
        _window = null;
        _content = null;
        _overlay?.Dispose();
        _overlay = null;
        _atlas?.Dispose();
        _atlas = null;
        _canvas?.Dispose();
        _canvas = null;
    }

    public void Dispose()
    {
        _glass.Destroying -= Teardown;
        _blink.Dispose();
        Teardown();
    }
}
