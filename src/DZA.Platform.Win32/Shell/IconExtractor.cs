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
    public static byte[]? Extract(string path, int size) => Extract(path, size, SIIGBF.SIIGBF_ICONONLY | SIIGBF.SIIGBF_BIGGERSIZEOK);

    /// <summary>
    /// Always returns a picture: tries each path (then the Start Menu shortcut with the same name, which also covers Store apps),
    /// and as a last resort draws a macOS-style tile with the app's initial.
    /// </summary>
    public static byte[] ExtractBest(string name, IEnumerable<string?> paths, int size)
    {
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || path.StartsWith("ms-", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var pixels = Extract(path, size) ?? Extract(path, size, SIIGBF.SIIGBF_BIGGERSIZEOK);
            if (pixels is not null)
            {
                return pixels;
            }
        }
        var shortcut = StartMenuShortcut(name);
        if (shortcut is not null)
        {
            var pixels = Extract(shortcut, size) ?? Extract(shortcut, size, SIIGBF.SIIGBF_BIGGERSIZEOK);
            if (pixels is not null)
            {
                return pixels;
            }
        }
        return Rendering.FallbackIcon.Render(name, size);
    }

    private static readonly Lazy<Dictionary<string, string>> Shortcuts = new(() =>
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var c in AppIndex.Applications())
            {
                map.TryAdd(c.Name, c.Target);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // No Start Menu to read; the fallback tile is used instead.
        }
        return map;
    });

    private static string? StartMenuShortcut(string name) => Shortcuts.Value.TryGetValue(name, out var path) ? path : null;

    private static byte[]? Extract(string path, int size, SIIGBF flags)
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
            factory->GetImage(new SIZE { cx = size, cy = size }, flags, &bitmap);   // throws on failure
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
