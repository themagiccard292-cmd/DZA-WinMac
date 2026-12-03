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

    // Small text is rendered at Oversample x size on a second surface and averaged down: smoother, unhinted shapes with
    // even spacing, like the grayscale text macOS draws.
    private const int Oversample = 3;
    private const int MaxOversampledPx = 26;
    private static readonly byte[] CoverageGamma = BuildGamma();
    private HDC _hiDc;
    private HBITMAP _hiDib;
    private HGDIOBJ _hiPrevious;
    private byte* _hiBits;
    private int _hiW, _hiH;

    private static byte[] BuildGamma()
    {
        var lut = new byte[256];
        for (var i = 0; i < 256; i++)
        {
            lut[i] = (byte)Math.Round(Math.Pow(i / 255.0, 0.82) * 255.0);
        }
        return lut;
    }

    private void EnsureHi(int w, int h)
    {
        if (!_hiDc.IsNull && _hiW >= w && _hiH >= h)
        {
            return;
        }
        ReleaseHi();
        _hiW = Math.Max(w, _hiW);
        _hiH = Math.Max(h, _hiH);
        _hiDc = PInvoke.CreateCompatibleDC(HDC.Null);
        var info = new BITMAPINFO();
        info.bmiHeader.biSize = (uint)sizeof(BITMAPINFOHEADER);
        info.bmiHeader.biWidth = _hiW;
        info.bmiHeader.biHeight = -_hiH;
        info.bmiHeader.biPlanes = 1;
        info.bmiHeader.biBitCount = 32;
        info.bmiHeader.biCompression = 0;
        void* bits = null;
        _hiDib = PInvoke.CreateDIBSection(_hiDc, &info, DIB_USAGE.DIB_RGB_COLORS, &bits, HANDLE.Null, 0);
        if (_hiDib.IsNull || bits is null)
        {
            ReleaseHi();
            throw new InvalidOperationException("Could not create the text surface.");
        }
        _hiBits = (byte*)bits;
        _hiPrevious = PInvoke.SelectObject(_hiDc, _hiDib);
        _ = PInvoke.SetBkMode(_hiDc, BACKGROUND_MODE.TRANSPARENT);
        _ = PInvoke.SetTextColor(_hiDc, new COLORREF(0x00FFFFFF));
    }

    private void ReleaseHi()
    {
        if (!_hiDc.IsNull)
        {
            _ = PInvoke.SelectObject(_hiDc, _hiPrevious);
            _ = PInvoke.DeleteObject(_hiDib);
            _ = PInvoke.DeleteDC(_hiDc);
        }
        _hiDc = default;
        _hiDib = default;
        _hiBits = null;
    }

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
        if (text.Length == 0 || _disposed)
        {
            return (0, px);
        }
        var over = px <= MaxOversampledPx ? Oversample : 1;
        var previous = PInvoke.SelectObject(_dc, Font(face, px * over, weight));
        try
        {
            SIZE size = default;
            fixed (char* t = text)
            {
                _ = PInvoke.GetTextExtentPoint32W(_dc, new PCWSTR(t), text.Length, &size);
            }
            return over == 1 ? (size.cx, size.cy) : ((size.cx + over - 1) / over, (size.cy + over - 1) / over);
        }
        finally
        {
            _ = PInvoke.SelectObject(_dc, previous);
        }
    }

    /// <summary>Draws text with its top-left corner at (x, y) in <paramref name="rgb"/> (0xRRGGBB) at the given opacity.</summary>
    public void DrawText(string text, string face, int px, int weight, int x, int y, uint rgb, float opacity = 1f)
    {
        if (text.Length == 0 || _disposed)
        {
            return;
        }
        if (px <= MaxOversampledPx)
        {
            DrawOversampled(text, face, px, weight, x, y, rgb, opacity);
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


    private void DrawOversampled(string text, string face, int px, int weight, int x, int y, uint rgb, float opacity)
    {
        var (mw, mh) = Measure(text, face, px, weight);
        var dw = mw + 4;
        var dh = mh + 2;
        EnsureHi(dw * Oversample, dh * Oversample);
        for (var yy = 0; yy < dh * Oversample; yy++)
        {
            new Span<byte>(_hiBits + (yy * _hiW * 4), dw * Oversample * 4).Clear();
        }
        var previous = PInvoke.SelectObject(_hiDc, Font(face, px * Oversample, weight));
        fixed (char* t = text)
        {
            _ = PInvoke.TextOut(_hiDc, Oversample, 0, new PCWSTR(t), text.Length);
        }
        _ = PInvoke.SelectObject(_hiDc, previous);
        PInvoke.GdiFlush();

        const float Norm = 1f / (Oversample * Oversample * 255f);
        for (var j = 0; j < dh; j++)
        {
            var py = y + j;
            if (py < 0 || py >= Height)
            {
                continue;
            }
            for (var i = 0; i < dw; i++)
            {
                var pxx = x + i - 1;
                if (pxx < 0 || pxx >= Width)
                {
                    continue;
                }
                var sum = 0;
                for (var sy = 0; sy < Oversample; sy++)
                {
                    var row = _hiBits + ((((j * Oversample) + sy) * _hiW) + (i * Oversample)) * 4;
                    for (var sx = 0; sx < Oversample; sx++)
                    {
                        var q = row + (sx * 4);
                        sum += Math.Max(q[0], Math.Max(q[1], q[2]));
                    }
                }
                if (sum == 0)
                {
                    continue;
                }
                var coverage = CoverageGamma[Math.Min(255, (int)(sum * Norm * 255f))] / 255f;
                Blend(pxx, py, rgb, coverage * opacity);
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

    /// <summary>
    /// Draws a premultiplied BGRA picture scaled into the rectangle (x, y, w, h) with 2 x 2 supersampled bilinear filtering,
    /// composited over what is already on the canvas. <paramref name="opacity"/> fades it.
    /// </summary>
    public void DrawImage(byte[] source, int srcWidth, int srcHeight, int x, int y, int w, int h, float opacity = 1f)
    {
        if (source.Length < srcWidth * srcHeight * 4 || w <= 0 || h <= 0)
        {
            return;
        }
        for (var yy = Math.Max(0, y); yy < Math.Min(Height, y + h); yy++)
        {
            for (var xx = Math.Max(0, x); xx < Math.Min(Width, x + w); xx++)
            {
                float b = 0, g = 0, r = 0, a = 0;
                for (var sy = 0; sy < 2; sy++)
                {
                    for (var sx = 0; sx < 2; sx++)
                    {
                        var u = (((xx - x) + ((sx + 0.5f) / 2)) / w * srcWidth) - 0.5f;
                        var v = (((yy - y) + ((sy + 0.5f) / 2)) / h * srcHeight) - 0.5f;
                        var x0 = Math.Clamp((int)MathF.Floor(u), 0, srcWidth - 1);
                        var y0 = Math.Clamp((int)MathF.Floor(v), 0, srcHeight - 1);
                        var x1 = Math.Min(x0 + 1, srcWidth - 1);
                        var y1 = Math.Min(y0 + 1, srcHeight - 1);
                        var fx = Math.Clamp(u - x0, 0f, 1f);
                        var fy = Math.Clamp(v - y0, 0f, 1f);
                        for (var k = 0; k < 4; k++)
                        {
                            var top = (source[(((y0 * srcWidth) + x0) * 4) + k] * (1 - fx)) + (source[(((y0 * srcWidth) + x1) * 4) + k] * fx);
                            var bottom = (source[(((y1 * srcWidth) + x0) * 4) + k] * (1 - fx)) + (source[(((y1 * srcWidth) + x1) * 4) + k] * fx);
                            var value = ((top * (1 - fy)) + (bottom * fy)) * 0.25f;
                            switch (k)
                            {
                                case 0: b += value; break;
                                case 1: g += value; break;
                                case 2: r += value; break;
                                default: a += value; break;
                            }
                        }
                    }
                }
                if (a < 0.5f)
                {
                    continue;
                }
                var o = Math.Clamp(opacity, 0f, 1f);
                var i = ((yy * Width) + xx) * 4;
                var inv = 1f - ((a / 255f) * o);
                Pixels[i] = (byte)Math.Min(255, (b * o) + (Pixels[i] * inv));
                Pixels[i + 1] = (byte)Math.Min(255, (g * o) + (Pixels[i + 1] * inv));
                Pixels[i + 2] = (byte)Math.Min(255, (r * o) + (Pixels[i + 2] * inv));
                Pixels[i + 3] = (byte)Math.Min(255, (a * o) + (Pixels[i + 3] * inv));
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
        ReleaseHi();
        _ = PInvoke.SelectObject(_dc, _previousBitmap);
        foreach (var font in _fonts.Values)
        {
            _ = PInvoke.DeleteObject(font);
        }
        _ = PInvoke.DeleteObject(_dib);
        _ = PInvoke.DeleteDC(_dc);
    }
}
