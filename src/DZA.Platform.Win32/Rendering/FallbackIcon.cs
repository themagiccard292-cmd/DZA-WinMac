namespace DZA.Platform.Win32.Rendering;

/// <summary>
/// An icon drawn in the macOS style (rounded square, soft gradient, the app's initial) for apps the shell has no picture for,
/// so the Dock never shows a bare colour. Colour comes from the name, so an app always gets the same one.
/// </summary>
public static class FallbackIcon
{
    public static byte[] Render(string name, int size)
    {
        var hash = 17;
        foreach (var ch in name)
        {
            hash = (hash * 31) + ch;
        }
        var hue = Math.Abs(hash) % 360;
        var baseColor = FromHsv(hue, 0.62f, 0.86f);
        var deepColor = FromHsv(hue, 0.75f, 0.56f);
        var letter = (name.FirstOrDefault(char.IsLetterOrDigit) is var c && c != default ? char.ToUpperInvariant(c) : '?').ToString();

        using var canvas = new TextCanvas(size, size);
        var s = size;
        var r = s * 0.225f;
        float Squircle(float x, float y)
        {
            var qx = Math.Abs(x - (s / 2f)) - (s / 2f) + r;
            var qy = Math.Abs(y - (s / 2f)) - (s / 2f) + r;
            return (MathF.Sqrt((Math.Max(qx, 0) * Math.Max(qx, 0)) + (Math.Max(qy, 0) * Math.Max(qy, 0))) + Math.Min(Math.Max(qx, qy), 0)) - r;
        }
        // Vertical gradient built from stacked bands, clipped to the rounded square.
        const int Bands = 24;
        for (var i = 0; i < Bands; i++)
        {
            var t = i / (float)(Bands - 1);
            var rgb = Lerp(baseColor, deepColor, t);
            var top = (int)(s * i / (float)Bands);
            var bottom = (int)(s * (i + 1) / (float)Bands) + 1;
            canvas.Fill(0, top, s, bottom - top, (px, py) => Squircle(px, py + top), rgb);
        }
        // Soft highlight across the top half.
        canvas.Fill(0, 0, s, s / 2, (px, py) => Math.Max(Squircle(px, py), py - (s * 0.46f)), 0xFFFFFF, 0.16f);
        var fontPx = (int)(s * 0.52f);
        var (w, h) = canvas.Measure(letter, "Segoe UI", fontPx, 600);
        canvas.DrawText(letter, "Segoe UI", fontPx, 600, (s - w) / 2, (int)((s - h) / 2f) - (int)(s * 0.01f), 0xFFFFFF, 0.96f);
        return (byte[])canvas.Pixels.Clone();
    }

    private static uint Lerp(uint a, uint b, float t)
    {
        uint Ch(int shift) => (uint)Math.Round((((a >> shift) & 0xFF) * (1 - t)) + (((b >> shift) & 0xFF) * t));
        return (Ch(16) << 16) | (Ch(8) << 8) | Ch(0);
    }

    private static uint FromHsv(float h, float sat, float v)
    {
        var c = v * sat;
        var x = c * (1 - Math.Abs((h / 60f % 2) - 1));
        var m = v - c;
        var (r, g, b) = h switch
        {
            < 60 => (c, x, 0f),
            < 120 => (x, c, 0f),
            < 180 => (0f, c, x),
            < 240 => (0f, x, c),
            < 300 => (x, 0f, c),
            _ => (c, 0f, x),
        };
        return ((uint)Math.Round((r + m) * 255) << 16) | ((uint)Math.Round((g + m) * 255) << 8) | (uint)Math.Round((b + m) * 255);
    }
}
