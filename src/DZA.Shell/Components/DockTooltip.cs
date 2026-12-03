using System.Numerics;
using DZA.Glass;
using DZA.Platform.Win32.Rendering;

namespace DZA.Shell.Components;

/// <summary>The small name label that floats above the hovered Dock icon (a click-through glass window).</summary>
public sealed class DockTooltip : IDisposable
{
    private const string Face = "Segoe UI";
    private const float MarginDp = 22, MaxLabelDp = 260, HeightDp = 30, GapDp = 12;

    private readonly IGlassHost _glass;
    private readonly Func<(int X, int Y)?> _dockOrigin;
    private OverlayTexture? _overlay;
    private PanelContent? _content;
    private GlassWindow? _window;
    private TextCanvas? _canvas;
    private int _winW, _winH;
    private float _scale = 1;
    private string? _shown;
    private bool _disposed;

    public DockTooltip(IGlassHost glass, Func<(int X, int Y)?> dockOrigin)
    {
        _glass = glass;
        _dockOrigin = dockOrigin;
        _glass.Destroying += Teardown;
    }

    public bool Visible => _window?.IsVisible ?? false;

    /// <summary>Shows (or moves) the label centred on <paramref name="cx"/>, just above <paramref name="top"/> (dock-window pixels). UI thread.</summary>
    public void Show(string label, float cx, float top)
    {
        if (_disposed || string.IsNullOrWhiteSpace(label) || !_glass.IsActive || _glass.Device is null || _glass.Monitor is not { } monitor || _dockOrigin() is not { } origin)
        {
            Hide();
            return;
        }
        if (_window is null)
        {
            _scale = (float)monitor.Scale;
            _winW = (int)Math.Round((MaxLabelDp + (2 * MarginDp)) * _scale);
            _winH = (int)Math.Round((HeightDp + (2 * MarginDp)) * _scale);
            _overlay = new OverlayTexture(_glass.Device, _winW, _winH);
            _canvas = new TextCanvas(_winW, _winH);
            _content = new PanelContent(_overlay, _winW, _winH, _scale) { ClickThrough = true, RiseScale = 0.3f, BlurFactor = 0.8f, ShadowSize = 14 * _scale };
            _window = _glass.CreateWindow(_content, monitor.Bounds.Left, monitor.Bounds.Top, _winW, _winH, activatable: false);
        }
        var s = _scale;
        var dark = _glass.IsDark;
        var px = (int)Math.Round(13 * s);
        var (tw, th) = _canvas!.Measure(label, Face, px, 500);
        var labelW = Math.Min(tw + (22 * s), MaxLabelDp * s);
        var labelH = HeightDp * s;
        var panelX = (_winW - labelW) / 2f;
        var panelY = MarginDp * s;
        _content!.PanelRect = new Vector4(panelX, panelY, labelW, labelH);
        _content.CornerRadius = 9 * s;
        _content.Bezel = 7 * s;

        if (_shown != label)
        {
            _canvas.Clear();
            var text = label;
            UiShapes.CenteredText(_canvas, text, Face, px, 500, _winW / 2f, panelY + (labelH / 2f) - (1 * s), dark ? 0xFFFFFFu : 0x1A1A1Eu, 0.95f);
            _overlay!.Set(_canvas.Pixels);
            _content.SetOpen(true);
            _shown = label;
        }
        _ = th;
        _window!.Dark = dark;
        var x = origin.X + (int)Math.Round(cx - (_winW / 2f));
        var y = origin.Y + (int)Math.Round(top - (GapDp * s) - panelY - labelH);
        _window.SetBounds(_window.CurrentOptionsWithPosition(x, y));
        if (!_window.IsVisible)
        {
            _window.Show();
        }
    }

    public void Hide()
    {
        _shown = null;
        if (_window?.IsVisible == true)
        {
            _window.Hide();
        }
    }

    private void Teardown()
    {
        _window = null;
        _content = null;
        _overlay?.Dispose();
        _overlay = null;
        _canvas?.Dispose();
        _canvas = null;
        _shown = null;
    }

    public void Dispose()
    {
        _disposed = true;
        _glass.Destroying -= Teardown;
        Teardown();
    }
}
