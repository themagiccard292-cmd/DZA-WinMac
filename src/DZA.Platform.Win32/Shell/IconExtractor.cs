using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.Shell;

namespace DZA.Platform.Win32.Shell;

/// <summary>
/// Asks the Windows shell for an application's icon at high resolution (the same icon Explorer shows), as straight
/// pixel data. Read-only: it never alters the application or its files.
/// </summary>
public static unsafe class IconExtractor
{
    /// <summary>
    /// Returns <paramref name="size"/> x <paramref name="size"/> premultiplied BGRA pixels, or null if the shell has no icon
    /// for this path. Safe to call from any thread.
    /// </summary>
    public static byte[]? Extract(string path, int size)
    {
        IShellItemImageFactory* factory = null;
        HBITMAP bitmap = default;
        try
        {
            var iid = IShellItemImageFactory.IID_Guid;
            fixed (char* p = path)
            {
                var hr = PInvoke.SHCreateItemFromParsingName(p, null, &iid, (void**)&factory);
                if (hr.Failed || factory is null)
                {
                    return null;
                }
            }
            factory->GetImage(new SIZE { cx = size, cy = size }, SIIGBF.SIIGBF_ICONONLY | SIIGBF.SIIGBF_BIGGERSIZEOK, &bitmap);   // throws on failure
            if (bitmap.IsNull)
            {
                return null;
            }
            return ToPremultipliedBgra(bitmap, size);
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (!bitmap.IsNull)
            {
                PInvoke.DeleteObject(bitmap);
            }
            if (factory is not null)
            {
                factory->Release();
            }
        }
    }

    private static byte[]? ToPremultipliedBgra(HBITMAP bitmap, int size)
    {
        var info = new BITMAPINFO();
        info.bmiHeader.biSize = (uint)sizeof(BITMAPINFOHEADER);
        info.bmiHeader.biWidth = size;
        info.bmiHeader.biHeight = -size;   // top-down
        info.bmiHeader.biPlanes = 1;
        info.bmiHeader.biBitCount = 32;
        info.bmiHeader.biCompression = 0;  // BI_RGB
        var pixels = new byte[size * size * 4];
        var dc = PInvoke.GetDC(HWND.Null);
        try
        {
            fixed (byte* dest = pixels)
            {
                // The shell may hand back a different size than asked for; GetDIBits stretches nothing, so verify.
                var lines = PInvoke.GetDIBits(dc, bitmap, 0, (uint)size, dest, &info, DIB_USAGE.DIB_RGB_COLORS);
                if (lines == 0)
                {
                    return null;
                }
            }
        }
        finally
        {
            _ = PInvoke.ReleaseDC(HWND.Null, dc);
        }

        var any = false;
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var a = pixels[i + 3];
            if (a != 0)
            {
                any = true;
            }
            if (a is not 0 and not 255)
            {
                pixels[i] = (byte)((pixels[i] * a + 127) / 255);
                pixels[i + 1] = (byte)((pixels[i + 1] * a + 127) / 255);
                pixels[i + 2] = (byte)((pixels[i + 2] * a + 127) / 255);
            }
        }
        return any ? pixels : null;
    }
}
