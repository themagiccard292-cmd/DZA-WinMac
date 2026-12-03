using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Dwm;
using Windows.Win32.System.Threading;
using Windows.Win32.UI.WindowsAndMessaging;
using DZA.Core.Dock;

namespace DZA.Platform.Win32.Shell;

/// <summary>One top-level application window as the Dock sees it.</summary>
public sealed record AppWindow(nint Handle, string ExePath, string Title);

/// <summary>
/// Reads which applications currently have an ordinary top-level window (what the Windows taskbar would list). It only
/// observes: no hooks, no injection, nothing is changed in any other application. Window titles are used in memory to
/// decide visibility and are never stored or logged.
/// </summary>
public static unsafe class WindowEnumerator
{
    private static readonly HashSet<string> IgnoredClasses = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "DZAWinMac.GlassWindow", "DZAWinMac.Host",
        "Windows.UI.Core.CoreWindow", "XamlExplorerHostIslandWindow", "ApplicationFrameWindow",
    };

    private static readonly Dictionary<string, string> NameCache = new(StringComparer.OrdinalIgnoreCase);

    [ThreadStatic]
    private static List<AppWindow>? s_collect;

    public static IReadOnlyList<AppWindow> Snapshot()
    {
        var result = new List<AppWindow>();
        s_collect = result;
        try
        {
            PInvoke.EnumWindows(&EnumProc, 0);
        }
        finally
        {
            s_collect = null;
        }
        return result;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static BOOL EnumProc(HWND hwnd, LPARAM lParam)
    {
        try
        {
            Consider(hwnd, s_collect!);
        }
        catch (Exception)
        {
            // a window vanishing mid-enumeration is normal; never throw into native code
        }
        return true;
    }

    private static void Consider(HWND hwnd, List<AppWindow> result)
    {
        if (!PInvoke.IsWindowVisible(hwnd) || PInvoke.GetWindow(hwnd, GET_WINDOW_CMD.GW_OWNER) != HWND.Null)
        {
            return;
        }
        var ex = (WINDOW_EX_STYLE)PInvoke.GetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
        if ((ex & WINDOW_EX_STYLE.WS_EX_TOOLWINDOW) != 0 && (ex & WINDOW_EX_STYLE.WS_EX_APPWINDOW) == 0)
        {
            return;
        }
        int cloaked = 0;
        PInvoke.DwmGetWindowAttribute(hwnd, DWMWINDOWATTRIBUTE.DWMWA_CLOAKED, &cloaked, sizeof(int));
        if (cloaked != 0)
        {
            return;
        }
        var cls = stackalloc char[128];
        var clsLen = PInvoke.GetClassName(hwnd, cls, 128);
        if (IgnoredClasses.Contains(new string(cls, 0, clsLen)))
        {
            return;
        }
        var buf = stackalloc char[256];
        var len = PInvoke.GetWindowText(hwnd, buf, 256);
        if (len <= 0)
        {
            return;
        }
        uint pid;
        if (PInvoke.GetWindowThreadProcessId(hwnd, &pid) == 0 || pid == (uint)Environment.ProcessId)
        {
            return;
        }
        var path = ProcessPath(pid);
        if (path is not null)
        {
            result.Add(new AppWindow((nint)hwnd.Value, path, new string(buf, 0, len)));
        }
    }

    /// <summary>Running applications, grouped by executable, in the order their first window appears in the z-order.</summary>
    public static IReadOnlyList<RunningApp> RunningApps(IReadOnlyList<AppWindow>? windows = null)
    {
        windows ??= Snapshot();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<RunningApp>();
        foreach (var w in windows)
        {
            var id = DockApp.MakeId(w.ExePath);
            if (seen.Add(id))
            {
                list.Add(new RunningApp(id, FriendlyName(w.ExePath), w.ExePath));
            }
        }
        return list;
    }

    /// <summary>Foreground application id (normalised exe path), or null.</summary>
    public static string? ForegroundAppId()
    {
        var hwnd = PInvoke.GetForegroundWindow();
        if (hwnd == HWND.Null)
        {
            return null;
        }
        uint pid;
        if (PInvoke.GetWindowThreadProcessId(hwnd, &pid) == 0)
        {
            return null;
        }
        var path = ProcessPath(pid);
        return path is null ? null : DockApp.MakeId(path);
    }

    /// <summary>Brings the app's most recent window to the front (restoring it if minimised). Returns false if it has no window.</summary>
    public static bool Activate(string appId)
    {
        foreach (var w in Snapshot())
        {
            if (string.Equals(DockApp.MakeId(w.ExePath), appId, StringComparison.OrdinalIgnoreCase))
            {
                var hwnd = new HWND((void*)w.Handle);
                if (PInvoke.IsIconic(hwnd))
                {
                    PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_RESTORE);
                }
                return PInvoke.SetForegroundWindow(hwnd);
            }
        }
        return false;
    }

    /// <summary>Politely asks every window of the app to close (WM_CLOSE), exactly as the window's own close button would.</summary>
    public static int Quit(string appId)
    {
        var n = 0;
        foreach (var w in Snapshot())
        {
            if (string.Equals(DockApp.MakeId(w.ExePath), appId, StringComparison.OrdinalIgnoreCase) &&
                PInvoke.PostMessage(new HWND((void*)w.Handle), PInvoke.WM_CLOSE, 0, 0))
            {
                n++;
            }
        }
        return n;
    }

    private static IEnumerable<AppWindow> WindowsOf(string appId) =>
        Snapshot().Where(w => string.Equals(DockApp.MakeId(w.ExePath), appId, StringComparison.OrdinalIgnoreCase));

    /// <summary>Minimises every window of the app ("Hide").</summary>
    public static int Hide(string appId)
    {
        var n = 0;
        foreach (var w in WindowsOf(appId))
        {
            PInvoke.ShowWindow(new HWND((void*)w.Handle), SHOW_WINDOW_CMD.SW_MINIMIZE);
            n++;
        }
        return n;
    }

    /// <summary>Minimises the app's front window.</summary>
    public static bool Minimize(string appId)
    {
        var w = WindowsOf(appId).FirstOrDefault();
        return w is not null && PInvoke.ShowWindow(new HWND((void*)w.Handle), SHOW_WINDOW_CMD.SW_MINIMIZE);
    }

    /// <summary>Maximises the app's front window, or restores it when it already is maximised ("Zoom").</summary>
    public static bool Zoom(string appId)
    {
        var w = WindowsOf(appId).FirstOrDefault();
        if (w is null)
        {
            return false;
        }
        var hwnd = new HWND((void*)w.Handle);
        return PInvoke.ShowWindow(hwnd, PInvoke.IsZoomed(hwnd) ? SHOW_WINDOW_CMD.SW_RESTORE : SHOW_WINDOW_CMD.SW_MAXIMIZE);
    }

    /// <summary>Asks the app's front window to close (WM_CLOSE), exactly like its close button.</summary>
    public static bool CloseFrontWindow(string appId)
    {
        var w = WindowsOf(appId).FirstOrDefault();
        return w is not null && PInvoke.PostMessage(new HWND((void*)w.Handle), PInvoke.WM_CLOSE, 0, 0);
    }

    /// <summary>Brings one specific window to the front (restoring it if minimised).</summary>
    public static bool ActivateWindow(nint handle)
    {
        var hwnd = new HWND((void*)handle);
        if (PInvoke.IsIconic(hwnd))
        {
            PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_RESTORE);
        }
        return PInvoke.SetForegroundWindow(hwnd);
    }

    /// <summary>Asks one specific window to close (WM_CLOSE), like its close button.</summary>
    public static bool CloseWindow(nint handle) => PInvoke.PostMessage(new HWND((void*)handle), PInvoke.WM_CLOSE, 0, 0);

    /// <summary>Minimises every visible application window (like Win+D) and returns their handles so they can be restored.</summary>
    public static IReadOnlyList<nint> MinimizeAll()
    {
        var list = new List<nint>();
        foreach (var w in Snapshot())
        {
            var hwnd = new HWND((void*)w.Handle);
            if (!PInvoke.IsIconic(hwnd))
            {
                PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_MINIMIZE);
                list.Add(w.Handle);
            }
        }
        return list;
    }

    /// <summary>Restores windows previously minimised by <see cref="MinimizeAll"/> (those that still exist).</summary>
    public static void Restore(IReadOnlyList<nint> handles)
    {
        // Back to front so the original stacking order returns.
        for (var i = handles.Count - 1; i >= 0; i--)
        {
            var hwnd = new HWND((void*)handles[i]);
            if (PInvoke.IsWindowVisible(hwnd) || PInvoke.IsIconic(hwnd))
            {
                PInvoke.ShowWindow(hwnd, SHOW_WINDOW_CMD.SW_SHOWNOACTIVATE);
            }
        }
    }

    public static string FriendlyName(string exePath)
    {
        lock (NameCache)
        {
            if (NameCache.TryGetValue(exePath, out var cached))
            {
                return cached;
            }
        }
        string name;
        try
        {
            var info = FileVersionInfo.GetVersionInfo(exePath);
            name = !string.IsNullOrWhiteSpace(info.FileDescription) ? info.FileDescription.Trim() : Path.GetFileNameWithoutExtension(exePath);
        }
        catch (Exception)
        {
            name = Path.GetFileNameWithoutExtension(exePath);
        }
        lock (NameCache)
        {
            NameCache[exePath] = name;
        }
        return name;
    }

    private static string? ProcessPath(uint pid)
    {
        var h = PInvoke.OpenProcess(PROCESS_ACCESS_RIGHTS.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h.IsNull)
        {
            return null;
        }
        try
        {
            using var safe = new Microsoft.Win32.SafeHandles.SafeFileHandle(h, ownsHandle: false);
            Span<char> buf = stackalloc char[1024];
            uint size = (uint)buf.Length;
            return PInvoke.QueryFullProcessImageName(safe, PROCESS_NAME_FORMAT.PROCESS_NAME_WIN32, buf, ref size)
                ? new string(buf[..(int)size])
                : null;
        }
        finally
        {
            PInvoke.CloseHandle(h);
        }
    }
}
