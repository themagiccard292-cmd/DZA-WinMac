using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;

namespace DZA.Platform.Win32.Shell;

public sealed record ForegroundInfo(uint ProcessId, string ProcessName);

/// <summary>
/// Event-driven (no polling) foreground-application tracking using SetWinEventHook with
/// WINEVENT_OUTOFCONTEXT, which runs in OUR process and injects nothing into other applications.
/// Window titles are deliberately not read.
/// </summary>
public sealed unsafe class ForegroundWatcher : IDisposable
{
    private static ForegroundWatcher? s_instance;
    private HWINEVENTHOOK _hook;

    public event Action<ForegroundInfo>? Changed;

    public void Start()
    {
        if (_hook != HWINEVENTHOOK.Null)
        {
            return;
        }
        s_instance = this;
        _hook = PInvoke.SetWinEventHook(
            PInvoke.EVENT_SYSTEM_FOREGROUND, PInvoke.EVENT_SYSTEM_FOREGROUND,
            HMODULE.Null, &Callback, 0, 0, PInvoke.WINEVENT_OUTOFCONTEXT | PInvoke.WINEVENT_SKIPOWNPROCESS);
        if (_hook == HWINEVENTHOOK.Null)
        {
            s_instance = null;
            throw new InvalidOperationException($"SetWinEventHook failed (Win32 error {Marshal.GetLastWin32Error()}).");
        }
    }

    public void Stop()
    {
        if (_hook != HWINEVENTHOOK.Null)
        {
            PInvoke.UnhookWinEvent(_hook);
            _hook = HWINEVENTHOOK.Null;
        }
        if (ReferenceEquals(s_instance, this))
        {
            s_instance = null;
        }
    }

    public void Dispose() => Stop();

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void Callback(HWINEVENTHOOK hook, uint evt, HWND hwnd, int idObject, int idChild, uint thread, uint time)
    {
        try
        {
            if (hwnd == HWND.Null)
            {
                return;
            }
            uint pid;
            if (PInvoke.GetWindowThreadProcessId(hwnd, &pid) == 0)
            {
                return;
            }
            var name = "unknown";
            try
            {
                using var p = Process.GetProcessById((int)pid);
                name = p.ProcessName;
            }
            catch
            {
                // process may have exited or be inaccessible (elevated); that's fine.
            }
            s_instance?.Changed?.Invoke(new ForegroundInfo(pid, name));
        }
        catch
        {
            // never throw into native code
        }
    }
}
