namespace DZA.Core.Animation;

public readonly record struct DockTile(double Center, double Size, double Hover);

/// <summary>
/// Dock magnification physics. Each icon's TARGET scale follows a Gaussian bell around the pointer (computed
/// against the un-magnified layout so the effect is stable), and each icon's actual scale chases its target
/// through an under-damped spring, giving the slightly springy, fluid feel of the macOS Dock. The shelf and
/// neighbouring icons re-flow as icons grow, so nothing overlaps and the bar widens smoothly.
/// All values are in pixels; the caller supplies already DPI-scaled sizes.
/// </summary>
public sealed class DockPhysics
{
    private readonly Spring[] _scale;
    private readonly double _baseSize;
    private readonly double _gap;
    private readonly double _padding;
    private readonly double _maxScale;
    private readonly double _sigma;
    private double? _pointerX;

    public DockPhysics(int count, double baseSize, double gap, double padding, double maxScale = 1.75, double sigmaInPitches = 1.35)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        Count = count;
        _baseSize = baseSize;
        _gap = gap;
        _padding = padding;
        _maxScale = Math.Max(1.0, maxScale);
        _sigma = sigmaInPitches * (baseSize + gap);
        _scale = new Spring[count];
        for (var i = 0; i < count; i++)
        {
            _scale[i] = new Spring(1.0);
        }
    }

    public int Count { get; }

    public double Stiffness { get; set; } = 480;
    public double DampingRatio { get; set; } = 0.62;

    /// <summary>Width of the un-magnified dock (used to centre the pointer coordinate system).</summary>
    public double BaseWidth => _padding * 2 + Count * _baseSize + (Count - 1) * _gap;

    /// <summary>Pointer x in the same coordinate space as <see cref="Layout"/>'s centre argument, or null when it left.</summary>
    public void SetPointer(double? x) => _pointerX = x;

    public bool IsAnimating
    {
        get
        {
            for (var i = 0; i < Count; i++)
            {
                if (!_scale[i].IsSettled())
                {
                    return true;
                }
            }
            return false;
        }
    }

    /// <summary>Advances the springs. Returns true while any icon is still moving.</summary>
    public bool Step(double dt, double layoutCenterX)
    {
        var left = layoutCenterX - BaseWidth / 2;
        for (var i = 0; i < Count; i++)
        {
            var baseCenter = left + _padding + i * (_baseSize + _gap) + _baseSize / 2;
            var target = 1.0;
            if (_pointerX is { } px)
            {
                var d = (px - baseCenter) / _sigma;
                target = 1.0 + (_maxScale - 1.0) * Math.Exp(-0.5 * d * d);
            }
            _scale[i].Target = target;
            _scale[i].Step(dt, Stiffness, DampingRatio);
        }
        return IsAnimating;
    }

    public double Scale(int index) => _scale[index].Value;

    /// <summary>Total width of the re-flowed shelf for the current scales.</summary>
    public double CurrentWidth()
    {
        var w = _padding * 2 + (Count - 1) * _gap;
        for (var i = 0; i < Count; i++)
        {
            w += _baseSize * _scale[i].Value;
        }
        return w;
    }

    /// <summary>Re-flowed tile centres and sizes, centred on <paramref name="layoutCenterX"/>.</summary>
    public DockTile[] Layout(double layoutCenterX)
    {
        var tiles = new DockTile[Count];
        var x = layoutCenterX - CurrentWidth() / 2 + _padding;
        for (var i = 0; i < Count; i++)
        {
            var size = _baseSize * _scale[i].Value;
            var hover = Math.Clamp((_scale[i].Value - 1.0) / (_maxScale - 1.0 + 1e-9), 0, 1);
            tiles[i] = new DockTile(x + size / 2, size, hover);
            x += size + _gap;
        }
        return tiles;
    }

    public void Reset()
    {
        _pointerX = null;
        for (var i = 0; i < Count; i++)
        {
            _scale[i] = new Spring(1.0);
        }
    }
}
