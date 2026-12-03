using Microsoft.Win32;
using Windows.Graphics.Imaging;
using Windows.Win32;
using Windows.Win32.UI.WindowsAndMessaging;

namespace DZA.Platform.Win32.Shell;

/// <param name="Path">Image file Windows currently uses as wallpaper.</param>
/// <param name="Style">Windows' WallpaperStyle value: 10 fill, 6 fit, 2 stretch, 0 centre (with TileWallpaper 1 = tile), 22 span.</param>
public sealed record WallpaperSource(string Path, int Style, DateTime LastWriteUtc);

public sealed record WallpaperImage(byte[] Bgra, int Width, int Height, string Path);

/// <summary>
/// Reads the user's own wallpaper image file (the one Windows itself draws) and prepares it as a monitor-sized picture for the glass
/// to refract. This never captures the screen and never touches other applications: it only decodes the wallpaper file in-process.
/// </summary>
public static class WallpaperLoader
{
    public static unsafe WallpaperSource? Current()
    {
        try
        {
            var buffer = new char[520];
            fixed (char* p = buffer)
            {
                if (!PInvoke.SystemParametersInfo(SYSTEM_PARAMETERS_INFO_ACTION.SPI_GETDESKWALLPAPER, (uint)buffer.Length, p, 0))
                {
                    return null;
                }
            }
            var path = new string(buffer).TrimEnd('\0');
            if (path.Length == 0 || !File.Exists(path))
            {
                return null;
            }
            using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
            _ = int.TryParse(key?.GetValue("WallpaperStyle") as string, out var style);
            _ = int.TryParse(key?.GetValue("TileWallpaper") as string, out var tile);
            return new WallpaperSource(path, tile == 1 ? 99 : style, File.GetLastWriteTimeUtc(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>Decodes the image to exactly <paramref name="width"/> x <paramref name="height"/> premultiplied BGRA pixels using Windows' placement rules.</summary>
    public static async Task<WallpaperImage?> LoadAsync(string path, int style, int width, int height)
    {
        try
        {
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var random = System.IO.WindowsRuntimeStreamExtensions.AsRandomAccessStream(file);
            var decoder = await BitmapDecoder.CreateAsync(random);
            double iw = decoder.PixelWidth, ih = decoder.PixelHeight;
            if (iw < 1 || ih < 1)
            {
                return null;
            }

            // Scale so the picture covers (fill) or fits inside (fit) the monitor; stretch ignores the aspect ratio.
            double scaleX, scaleY;
            switch (style)
            {
                case 2:
                    scaleX = width / iw;
                    scaleY = height / ih;
                    break;
                case 6:
                    scaleX = scaleY = Math.Min(width / iw, height / ih);
                    break;
                default:
                    scaleX = scaleY = Math.Max(width / iw, height / ih);
                    break;
            }
            var scaledW = Math.Max(1, (int)Math.Ceiling(iw * scaleX));
            var scaledH = Math.Max(1, (int)Math.Ceiling(ih * scaleY));
            var cropW = Math.Min(scaledW, width);
            var cropH = Math.Min(scaledH, height);
            var transform = new BitmapTransform
            {
                ScaledWidth = (uint)scaledW,
                ScaledHeight = (uint)scaledH,
                InterpolationMode = BitmapInterpolationMode.Fant,
                Bounds = new BitmapBounds { X = (uint)((scaledW - cropW) / 2), Y = (uint)((scaledH - cropH) / 2), Width = (uint)cropW, Height = (uint)cropH },
            };
            var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
            var source = pixels.DetachPixelData();

            if (cropW == width && cropH == height)
            {
                return new WallpaperImage(source, width, height, path);
            }
            // Fit: centre on black bars, like Windows does.
            var canvas = new byte[width * height * 4];
            for (var i = 3; i < canvas.Length; i += 4)
            {
                canvas[i] = 255;
            }
            var ox = (width - cropW) / 2;
            var oy = (height - cropH) / 2;
            for (var y = 0; y < cropH; y++)
            {
                Buffer.BlockCopy(source, y * cropW * 4, canvas, (((oy + y) * width) + ox) * 4, cropW * 4);
            }
            return new WallpaperImage(canvas, width, height, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            return null;
        }
    }
}
