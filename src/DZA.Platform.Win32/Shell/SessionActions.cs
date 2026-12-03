using Windows.Win32;

namespace DZA.Platform.Win32.Shell;

public static class SessionActions
{
    /// <summary>Locks the workstation (the same as Win+L).</summary>
    public static void Lock() => PInvoke.LockWorkStation();
}
