using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.HiDpi;

namespace DZA.Platform.Win32.Display;

public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

public sealed record MonitorDescriptor(nint Handle, PixelRect Bounds, PixelRect WorkArea, bool IsPrimary, uint Dpi)
{
    public double Scale => Dpi / 96.0;
}

/// <summary>Enumerates attached displays (documented EnumDisplayMonitors / GetDpiForMonitor).</summary>
public static unsafe class MonitorEnumerator
{
    public static IReadOnlyList<MonitorDescriptor> GetAll()
    {
        var list = new List<MonitorDescriptor>();
        var handle = GCHandle.Alloc(list);
        try
        {
            PInvoke.EnumDisplayMonitors(HDC.Null, null, &Callback, (LPARAM)GCHandle.ToIntPtr(handle));
        }
        finally
        {
            handle.Free();
        }
        return list;
    }

    public static MonitorDescriptor? Primary()
    {
        var all = GetAll();
        return all.FirstOrDefault(m => m.IsPrimary) ?? (all.Count > 0 ? all[0] : null);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static BOOL Callback(HMONITOR monitor, HDC hdc, RECT* rect, LPARAM data)
    {
        var list = (List<MonitorDescriptor>)GCHandle.FromIntPtr((nint)data.Value).Target!;
        var info = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
        if (PInvoke.GetMonitorInfo(monitor, ref info))
        {
            uint dpi = 96;
            if (PInvoke.GetDpiForMonitor(monitor, MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, out var dx, out _).Succeeded)
            {
                dpi = dx;
            }
            list.Add(new MonitorDescriptor(
                (nint)monitor.Value,
                new PixelRect(info.rcMonitor.left, info.rcMonitor.top, info.rcMonitor.right, info.rcMonitor.bottom),
                new PixelRect(info.rcWork.left, info.rcWork.top, info.rcWork.right, info.rcWork.bottom),
                (info.dwFlags & 1) != 0, // MONITORINFOF_PRIMARY
                dpi));
        }
        return true;
    }
}
