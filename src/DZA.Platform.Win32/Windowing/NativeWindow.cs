using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace DZA.Platform.Win32.Windowing;

/// <summary>
/// Thin owner of one Win32 window whose messages are routed to a managed virtual method. All windows
/// are created and pumped on the single UI thread. Only OUR OWN windows are ever created; no
/// existing window is subclassed, hooked or modified.
/// </summary>
public abstract unsafe class NativeWindow : IDisposable
{
    private static readonly HashSet<string> RegisteredClasses = [];
    private GCHandle _self;
    private bool _disposed;

    /// <summary>Raised when a window procedure throws; the exception is swallowed so Windows never sees it.</summary>
    public static event Action<Exception>? UnhandledWindowException;

    internal HWND Handle { get; private set; }

    public nint HandleValue => Handle.Value == null ? 0 : (nint)Handle.Value;

    public bool IsCreated => Handle != HWND.Null;

    internal void CreateNative(
        string className, WINDOW_STYLE style, WINDOW_EX_STYLE exStyle, int x, int y, int width, int height)
    {
        EnsureClass(className);
        _self = GCHandle.Alloc(this);
        var module = new HINSTANCE(PInvoke.GetModuleHandle((PCWSTR)null).Value);
        fixed (char* classPtr = className)
        {
            Handle = PInvoke.CreateWindowEx(exStyle, classPtr, (PCWSTR)null, style, x, y, width, height,
                HWND.Null, default(HMENU), module, (void*)GCHandle.ToIntPtr(_self));
        }
        if (Handle == HWND.Null)
        {
            var error = Marshal.GetLastWin32Error();
            _self.Free();
            throw new InvalidOperationException($"CreateWindowEx failed for '{className}' (Win32 error {error}).");
        }
    }

    internal virtual LRESULT OnMessage(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam) =>
        PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);

    protected virtual void OnDestroyed()
    {
    }

    private static void EnsureClass(string className)
    {
        lock (RegisteredClasses)
        {
            if (!RegisteredClasses.Add(className))
            {
                return;
            }
        }

        var namePtr = Marshal.StringToHGlobalUni(className); // lives as long as the process; one per class
        var cls = new WNDCLASSEXW
        {
            cbSize = (uint)sizeof(WNDCLASSEXW),
            style = 0,
            lpfnWndProc = &StaticWndProc,
            hInstance = (HINSTANCE)PInvoke.GetModuleHandle((PCWSTR)null).Value,
            hCursor = PInvoke.LoadCursor(HINSTANCE.Null, PInvoke.IDC_ARROW),
            lpszClassName = (char*)namePtr,
        };
        if (PInvoke.RegisterClassEx(in cls) == 0)
        {
            throw new InvalidOperationException($"RegisterClassEx failed (Win32 error {Marshal.GetLastWin32Error()}).");
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static LRESULT StaticWndProc(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        try
        {
            if (msg == PInvoke.WM_NCCREATE)
            {
                var create = (CREATESTRUCTW*)lParam.Value;
                PInvoke.SetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWLP_USERDATA, (nint)create->lpCreateParams);
            }

            var raw = PInvoke.GetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWLP_USERDATA);
            if (raw != 0 && GCHandle.FromIntPtr(raw).Target is NativeWindow window)
            {
                var result = window.OnMessage(hwnd, msg, wParam, lParam);
                if (msg == PInvoke.WM_NCDESTROY)
                {
                    PInvoke.SetWindowLongPtr(hwnd, WINDOW_LONG_PTR_INDEX.GWLP_USERDATA, 0);
                    window.OnDestroyed();
                }
                return result;
            }
        }
        catch (Exception ex)
        {
            try { UnhandledWindowException?.Invoke(ex); } catch { /* never propagate into native code */ }
        }
        return PInvoke.DefWindowProc(hwnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        if (Handle != HWND.Null)
        {
            PInvoke.DestroyWindow(Handle);
            Handle = HWND.Null;
        }
        if (_self.IsAllocated)
        {
            _self.Free();
        }
        GC.SuppressFinalize(this);
    }
}
