using System.Diagnostics;

namespace DZA.Core.Transactions;

/// <summary>Real <see cref="IProcessProbe"/>. A reused PID is detected by comparing start times.</summary>
public sealed class SystemProcessProbe : IProcessProbe
{
    private static readonly TimeSpan Tolerance = TimeSpan.FromSeconds(3);

    public bool IsAlive(int pid, DateTimeOffset expectedStartUtc)
    {
        if (pid <= 0)
        {
            return false;
        }
        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.HasExited)
            {
                return false;
            }
            var started = new DateTimeOffset(process.StartTime.ToUniversalTime());
            return (started - expectedStartUtc).Duration() <= Tolerance;
        }
        catch (ArgumentException)
        {
            return false; // no such process
        }
        catch (Exception)
        {
            // Cannot inspect (access denied, etc.): assume alive. Wrongly "recovering" a live
            // instance is worse than waiting for the next check.
            return true;
        }
    }
}
