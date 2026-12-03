using DZA.Platform.Win32.Rendering;

namespace DZA.Shell.Components;

/// <summary>Small drawing helpers shared by the CPU-drawn glass surfaces.</summary>
public static class UiShapes
{
    public static void RoundRect(TextCanvas c, float x, float y, float w, float h, float r, uint rgb, float alpha = 1f)
    {
        var ix = (int)Math.Floor(x);
        var iy = (int)Math.Floor(y);
        var iw = (int)Math.Ceiling(w) + 2;
        var ih = (int)Math.Ceiling(h) + 2;
        c.Fill(ix, iy, iw, ih, (px, py) =>
        {
            var lx = px + ix - x - (w / 2);
            var ly = py + iy - y - (h / 2);
            var qx = Math.Abs(lx) - (w / 2) + r;
            var qy = Math.Abs(ly) - (h / 2) + r;
            return (MathF.Sqrt((Math.Max(qx, 0) * Math.Max(qx, 0)) + (Math.Max(qy, 0) * Math.Max(qy, 0))) + Math.Min(Math.Max(qx, qy), 0)) - r;
        }, rgb, alpha);
    }

    public static void Circle(TextCanvas c, float cx, float cy, float radius, uint rgb, float alpha = 1f)
    {
        var ix = (int)Math.Floor(cx - radius) - 1;
        var iy = (int)Math.Floor(cy - radius) - 1;
        var size = (int)Math.Ceiling(radius * 2) + 3;
        c.Fill(ix, iy, size, size, (px, py) =>
        {
            var dx = px + ix - cx;
            var dy = py + iy - cy;
            return MathF.Sqrt((dx * dx) + (dy * dy)) - radius;
        }, rgb, alpha);
    }

    /// <summary>Draws text horizontally centred on <paramref name="cx"/> and vertically centred on <paramref name="cy"/>.</summary>
    public static void CenteredText(TextCanvas c, string text, string face, int px, int weight, float cx, float cy, uint rgb, float alpha = 1f)
    {
        var (w, h) = c.Measure(text, face, px, weight);
        c.DrawText(text, face, px, weight, (int)(cx - (w / 2f)), (int)(cy - (h / 2f)), rgb, alpha);
    }
}
