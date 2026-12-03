using System.Diagnostics;

namespace DZA.Platform.Win32.Shell;

/// <summary>
/// Restores a verified-good snapshot of the installed app folder as the live <c>current</c> folder of a Velopack
/// installation. Used when an update left a version that cannot run. Never throws; the failed folder is put back if
/// anything goes wrong half-way so the installation is never left without a <c>current</c> folder it started with.
/// </summary>
public static class FolderRollback
{
    public const string MainExe = "DZAWinMac.exe";

    public sealed record Result(bool Success, string Message);

    public static Result SwapIn(string installRoot, string snapshotDirectory, string tag)
    {
        var current = Path.Combine(installRoot, "current");
        var aside = Path.Combine(installRoot, "current.failed-" + tag);
        var movedAside = false;
        try
        {
            if (!File.Exists(Path.Combine(snapshotDirectory, MainExe)))
            {
                return new(false, "The preserved version is incomplete (main program missing).");
            }
            if (Directory.Exists(aside))
            {
                Directory.Delete(aside, recursive: true);
            }
            if (Directory.Exists(current))
            {
                MoveWithRetry(current, aside);
                movedAside = true;
            }
            FileLinks.StageDirectory(snapshotDirectory, current);
            if (!File.Exists(Path.Combine(current, MainExe)))
            {
                throw new IOException("The restored folder does not contain the main program.");
            }
            TryDelete(aside);
            DeleteDownloadedPackages(installRoot);
            return new(true, "Previous version restored.");
        }
        catch (Exception ex)
        {
            try
            {
                if (Directory.Exists(current) && movedAside)
                {
                    Directory.Delete(current, recursive: true);
                }
                if (movedAside && Directory.Exists(aside) && !Directory.Exists(current))
                {
                    Directory.Move(aside, current);
                }
            }
            catch (Exception)
            {
                // nothing more we can do; the caller falls back to safe mode (Windows desktop, no overlays)
            }
            return new(false, ex.Message);
        }
    }

    /// <summary>Starts the restored version and reports what happened to it in the first seconds (for the log).</summary>
    public static string StartRestored(string installRoot, string argument)
    {
        try
        {
            var exe = Path.Combine(installRoot, "current", MainExe);
            using var p = Process.Start(new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(exe)!,
                ArgumentList = { argument },
            });
            if (p is null)
            {
                return "could not be started";
            }
            return p.WaitForExit(4000) ? $"started (pid {p.Id}) but exited within 4 s with code {p.ExitCode}" : $"started (pid {p.Id}) and still running";
        }
        catch (Exception ex)
        {
            return "could not be started: " + ex.Message;
        }
    }

    /// <summary>
    /// Removes downloaded update packages so nothing can re-apply the failed version. The next update check downloads a fresh
    /// package (and skips versions recorded as bad).
    /// </summary>
    private static void DeleteDownloadedPackages(string installRoot)
    {
        try
        {
            var packages = Path.Combine(installRoot, "packages");
            if (Directory.Exists(packages))
            {
                foreach (var f in Directory.GetFiles(packages, "*.nupkg"))
                {
                    File.Delete(f);
                }
            }
        }
        catch (Exception)
        {
            // best effort; start-up auto-apply is disabled anyway
        }
    }

    private static void MoveWithRetry(string from, string to)
    {
        // Antivirus scanners and exiting processes can hold a folder for a moment.
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 20)
            {
                Thread.Sleep(500);
            }
        }
    }

    private static void TryDelete(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (Exception)
        {
            // leftover is harmless
        }
    }
}
