using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;

namespace DZA.Platform.Win32.Rendering;

/// <summary>
/// A CPU canvas that rasterises anti-aliased text (Windows GDI, so the user's own fonts and rendering rules apply)
/// and simple signed-distance shapes into premultiplied BGRA pixels. The Glass layer uploads the result as an
/// overlay texture, so every piece of UI text in the desktop layer shares one renderer. Not thread-safe.
/// </summary>
public sealed unsafe class TextCanvas : IDisposable
{
    private readonly HDC _dc;
    private readonly HBITMAP _dib;
    private readonly HGDIOBJ _previousBitmap;
    private readonly byte* _bits;
    private readonly Dictionary<(string Face, int Px, int Weight), HFONT> _fonts = [];
    private bool _disposed;

    public TextCanvas(int width, int height)
    {
        Width = Math.Max(1, width);
        Height = Math.Max(1, height);
        Pixels = new byte[Width * Height * 4];
        _dc = PInvoke.CreateCompatibleDC(HDC.Null);
        var info = new BITMAPINFO();
        info.bmiHeader.biSize = (uint)sizeof(BITMAPINFOHEADER);
        info.bmiHeader.biWidth = Width;
        info.bmiHeader.biHeight = -Height;
        info.bmiHeader.biPlanes = 1;
        info.bmiHeader.biBitCount = 32;
        info.bmiHeader.biCompression = 0;
        void* bits = null;
        _dib = PInvoke.CreateDIBSection(_dc, &info, DIB_USAGE.DIB_RGB_COLORS, &bits, HANDLE.Null, 0);
        if (_dib.IsNull || bits is null)
        {
            _ = PInvoke.DeleteDC(_dc);
            throw new InvalidOperationException("Could not create the text surface.");
        }
        _bits = (byte*)bits;
        _previousBitmap = PInvoke.SelectObject(_dc, _dib);
        _ = PInvoke.SetBkMode(_dc, BACKGROUND_MODE.TRANSPARENT);
        _ = PInvoke.SetTextColor(_dc, new COLORREF(0x00FFFFFF));
    }

    public int Width { get; }
    public int Height { get; }

    /// <summary>Premultiplied BGRA, top-down, <see cref="Width"/> x <see cref="Height"/>.</summary>
    public byte[] Pixels { get; }

    public void Clear() => Array.Clear(Pixels);

    private HFONT Font(string face, int px, int weight)
    {
        var key = (face, px, weight);
        if (_fonts.TryGetValue(key, out var font))
        {
            return font;
        }
        fixed (char* f = face)
        {
            // 4 = ANTIALIASED_QUALITY (grayscale: the result is composited over a changing backdrop, so no ClearType fringes).
            font = PInvoke.CreateFont(-px, 0, 0, 0, weight, 0, 0, 0, (FONT_CHARSET)1, (FONT_OUTPUT_PRECISION)0,
                (FONT_CLIP_PRECISION)0, (FONT_QUALITY)4, 0, new PCWSTR(f));
        }
        _fonts[key] = font;
        return font;
    }

    /// <summary>Pixel size of the text in the given font.</summary>
    public (int Width, int Height) Measure(string text, string face, int px, int weight)
    {
        if (text.Length == 0)
        {
            return (0, px);
        }
        var previous = PInvoke.SelectObject(_dc, Font(face, px, weight));
        try
        {
            SIZE size = default;
            fixed (char* t = text)
            {
                _ = PInvoke.GetTextExtentPoint32W(_dc, new PCWSTR(t), text.Length, &size);
            }
            return (size.cx, size.cy);
        }
        finally
        {
            _ = PInvoke.SelectObject(_dc, previous);
        }
    }

    /// <summary>Draws text with its top-left corner at (x, y) in <paramref name="rgb"/> (0xRRGGBB) at the given opacity.</summary>
    public void DrawText(string text, string face, int px, int weight, int x, int y, uint rgb, float opacity = 1f)
    {
        if (text.Length == 0)
        {
            return;
        }
        var (w, h) = Measure(text, face, px, weight);
        w += 4;
        h += 2;
        var x0 = Math.Max(0, x);
        var y0 = Math.Max(0, y);
        var x1 = Math.Min(Width, x + w);
        var y1 = Math.Min(Height, y + h);
        if (x1 <= x0 || y1 <= y0)
        {
            return;
        }

        // Scratch area: clear the DIB rectangle, let GDI draw white text on black, then use its coverage as alpha.
        for (var yy = y0; yy < y1; yy++)
        {
            new Span<byte>(_bits + ((yy * Width) + x0) * 4, (x1 - x0) * 4).Clear();
        }
        var previous = PInvoke.SelectObject(_dc, Font(face, px, weight));
        fixed (char* t = text)
        {
            _ = PInvoke.TextOut(_dc, x, y, new PCWSTR(t), text.Length);
        }
        _ = PInvoke.SelectObject(_dc, previous);
        PInvoke.GdiFlush();

        for (var yy = y0; yy < y1; yy++)
        {
            for (var xx = x0; xx < x1; xx++)
            {
                var s = _bits + (((yy * Width) + xx) * 4);
                var coverage = Math.Max(s[0], Math.Max(s[1], s[2]));
                if (coverage != 0)
                {
                    Blend(xx, yy, rgb, coverage / 255f * opacity);
                }
            }
        }
    }

    /// <summary>
    /// Fills a shape described by a signed-distance function over local pixel coordinates (negative = inside),
    /// anti-aliased to one pixel. The box (x, y, w, h) bounds the evaluation.
    /// </summary>
    public void Fill(int x, int y, int w, int h, Func<float, float, float> distance, uint rgb, float opacity = 1f)
    {
        for (var yy = Math.Max(0, y); yy < Math.Min(Height, y + h); yy++)
        {
            for (var xx = Math.Max(0, x); xx < Math.Min(Width, x + w); xx++)
            {
                var d = distance(xx - x + 0.5f, yy - y + 0.5f);
                var cover = Math.Clamp(0.5f - d, 0f, 1f);
                if (cover > 0f)
                {
                    Blend(xx, yy, rgb, cover * opacity);
                }
            }
        }
    }

    private void Blend(int x, int y, uint rgb, float alpha)
    {
        alpha = Math.Clamp(alpha, 0f, 1f);
        var i = ((y * Width) + x) * 4;
        var inv = 1f - alpha;
        Pixels[i] = (byte)(((rgb & 0xFF) * alpha) + (Pixels[i] * inv));
        Pixels[i + 1] = (byte)((((rgb >> 8) & 0xFF) * alpha) + (Pixels[i + 1] * inv));
        Pixels[i + 2] = (byte)((((rgb >> 16) & 0xFF) * alpha) + (Pixels[i + 2] * inv));
        Pixels[i + 3] = (byte)((255f * alpha) + (Pixels[i + 3] * inv));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _ = PInvoke.SelectObject(_dc, _previousBitmap);
        foreach (var font in _fonts.Values)
        {
            _ = PInvoke.DeleteObject(font);
        }
        _ = PInvoke.DeleteObject(_dib);
        _ = PInvoke.DeleteDC(_dc);
    }
}
