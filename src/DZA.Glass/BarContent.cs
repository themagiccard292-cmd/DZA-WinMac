using System.Numerics;
using DZA.Core.Animation;

namespace DZA.Glass;

/// <summary>A clickable region of the bar: <paramref name="Id"/> is chosen by the owner, X and Width are window pixels.</summary>
public sealed record BarHit(int Id, float X, float Width);

/// <summary>
/// The top menu bar: a full-width Liquid Glass strip. Its text and glyphs arrive as an overlay texture rasterised by the
/// owner; this class draws the glass, the hover pill and reports clicks. Only the strip itself takes clicks.
/// </summary>
public sealed class BarContent : IGlassContent
{
    private readonly OverlayTexture _overlay;
    private readonly float _scale;
    private readonly int _width;
    private readonly float _barHeight;
    private BarHit[] _hits = [];
    private Spring _hover = new(0);
    private volatile int _hoverIndex = -1;
    private BarHit? _shown;
    private volatile float _pointerX;
    private volatile float _pointerY;
    private volatile bool _inside;
    private int _pressId = -1;

    public BarContent(OverlayTexture overlay, int width, float barHeight, float scale)
    {
        _overlay = overlay;
        _width = width;
        _barHeight = barHeight;
        _scale = scale;
    }

    /// <summary>An item was clicked: id, left and right edge in window pixels.</summary>
    public event Action<int, float, float>? Clicked;

    /// <summary>The id of the item under the pointer changed (-1 = none).</summary>
    public event Action<int>? HoverIdChanged;

    private int _lastHoverId = -1;

    public OverlayTexture? Overlay => _overlay;

    public void SetHits(IReadOnlyList<BarHit> hits) => _hits = [.. hits];

    public bool HitTest(float x, float y) => y >= 0 && y <= _barHeight;

    private int HitAt(float x, float y)
    {
        if (y < 0 || y > _barHeight)
        {
            return -1;
        }
        var hits = _hits;
        for (var i = 0; i < hits.Length; i++)
        {
            if (x >= hits[i].X && x <= hits[i].X + hits[i].Width)
            {
                return i;
            }
        }
        return -1;
    }

    public void PointerMoved(float x, float y)
    {
        _pointerX = x;
        _pointerY = y;
        _inside = true;
        _hoverIndex = HitAt(x, y);
        ReportHover();
    }

    private void ReportHover()
    {
        var hits = _hits;
        var i = _hoverIndex;
        var id = i >= 0 && i < hits.Length ? hits[i].Id : -1;
        if (id != _lastHoverId)
        {
            _lastHoverId = id;
            HoverIdChanged?.Invoke(id);
        }
    }

    public void PointerLeft()
    {
        _inside = false;
        _hoverIndex = -1;
        ReportHover();
    }

    public void PointerDown(float x, float y, PointerButton button)
    {
        var i = HitAt(x, y);
        _pressId = button == PointerButton.Left && i >= 0 ? _hits[i].Id : -1;
    }

    public void PointerUp(float x, float y, PointerButton button)
    {
        var pressed = _pressId;
        _pressId = -1;
        var i = HitAt(x, y);
        if (button == PointerButton.Left && pressed >= 0 && i >= 0 && _hits[i].Id == pressed)
        {
            Clicked?.Invoke(pressed, _hits[i].X, _hits[i].X + _hits[i].Width);
        }
    }

    public bool Update(double dtSeconds, double timeSeconds, ref GlassConstants constants)
    {
        _ = timeSeconds;
        ref var c = ref constants;
        var hits = _hits;
        var index = _hoverIndex;
        if (index >= 0 && index < hits.Length)
        {
            _shown = hits[index];
            _hover.Target = 1;
        }
        else
        {
            _hover.Target = 0;
        }
        _hover.Step(dtSeconds, 520, 1.0);

        var s = _scale;
        // The panel extends above and beyond the window so only the bottom edge has a rim; the shadow falls onto the desktop.
        c.Panel = new Vector4(-12, -40 * s, _width + 24, 40 * s + _barHeight);
        c.CornerRadius = 0;
        c.Bezel = 9 * s;
        c.Dispersion = 0.05f;
        c.ShadowSize = 7 * s;
        c.Cursor = new Vector2(_pointerX, _pointerY);
        c.CursorInfluence = _inside ? 0.6f : 0f;
        c.DpiScale = s;
        c.TileCount = 0;
        c.OverlayRect = new Vector4(0, 0, _overlay.Width, _overlay.Height);
        if (_shown is { } hit)
        {
            c.Highlights[0] = new Vector4(hit.X, 3 * s, hit.Width, _barHeight - 6 * s);
            c.HighlightStyle[0] = new Vector4(6 * s, (float)Math.Clamp(_hover.Value, 0, 1), 0, 0);
        }
        return !_hover.IsSettled() || _inside;
    }
}
