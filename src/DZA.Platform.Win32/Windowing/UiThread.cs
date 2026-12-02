using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace DZA.Platform.Win32.Windowing;

/// <summary>The single Win32 message loop that owns every window of the environment.</summary>
public static class UiThread
{
    private static uint _threadId;

    public static bool IsUiThread => _threadId != 0 && PInvoke.GetCurrentThreadId() == _threadId;

    /// <summary>Runs the message loop until <see cref="Quit"/> is called. Returns the exit code.</summary>
    public static int Run()
    {
        _threadId = PInvoke.GetCurrentThreadId();
        while (true)
        {
            var r = PInvoke.GetMessage(out var msg, HWND.Null, 0, 0);
            if (r.Value == 0)
            {
                return (int)msg.wParam.Value;   // WM_QUIT
            }
            if (r.Value == -1)
            {
                return -1;
            }
            PInvoke.TranslateMessage(in msg);
            PInvoke.DispatchMessage(in msg);
        }
    }

    public static void Quit(int exitCode = 0)
    {
        if (_threadId != 0)
        {
            PInvoke.PostThreadMessage(_threadId, PInvoke.WM_QUIT, (WPARAM)(nuint)exitCode, (LPARAM)0);
        }
    }
}
