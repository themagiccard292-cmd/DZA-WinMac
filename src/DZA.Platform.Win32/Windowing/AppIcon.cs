using Windows.Win32;
using Windows.Win32.Foundation;

namespace DZA.Platform.Win32.Windowing;

public static class AppIcon
{
    /// <summary>Loads the first icon of the running executable (for the tray). Returns 0 if unavailable.</summary>
    public static unsafe nint LoadFromCurrentExecutable()
    {
        var path = Environment.ProcessPath;
        if (string.IsNullOrEmpty(path))
        {
            return 0;
        }
        fixed (char* p = path)
        {
            var module = new HINSTANCE(PInvoke.GetModuleHandle((PCWSTR)null).Value);
            var icon = PInvoke.ExtractIcon(module, p, 0);
            // ExtractIcon returns 0 for "no icons" and 1 for "not an executable".
            var raw = (nint)icon.Value;
            return raw is 0 or 1 ? 0 : raw;
        }
    }
}
