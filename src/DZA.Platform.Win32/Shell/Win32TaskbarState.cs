using DZA.Core.Changes;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;

namespace DZA.Platform.Win32.Shell;

/// <summary>
/// Reads/writes the taskbar's documented appbar state via SHAppBarMessage(ABM_GETSTATE/ABM_SETSTATE).
/// This is the same setting exposed in Windows Settings ("Automatically hide the taskbar"). Nothing
/// is injected into Explorer and no taskbar window is touched directly.
/// </summary>
public sealed unsafe class Win32TaskbarState : ITaskbarStateAccessor
{
    private const uint AbmGetState = 0x00000004;
    private const uint AbmSetState = 0x0000000A;

    public int GetState()
    {
        var data = NewData();
        return (int)PInvoke.SHAppBarMessage(AbmGetState, ref data);
    }

    public void SetState(int state)
    {
        var data = NewData();
        data.lParam = (LPARAM)state;
        PInvoke.SHAppBarMessage(AbmSetState, ref data);
    }

    private static APPBARDATA NewData()
    {
        // The handle is only passed as a reference for the shell to identify the taskbar; it is not
        // modified. Null is tolerated if Explorer is mid-restart (state reads then simply report defaults).
        var taskbar = PInvoke.FindWindow("Shell_TrayWnd", null);
        return new APPBARDATA { cbSize = (uint)sizeof(APPBARDATA), hWnd = taskbar };
    }
}
