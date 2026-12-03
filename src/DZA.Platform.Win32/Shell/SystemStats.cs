using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.SystemInformation;

namespace DZA.Platform.Win32.Shell;

public sealed record SystemSnapshot(double CpuPercent, double MemoryPercent, long MemoryTotalBytes, long DiskFreeBytes, long DiskTotalBytes);

/// <summary>CPU, memory and system-drive usage from documented counters. CPU is the change since the previous call.</summary>
public sealed class SystemStats
{
    private ulong _lastIdle, _lastTotal;

    public SystemSnapshot Read()
    {
        double cpu = 0;
        if (PInvoke.GetSystemTimes(out var idle, out var kernel, out var user))
        {
            var i = ToUlong(idle);
            var total = ToUlong(kernel) + ToUlong(user);   // kernel time already includes idle time
            if (_lastTotal != 0 && total > _lastTotal)
            {
                var dTotal = total - _lastTotal;
                var dIdle = i - _lastIdle;
                cpu = Math.Clamp((1.0 - ((double)dIdle / dTotal)) * 100, 0, 100);
            }
            _lastIdle = i;
            _lastTotal = total;
        }

        double mem = 0;
        long memTotal = 0;
        var status = new MEMORYSTATUSEX { dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (PInvoke.GlobalMemoryStatusEx(ref status))
        {
            mem = status.dwMemoryLoad;
            memTotal = (long)status.ullTotalPhys;
        }

        long free = 0, size = 0;
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory) ?? "C:\\");
            free = drive.AvailableFreeSpace;
            size = drive.TotalSize;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // No system drive information; shown as unavailable.
        }
        return new SystemSnapshot(cpu, mem, memTotal, free, size);
    }

    private static ulong ToUlong(System.Runtime.InteropServices.ComTypes.FILETIME t) => ((ulong)(uint)t.dwHighDateTime << 32) | (uint)t.dwLowDateTime;
}
