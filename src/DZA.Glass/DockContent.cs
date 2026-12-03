using System.Numerics;
using DZA.Core.Animation;

namespace DZA.Glass;

/// <summary>What the Dock draws for one tile. <see cref="Slot"/> is the icon atlas slot, or -1 while the icon is still loading.</summary>
public sealed record DockTileView(string Id, bool Pinned, bool Running, bool Active, int Slot, string Label = "");

/// <summary>
/// The Dock: a Liquid Glass shelf with real application icons, magnification (spring physics), running indicators,
/// click-to-activate, right-click menu and drag-to-reorder. Rendering happens on the render thread; pointer input and
/// the events below arrive on the UI thread.
/// </summary>
public sealed class DockContent : IGlassContent
{
    private const double DragThreshold = 6;

    // Proportions follow the macOS Tahoe Dock: icon, spacing between icons and the shelf padding (in dp).
    private const double BaseIcon = 52, IconGap = 14, ShelfPad = 18, ShelfHeightFactor = 1.40, CornerFactor = 0.40;

    private readonly IconAtlas _atlas;
    private readonly float _scale;
    private readonly Lock _gate = new();
    private DockTileView[] _items = [];
    private DockPhysics? _physics;
    private int _physicsCount = -1;
    private int _windowWidth;
    private int _windowHeight;
    private Spring _appear = new(0);
    private Spring _influence = new(0);
    private volatile float _pointerX;
    private volatile float _pointerY;
    private volatile bool _inside;
    private bool _firstFrame = true;

    // Hit-testing snapshot of the last drawn frame: item index, centre x, half size.
    private (int Item, double Cx, double Half)[] _hit = [];
    private int _hoverItem = -1;
    private float _hoverX;
    private long _hoverTick;
    private double _hitTop;
    private double _hitBottom;

    // Pointer interaction state (UI thread).
    private int _pressItem = -1;
    private double _pressX;
    private bool _dragging;
    private volatile int _dragItem = -1;
    private double _dragX;
    private int _dragTarget;

    public DockContent(IconAtlas atlas, int windowWidth, int windowHeight, float dpiScale)
    {
        _atlas = atlas;
        _windowWidth = windowWidth;
        _windowHeight = windowHeight;
        _scale = dpiScale;
    }

    /// <summary>The user clicked an item (index in the current item list).</summary>
    public event Action<int>? Activated;

    /// <summary>The user right-clicked an item.</summary>
    public event Action<int>? ContextMenuRequested;

    /// <summary>The hovered icon changed or moved: its name (null = none), centre x and top y in window pixels. Raised on the render thread.</summary>
    public event Action<string?, float, float>? HoverChanged;

    /// <summary>The user dropped an item at a new position: (item id, new index in the list).</summary>
    public event Action<string, int>? Reordered;

    public IconAtlas? Atlas => _atlas;

    public float DpiScale => _scale;

    public static (int Width, int Height) RecommendedWindowSize(int itemCount, float dpiScale)
    {
        var physics = new DockPhysics(Math.Max(1, itemCount), BaseIcon * dpiScale, IconGap * dpiScale, ShelfPad * dpiScale);
        var width = (int)(physics.BaseWidth * 1.55 + 120 * dpiScale);
        var height = (int)(210 * dpiScale);
        return (width, height);
    }

    public void SetWindowSize(int width, int height)
    {
        _windowWidth = width;
        _windowHeight = height;
    }

    /// <summary>Replaces the tiles (any thread). Dragging is cancelled if the list changes under it.</summary>
    public void SetItems(IReadOnlyList<DockTileView> items)
    {
        lock (_gate)
        {
            _items = [.. items.Take(GlassConstants.MaxTiles)];
        }
    }

    public int ItemCount
    {
        get
        {
            lock (_gate)
            {
                return _items.Length;
            }
        }
    }

    public void PointerMoved(float x, float y)
    {
        _pointerX = x;
        _pointerY = y;
        _inside = true;
        if (_pressItem >= 0)
        {
            if (!_dragging && Math.Abs(x - _pressX) > DragThreshold * _scale)
            {
                _dragging = true;
                _dragItem = _pressItem;
            }
            if (_dragging)
            {
                _dragX = x;
                _dragTarget = TargetIndex(x);
            }
        }
    }

    public void PointerLeft()
    {
        if (!_dragging)
        {
            _inside = false;
        }
    }

    public void PointerDown(float x, float y, PointerButton button)
    {
        if (button != PointerButton.Left)
        {
            return;
        }
        _pressItem = HitItem(x, y);
        _pressX = x;
        _dragging = false;
        _dragX = x;
    }

    public void PointerUp(float x, float y, PointerButton button)
    {
        if (button == PointerButton.Right)
        {
            var item = HitItem(x, y);
            if (item >= 0)
            {
                ContextMenuRequested?.Invoke(item);
            }
            return;
        }

        var pressed = _pressItem;
        var wasDragging = _dragging;
        _pressItem = -1;
        _dragging = false;
        _dragItem = -1;
        if (pressed < 0)
        {
            return;
        }
        if (wasDragging)
        {
            string? id;
            lock (_gate)
            {
                id = pressed < _items.Length ? _items[pressed].Id : null;
            }
            if (id is not null && _dragTarget != pressed)
            {
                Reordered?.Invoke(id, _dragTarget);
            }
        }
        else if (HitItem(x, y) == pressed)
        {
            Activated?.Invoke(pressed);
        }
    }

    public bool HitTest(float x, float y)
    {
        if (_dragging || _pressItem >= 0)
        {
            return true;
        }
        if (y < _hitTop || y > _hitBottom)
        {
            return false;
        }
        var hit = _hit;
        if (hit.Length == 0)
        {
            return false;
        }
        var margin = 20 * _scale;
        return x >= hit[0].Cx - hit[0].Half - margin && x <= hit[^1].Cx + hit[^1].Half + margin;
    }

    private int HitItem(float x, float y)
    {
        var hit = _hit;
        if (y < _hitTop || y > _hitBottom)
        {
            return -1;
        }
        foreach (var h in hit)
        {
            if (Math.Abs(x - h.Cx) <= h.Half + 5 * _scale)
            {
                return h.Item;
            }
        }
        return -1;
    }

    private int TargetIndex(double x)
    {
        var count = ItemCount;
        if (count <= 1 || _physics is null)
        {
            return 0;
        }
        var pitch = (BaseIcon + IconGap) * _scale;
        var left = _windowWidth / 2.0 - _physics.BaseWidth / 2 + ShelfPad * _scale;
        return Math.Clamp((int)Math.Floor((x - left) / pitch), 0, count - 1);
    }

    public bool Update(double dtSeconds, double timeSeconds, ref GlassConstants constants)
    {
        _ = timeSeconds;
        ref var c = ref constants;
        DockTileView[] items;
        lock (_gate)
        {
            items = _items;
        }
        var n = items.Length;
        if (_physics is null || _physicsCount != n)
        {
            _physics = new DockPhysics(Math.Max(1, n), BaseIcon * _scale, IconGap * _scale, ShelfPad * _scale);
            _physicsCount = n;
        }
        var physics = _physics;

        if (_firstFrame)
        {
            _firstFrame = false;
            _appear.Target = 1;
        }

        var centerX = _windowWidth / 2.0;
        physics.SetPointer(_inside ? (double?)_pointerX : null);
        var moving = physics.Step(dtSeconds, centerX);

        _appear.Target = 1;
        _appear.Step(dtSeconds, 260, 0.8);
        _influence.Target = _inside ? 1 : 0;
        _influence.Step(dtSeconds, 180, 1.0);

        var baseSize = BaseIcon * _scale;
        var panelHeight = baseSize * ShelfHeightFactor;
        var appear = Math.Clamp(_appear.Value, 0, 1.2);
        var margin = 26 * _scale;
        var rise = (1 - appear) * 22 * _scale;
        var squash = 0.90 + 0.10 * appear;
        var panelWidth = physics.CurrentWidth() * squash;
        var panelX = centerX - panelWidth / 2;
        var panelY = _windowHeight - margin - panelHeight + rise;

        c.Panel = new Vector4((float)panelX, (float)panelY, (float)panelWidth, (float)panelHeight);
        c.CornerRadius = (float)(panelHeight * CornerFactor);
        c.Dispersion = 0.05f;
        c.Bezel = (float)(panelHeight * 0.42);
        c.ShadowSize = 24 * _scale;
        c.Cursor = new Vector2(_pointerX, _pointerY);
        c.CursorInfluence = (float)Math.Clamp(_influence.Value, 0, 1);
        c.DpiScale = _scale;
        c.TileCount = n;

        // While dragging, the other tiles open a gap where the dragged one would land.
        var dragItem = _dragItem;
        var order = new int[n];
        for (var i = 0; i < n; i++)
        {
            order[i] = i;
        }
        if (dragItem >= 0 && dragItem < n)
        {
            var list = order.ToList();
            list.Remove(dragItem);
            list.Insert(Math.Clamp(_dragTarget, 0, list.Count), dragItem);
            order = [.. list];
        }

        var tiles = physics.Layout(centerX);
        var tileBottom = panelY + panelHeight - (panelHeight - baseSize) / 2;
        var hit = new (int, double, double)[n];
        for (var slot = 0; slot < n && slot < tiles.Length; slot++)
        {
            var item = order[slot];
            var t = tiles[slot];
            var cx = centerX + (t.Center - centerX) * squash;
            var size = t.Size * squash;
            var cy = tileBottom - size / 2;
            var hover = t.Hover;
            if (item == dragItem)
            {
                cx = Math.Clamp(_dragX, panelX, panelX + panelWidth);
                cy -= 10 * _scale;   // lifted while dragged
                size *= 1.08;
                hover = 1;
            }
            var v = items[item];
            c.Tiles[slot] = new Vector4((float)cx, (float)cy, (float)(size / 2), (float)hover);
            c.TileState[slot] = new Vector4(v.Slot >= 0 ? 1 : 0, v.Running ? 1 : 0, v.Active ? 1 : 0, Math.Max(0, v.Slot));
            hit[slot] = (item, cx, size / 2);
        }
        _hit = hit;
        ReportHover(items, hit, tileBottom);
        _hitTop = panelY - 70 * _scale;       // magnified icons rise above the shelf
        _hitBottom = panelY + panelHeight;

        return moving || !_appear.IsSettled() || !_influence.IsSettled() || _inside || _dragItem >= 0;
    }

    private void ReportHover(DockTileView[] items, (int Item, double Cx, double Half)[] hit, double tileBottom)
    {
        var item = -1;
        if (_inside && !_dragging && _pressItem < 0)
        {
            item = HitItem(_pointerX, _pointerY);
        }
        if (item < 0 || item >= items.Length)
        {
            if (_hoverItem != -1)
            {
                _hoverItem = -1;
                HoverChanged?.Invoke(null, 0, 0);
            }
            return;
        }
        var entry = hit.FirstOrDefault(h => h.Item == item);
        var cx = (float)entry.Cx;
        var top = (float)(tileBottom - (entry.Half * 2));
        var now = Environment.TickCount64;
        var moved = Math.Abs(cx - _hoverX) > 3 * _scale && now - _hoverTick > 80;
        if (item != _hoverItem || moved)
        {
            _hoverItem = item;
            _hoverX = cx;
            _hoverTick = now;
            HoverChanged?.Invoke(items[item].Label, cx, top);
        }
    }
}
