using Microsoft.Win32;

namespace DZA.Platform.Win32.Shell;

/// <summary>Reads (never writes) the user's app theme preference so Auto appearance can follow it.</summary>
public static class SystemTheme
{
    public static bool IsDarkModePreferred()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
        }
        catch
        {
            return false;
        }
    }
}
