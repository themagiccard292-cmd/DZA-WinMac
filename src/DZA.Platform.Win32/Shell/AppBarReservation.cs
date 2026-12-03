using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Shell;

namespace DZA.Platform.Win32.Shell;

/// <summary>
/// Reserves a strip along the top of a monitor through the documented appbar API (the same mechanism the taskbar uses), so
/// maximised windows stop below our menu bar. The reservation belongs to our window: removing it (or the process ending,
/// even by a crash) gives the space back automatically.
/// </summary>
public sealed unsafe class AppBarReservation : IDisposable
{
    private const uint AbmNew = 0, AbmRemove = 1, AbmQueryPos = 2, AbmSetPos = 3;
    private const uint EdgeTop = 1;
    private const uint CallbackMessage = 0x8000 + 7;
    private nint _hwnd;

    public bool IsActive => _hwnd != 0;

    /// <summary>Reserves <paramref name="height"/> pixels at the top of the given monitor rectangle. Returns the final rectangle, or null if refused.</summary>
    public (int Left, int Top, int Right, int Bottom)? Reserve(nint hwnd, int left, int top, int right, int height)
    {
        Release();
        var data = new APPBARDATA
        {
            cbSize = (uint)sizeof(APPBARDATA),
            hWnd = new HWND((void*)hwnd),
            uCallbackMessage = CallbackMessage,
            uEdge = EdgeTop,
        };
        if (PInvoke.SHAppBarMessage(AbmNew, ref data) == 0)
        {
            return null;
        }
        _hwnd = hwnd;
        data.rc = new RECT { left = left, top = top, right = right, bottom = top + height };
        _ = PInvoke.SHAppBarMessage(AbmQueryPos, ref data);
        data.rc.bottom = data.rc.top + height;
        _ = PInvoke.SHAppBarMessage(AbmSetPos, ref data);
        return (data.rc.left, data.rc.top, data.rc.right, data.rc.bottom);
    }

    public void Release()
    {
        if (_hwnd == 0)
        {
            return;
        }
        var data = new APPBARDATA { cbSize = (uint)sizeof(APPBARDATA), hWnd = new HWND((void*)_hwnd) };
        _ = PInvoke.SHAppBarMessage(AbmRemove, ref data);
        _hwnd = 0;
    }

    /// <summary>The usable desktop area (screen minus appbars), as Windows reports it.</summary>
    public static (int Left, int Top, int Right, int Bottom) WorkArea()
    {
        RECT rect = default;
        _ = PInvoke.SystemParametersInfo(Windows.Win32.UI.WindowsAndMessaging.SYSTEM_PARAMETERS_INFO_ACTION.SPI_GETWORKAREA, 0, &rect, 0);
        return (rect.left, rect.top, rect.right, rect.bottom);
    }

    public void Dispose() => Release();
}
