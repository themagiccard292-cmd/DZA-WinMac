using System.Numerics;
using DZA.Core.Animation;

namespace DZA.Glass;

/// <summary>
/// Dock-shaped glass content used by the Phase 0 spike: a rounded glass shelf with nested glass tiles whose
/// size follows <see cref="DockPhysics"/>. Proves refraction, rim lighting, cursor response and the spring
/// physics. Tiles are flat colours, not real application icons yet (labelled as such in docs/PROGRESS.md).
/// </summary>
public sealed class DockDemoContent : IGlassContent
{
    private const int TileCount = 6;
    private readonly DockPhysics _physics;
    private readonly float _scale;
    private readonly int _windowWidth;
    private readonly int _windowHeight;
    private Spring _appear = new(0);
    private Spring _influence = new(0);
    private volatile float _pointerX;
    private volatile float _pointerY;
    private volatile bool _inside;
    private bool _firstFrame = true;

    public DockDemoContent(int windowWidth, int windowHeight, float dpiScale)
    {
        _scale = dpiScale;
        _windowWidth = windowWidth;
        _windowHeight = windowHeight;
        _physics = new DockPhysics(TileCount, baseSize: 52 * dpiScale, gap: 11 * dpiScale, padding: 15 * dpiScale);
    }

    public static (int Width, int Height) RecommendedWindowSize(float dpiScale)
    {
        var physics = new DockPhysics(TileCount, 52 * dpiScale, 11 * dpiScale, 15 * dpiScale);
        var width = (int)(physics.BaseWidth * 1.55 + 120 * dpiScale);
        var height = (int)(210 * dpiScale);
        return (width, height);
    }

    public void PointerMoved(float x, float y)
    {
        _pointerX = x;
        _pointerY = y;
        _inside = true;
    }

    public void PointerLeft() => _inside = false;

    public bool Update(double dtSeconds, double timeSeconds, ref GlassConstants constants)
    {
        var dt = dtSeconds;
        ref var c = ref constants;
        _ = timeSeconds;
        return UpdateCore(dt, ref c);
    }

    private bool UpdateCore(double dt, ref GlassConstants c)
    {
        if (_firstFrame)
        {
            _firstFrame = false;
            _appear.Target = 1;
        }

        var centerX = _windowWidth / 2.0;
        var px = _inside ? (double?)_pointerX : null;
        _physics.SetPointer(px);
        var physicsMoving = _physics.Step(dt, centerX);

        _appear.Target = 1;
        _appear.Step(dt, 260, 0.8);
        _influence.Target = _inside ? 1 : 0;
        _influence.Step(dt, 180, 1.0);

        var baseSize = 52 * _scale;
        var panelHeight = baseSize * 1.34;
        var shelfWidth = _physics.CurrentWidth();
        var appear = Math.Clamp(_appear.Value, 0, 1.2);
        var margin = 26 * _scale;
        var rise = (1 - appear) * 22 * _scale;                 // slides up into place
        var squash = 0.90 + 0.10 * appear;                      // and widens slightly as it settles
        var panelWidth = shelfWidth * squash;
        var panelX = centerX - panelWidth / 2;
        var panelY = _windowHeight - margin - panelHeight + rise;

        c.Panel = new Vector4((float)panelX, (float)panelY, (float)panelWidth, (float)panelHeight);
        c.CornerRadius = (float)(panelHeight * 0.42);
        c.Dispersion = 0.14f;
        c.Bezel = (float)(panelHeight * 0.34);
        c.ShadowSize = 24 * _scale;
        c.Cursor = new Vector2(_pointerX, _pointerY);
        c.CursorInfluence = (float)Math.Clamp(_influence.Value, 0, 1);
        c.TileCount = TileCount;

        var tiles = _physics.Layout(centerX);
        var tileBottom = panelY + panelHeight - (panelHeight - baseSize) / 2;
        for (var i = 0; i < TileCount; i++)
        {
            var t = tiles[i];
            var cx = centerX + (t.Center - centerX) * squash;
            var size = t.Size * squash;
            c.Tiles[i] = new Vector4((float)cx, (float)(tileBottom - size / 2), (float)(size / 2), (float)t.Hover);
        }

        return physicsMoving || !_appear.IsSettled() || !_influence.IsSettled() || _inside;
    }
}
