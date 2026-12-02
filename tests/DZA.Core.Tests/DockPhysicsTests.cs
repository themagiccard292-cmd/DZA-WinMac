using DZA.Core.Animation;

namespace DZA.Core.Tests;

public class DockPhysicsTests
{
    private const double Center = 400;

    private static DockPhysics Make() => new(6, baseSize: 48, gap: 10, padding: 14);

    private static void Run(DockPhysics p, double seconds = 1.5)
    {
        for (var t = 0.0; t < seconds; t += 1.0 / 120) p.Step(1.0 / 120, Center);
    }

    [Fact]
    public void Idle_dock_is_unmagnified_and_not_animating()
    {
        var p = Make();
        Run(p, 0.2);
        Assert.False(p.IsAnimating);
        for (var i = 0; i < p.Count; i++) Assert.Equal(1.0, p.Scale(i), 3);
        Assert.Equal(p.BaseWidth, p.CurrentWidth(), 3);
    }

    [Fact]
    public void Pointer_over_a_tile_magnifies_it_most_and_neighbours_less()
    {
        var p = Make();
        var tiles0 = p.Layout(Center);
        p.SetPointer(tiles0[2].Center);
        Run(p);

        var s = Enumerable.Range(0, p.Count).Select(p.Scale).ToArray();
        Assert.True(s[2] > 1.6, $"hovered tile scale was {s[2]}");
        Assert.True(s[2] > s[1] && s[2] > s[3]);
        Assert.True(s[1] > s[0] && s[3] > s[4]);
        Assert.True(s[5] < 1.1);
    }

    [Fact]
    public void Magnified_tiles_never_overlap_and_dock_widens()
    {
        var p = Make();
        p.SetPointer(Center);
        Run(p);
        var t = p.Layout(Center);
        for (var i = 1; i < t.Length; i++)
        {
            var gap = (t[i].Center - t[i].Size / 2) - (t[i - 1].Center + t[i - 1].Size / 2);
            Assert.True(gap >= 9.99, $"tiles {i - 1}/{i} gap {gap}");
        }
        Assert.True(p.CurrentWidth() > p.BaseWidth);
    }

    [Fact]
    public void Layout_stays_centred_on_the_requested_centre()
    {
        var p = Make();
        p.SetPointer(Center + 30);
        Run(p);
        var t = p.Layout(Center);
        var left = t[0].Center - t[0].Size / 2 - 14;
        var right = t[^1].Center + t[^1].Size / 2 + 14;
        Assert.Equal(Center, (left + right) / 2, 2);
    }

    [Fact]
    public void Leaving_returns_every_tile_to_rest_and_stops_animating()
    {
        var p = Make();
        p.SetPointer(Center);
        Run(p);
        p.SetPointer(null);
        Run(p, 2.0);
        Assert.False(p.IsAnimating);
        for (var i = 0; i < p.Count; i++) Assert.InRange(p.Scale(i), 0.999, 1.001);
    }

    [Fact]
    public void Spring_overshoot_exists_but_scale_stays_bounded()
    {
        var p = Make();
        var tiles = p.Layout(Center);
        p.SetPointer(tiles[2].Center);
        double max = 0;
        for (var t = 0.0; t < 1.5; t += 1.0 / 240) { p.Step(1.0 / 240, Center); max = Math.Max(max, p.Scale(2)); }
        Assert.True(max > 1.75, "expected a slight spring overshoot past the 1.75 target");
        Assert.True(max < 2.2, $"overshoot too large: {max}");
    }

    [Fact]
    public void Layout_is_finite_even_after_a_huge_frame_stall()
    {
        var p = Make();
        p.SetPointer(Center);
        p.Step(60.0, Center);
        foreach (var tile in p.Layout(Center))
        {
            Assert.True(double.IsFinite(tile.Center) && double.IsFinite(tile.Size));
            Assert.InRange(tile.Size, 1, 48 * 3);
        }
    }
}
