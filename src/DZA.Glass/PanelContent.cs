using System.Numerics;
using DZA.Core.Animation;

namespace DZA.Glass;

/// <summary>A hover / selection / pressed pill: rectangle in window pixels, corner radius and opacity.</summary>
public readonly record struct PillSpec(Vector4 Rect, float Radius, float Opacity);

/// <summary>
/// A general glass panel for self-contained surfaces (Control Center, widgets, settings, ...). The owner draws all text and
/// controls into the overlay and handles pointer / keyboard events; this class draws the glass, the open animation, optional
/// highlight pills and icon tiles, and routes input. Only the panel area takes clicks.
/// </summary>
public sealed class PanelContent : IGlassContent
{
    private readonly OverlayTexture _overlay;
    private readonly int _width;
    private readonly int _height;
    private readonly float _scale;
    private Spring _appear = new(0);
    private volatile bool _open = true;
    private volatile float _pointerX;
    private volatile float _pointerY;
    private volatile bool _inside;
    private volatile PillSpec[] _pills = [];
    private volatile (Vector4 Geometry, Vector4 State)[] _tiles = [];

    public PanelContent(OverlayTexture overlay, int width, int height, float scale, IconAtlas? atlas = null)
    {
        _overlay = overlay;
        _width = width;
        _height = height;
        _scale = scale;
        Atlas = atlas;
    }

    /// <summary>Panel rectangle in window pixels.</summary>
    public Vector4 PanelRect { get; set; }
    public float CornerRadius { get; set; } = 24;
    public float Bezel { get; set; } = 18;
    public float Dispersion { get; set; } = 0.12f;
    public float ShadowSize { get; set; } = 26;

    /// <summary>Where the overlay texture is placed in the window (pixels). Lets a small overlay cover only the part of a big window that has UI.</summary>
    public Vector2 OverlayOrigin { get; set; }

    /// <summary>Scales the "open" slide-up distance; 0 = none (full-screen surfaces).</summary>
    public float RiseScale { get; set; } = 1;

    /// <summary>Multiplies the window's see-through setting (below 1 = more frosted).</summary>
    public float TransparencyFactor { get; set; } = 1;

    /// <summary>Multiplies the window's blur strength.</summary>
    public float BlurFactor { get; set; } = 1;

    /// <summary>When true the window never takes the pointer (used for tooltips).</summary>
    public bool ClickThrough { get; set; }

    public OverlayTexture? Overlay => _overlay;
    public IconAtlas? Atlas { get; }

    public event Action<float, float>? Moved;
    public event Action<float, float, PointerButton>? Down;
    public event Action<float, float, PointerButton>? Up;
    public event Action? Left;
    public event Action<int>? Wheel;
    public event Action<char>? Typed;
    public event Action<int>? KeyPressed;

    public void SetPills(params PillSpec[] pills) => _pills = pills;

    /// <summary>Icon tiles: geometry = (centre x, centre y, half size, hover), state = (hasIcon, running, active, atlas slot). Window pixels.</summary>
    public void SetTiles(IReadOnlyList<(Vector4 Geometry, Vector4 State)> tiles) => _tiles = [.. tiles.Take(GlassConstants.MaxTiles)];

    /// <summary>Plays the open (true) or close (false) animation.</summary>
    public void SetOpen(bool open)
    {
        _open = open;
        if (open)
        {
            _appear = new Spring(0);
        }
    }

    public bool HitTest(float x, float y)
    {
        if (ClickThrough)
        {
            return false;
        }
        var p = PanelRect;
        return x >= p.X && x <= p.X + p.Z && y >= p.Y && y <= p.Y + p.W;
    }

    public void PointerMoved(float x, float y)
    {
        _pointerX = x;
        _pointerY = y;
        _inside = true;
        Moved?.Invoke(x, y);
    }

    public void PointerLeft()
    {
        _inside = false;
        Left?.Invoke();
    }

    public void PointerDown(float x, float y, PointerButton button) => Down?.Invoke(x, y, button);
    public void PointerUp(float x, float y, PointerButton button) => Up?.Invoke(x, y, button);
    public void PointerWheel(int delta) => Wheel?.Invoke(delta);
    public void KeyChar(char c) => Typed?.Invoke(c);
    public void KeyDown(int virtualKey) => KeyPressed?.Invoke(virtualKey);

    public bool Update(double dtSeconds, double timeSeconds, ref GlassConstants constants)
    {
        _ = timeSeconds;
        ref var c = ref constants;
        _appear.Target = _open ? 1 : 0;
        _appear.Step(dtSeconds, 700, 0.9);
        var s = _scale;
        var rise = (float)(1 - Math.Clamp(_appear.Value, 0, 1)) * 14 * s * RiseScale;

        var p = PanelRect;
        c.Panel = new Vector4(p.X, p.Y + rise, p.Z, p.W);
        c.CornerRadius = CornerRadius;
        c.Bezel = Bezel;
        c.Dispersion = Dispersion;
        c.ShadowSize = ShadowSize;
        c.Cursor = new Vector2(_pointerX, _pointerY);
        c.CursorInfluence = _inside ? 0.8f : 0.15f;
        c.DpiScale = s;
        c.OverlayRect = new Vector4(OverlayOrigin.X, OverlayOrigin.Y + rise, _overlay.Width, _overlay.Height);
        c.Transparency = TransparencyFactor;
        c.BlurLod = BlurFactor;

        var tiles = _tiles;
        for (var i = 0; i < tiles.Length; i++)
        {
            var g = tiles[i].Geometry;
            c.Tiles[i] = new Vector4(g.X, g.Y + rise, g.Z, g.W);
            c.TileState[i] = tiles[i].State;
        }
        c.TileCount = tiles.Length;

        var pills = _pills;
        for (var i = 0; i < pills.Length && i < 4; i++)
        {
            var r = pills[i].Rect;
            c.Highlights[i] = new Vector4(r.X, r.Y + rise, r.Z, r.W);
            c.HighlightStyle[i] = new Vector4(pills[i].Radius, pills[i].Opacity, 0, 0);
        }
        return !_appear.IsSettled(0.002, 0.02);
    }
}
