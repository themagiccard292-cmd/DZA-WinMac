using System.Numerics;
using DZA.Core.Animation;

namespace DZA.Glass;

/// <summary>What the Spotlight panel shows right now (set by its controller).</summary>
public sealed record SpotlightLayout(int Rows, int Selected, IReadOnlyList<int> IconSlots);

/// <summary>
/// The Spotlight panel: a large Liquid Glass search field with a results list. Rows' icons come from the atlas, text from the
/// overlay; the controller owns the query and the results. Geometry helpers are shared so text lines up with the glass.
/// </summary>
public sealed class SpotlightContent : IGlassContent
{
    public const float PanelWidthDp = 680;
    public const float SearchHeightDp = 64;
    public const float RowHeightDp = 50;
    public const float TopMarginDp = 14;
    public const float ListPaddingDp = 8;
    public const int MaxRows = 8;

    private readonly OverlayTexture _overlay;
    private readonly IconAtlas _atlas;
    private readonly int _width;
    private readonly float _scale;
    private Spring _height;
    private Spring _selectedY;
    private volatile SpotlightLayout _layout = new(0, 0, []);
    private volatile int _hoverRow = -1;
    private volatile float _pointerX;
    private volatile float _pointerY;
    private volatile bool _inside;

    public SpotlightContent(OverlayTexture overlay, IconAtlas atlas, int width, float scale)
    {
        _overlay = overlay;
        _atlas = atlas;
        _width = width;
        _scale = scale;
        _height = new Spring(SearchHeightDp * scale);
        _selectedY = new Spring(RowCenterY(0, scale));
    }

    public event Action<char>? Typed;
    public event Action<int>? KeyPressed;
    public event Action<int>? RowClicked;
    public event Action<int>? RowHovered;

    public OverlayTexture? Overlay => _overlay;
    public IconAtlas? Atlas => _atlas;

    public SpotlightLayout Layout { get => _layout; set => _layout = value; }

    public static float PanelX(int windowWidth, float scale) => (windowWidth - (PanelWidthDp * scale)) / 2;
    public static float PanelTop(float scale) => TopMarginDp * scale;
    public static float RowCenterY(int row, float scale) =>
        PanelTop(scale) + ((SearchHeightDp + ListPaddingDp) * scale) + ((row + 0.5f) * RowHeightDp * scale);
    public static float PanelHeight(int rows, float scale) =>
        (SearchHeightDp + (rows > 0 ? (ListPaddingDp * 2) + (rows * RowHeightDp) : 0)) * scale;

    public void KeyChar(char c) => Typed?.Invoke(c);
    public void KeyDown(int virtualKey) => KeyPressed?.Invoke(virtualKey);

    public bool HitTest(float x, float y)
    {
        var px = PanelX(_width, _scale);
        return x >= px && x <= px + (PanelWidthDp * _scale) && y >= PanelTop(_scale) && y <= PanelTop(_scale) + (float)_height.Value + (4 * _scale);
    }

    private int RowAt(float x, float y)
    {
        var layout = _layout;
        for (var i = 0; i < layout.Rows; i++)
        {
            var cy = RowCenterY(i, _scale);
            if (y >= cy - (RowHeightDp * _scale / 2) && y < cy + (RowHeightDp * _scale / 2) && HitTest(x, y))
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
        var row = RowAt(x, y);
        if (row != _hoverRow)
        {
            _hoverRow = row;
            if (row >= 0)
            {
                RowHovered?.Invoke(row);
            }
        }
    }

    public void PointerLeft() => _inside = false;

    public void PointerUp(float x, float y, PointerButton button)
    {
        var row = RowAt(x, y);
        if (button == PointerButton.Left && row >= 0)
        {
            RowClicked?.Invoke(row);
        }
    }

    public bool Update(double dtSeconds, double timeSeconds, ref GlassConstants constants)
    {
        _ = timeSeconds;
        ref var c = ref constants;
        var s = _scale;
        var layout = _layout;
        _height.Target = PanelHeight(layout.Rows, s);
        _height.Step(dtSeconds, 900, 1.0);
        _selectedY.Target = RowCenterY(Math.Clamp(layout.Selected, 0, MaxRows - 1), s);
        _selectedY.Step(dtSeconds, 1400, 1.0);

        var panelW = PanelWidthDp * s;
        var panelX = PanelX(_width, s);
        c.Panel = new Vector4(panelX, PanelTop(s), panelW, (float)_height.Value);
        c.CornerRadius = 22 * s;
        c.Bezel = 20 * s;
        c.Dispersion = 0.12f;
        c.ShadowSize = 26 * s;
        c.Cursor = new Vector2(_pointerX, _pointerY);
        c.CursorInfluence = _inside ? 0.8f : 0.2f;
        c.DpiScale = s;
        c.OverlayRect = new Vector4(0, 0, _overlay.Width, _overlay.Height);

        var n = Math.Min(layout.Rows, MaxRows);
        var tile = 0;
        for (var i = 0; i < n; i++)
        {
            var slot = i < layout.IconSlots.Count ? layout.IconSlots[i] : -1;
            if (slot < 0)
            {
                continue;
            }
            c.Tiles[tile] = new Vector4(panelX + ((18 + 17) * s), RowCenterY(i, s), 17 * s, 0);
            c.TileState[tile] = new Vector4(1, 0, 0, slot);
            tile++;
        }
        c.TileCount = tile;

        if (layout.Rows > 0)
        {
            c.Highlights[0] = new Vector4(panelX + (8 * s), (float)_selectedY.Value - (RowHeightDp * s / 2) + (2 * s), panelW - (16 * s), (RowHeightDp * s) - (4 * s));
            c.HighlightStyle[0] = new Vector4(11 * s, 1, 0, 0);
        }
        return !_height.IsSettled(0.2, 2) || !_selectedY.IsSettled(0.2, 2);
    }
}
