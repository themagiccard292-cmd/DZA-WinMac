using System.Diagnostics;
using DZA.Core.Input;
using DZA.Core.Logging;
using DZA.Core.Paths;
using DZA.Core.Transactions;
using DZA.Platform.Win32.Shell;
using DZA.Platform.Win32.Windowing;
using Microsoft.Win32.SafeHandles;

namespace DZA.Recovery;

/// <summary>
/// Standalone recovery tool and watchdog. It shares only DZA.Core and DZA.Platform.Win32 with the main app,
/// never needs administrator rights, and restores the user's ACTUAL recorded previous settings from the journal.
///
///   dza-recover                       restore anything the app changed, now (safe to run any time)
///   dza-recover --status              show what is pending, change nothing
///   dza-recover --watch PID [--emergency "Ctrl+Alt+Shift+R"]
///                                     watchdog started by the app: restores if the app dies abnormally and
///                                     owns the emergency-restore hotkey while macOS mode is active
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        var paths = AppPaths.ForCurrentUser();
        paths.EnsureCreated();
        var log = new FileDiagnosticLog(paths.LogDirectory, "recovery");
        var journal = new ChangeJournal(paths.JournalFile, log);
        var coordinator = new RecoveryCoordinator(journal, Win32Restorers.All(), new SystemProcessProbe(), log);

        try
        {
            if (args.Contains("--status"))
            {
                return Status(journal);
            }
            var watchIndex = Array.IndexOf(args, "--watch");
            if (watchIndex >= 0 && watchIndex + 1 < args.Length && int.TryParse(args[watchIndex + 1], out var pid))
            {
                var chordIndex = Array.IndexOf(args, "--emergency");
                var chordText = chordIndex >= 0 && chordIndex + 1 < args.Length ? args[chordIndex + 1] : null;
                return Watch(pid, chordText, journal, coordinator, log);
            }
            return Restore(coordinator, journal);
        }
        catch (Exception ex)
        {
            log.Error("recovery", "Recovery tool failed.", ex);
            Console.Error.WriteLine($"Recovery failed unexpectedly: {ex.Message}");
            return 3;
        }
    }

    private static int Status(ChangeJournal journal)
    {
        journal.Reload();
        Console.WriteLine($"Taskbar state flags: 0x{new Win32TaskbarState().GetState():X}");
        if (!journal.HasPending)
        {
            Console.WriteLine("Nothing pending. DZA WinMac has no unrestored changes to Windows.");
            return 0;
        }
        Console.WriteLine("Pending (unrestored) changes:");
        foreach (var e in journal.Pending)
        {
            Console.WriteLine($"  - {e.Kind}: state={e.State}, last update {e.UpdatedUtc:u}");
        }
        return 1;
    }

    private static int Restore(RecoveryCoordinator coordinator, ChangeJournal journal)
    {
        journal.Reload();
        if (!journal.HasPending)
        {
            Console.WriteLine("Nothing to restore. Windows is in its normal state as far as DZA WinMac is concerned.");
            return 0;
        }
        var report = coordinator.RecoverIfNeeded(force: true);
        foreach (var o in report.Outcomes)
        {
            Console.WriteLine($"  {(o.Restored ? "restored" : "FAILED  ")}  {o.Kind}{(o.Detail is null ? string.Empty : " - " + o.Detail)}");
        }
        if (report.AllRestored)
        {
            Console.WriteLine("Done. Your previous Windows settings were restored from the recorded originals.");
            return 0;
        }
        Console.WriteLine("Some settings could not be confirmed restored. See the log in %LOCALAPPDATA%\\DZAWinMacData\\logs.");
        return 2;
    }

    private static int Watch(int ownerPid, string? chordText, ChangeJournal journal, RecoveryCoordinator coordinator, IDiagnosticLog log)
    {
        Process owner;
        try
        {
            owner = Process.GetProcessById(ownerPid);
        }
        catch (ArgumentException)
        {
            log.Warn("watchdog", $"Owner process {ownerPid} is already gone; recovering now.");
            coordinator.RecoverIfNeeded();
            return 0;
        }

        using var stop = new EventWaitHandle(false, EventResetMode.ManualReset, $@"Local\DZAWinMac.WatchdogStop.{ownerPid}");
        using var armed = new EventWaitHandle(false, EventResetMode.ManualReset, $@"Local\DZAWinMac.WatchdogArmed.{ownerPid}");
        using var emergencySignal = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\DZAWinMac.Emergency.{ownerPid}");
        using var host = new HostWindow();

        if (chordText is not null && KeyChord.TryParse(chordText, out var chord))
        {
            var reg = host.RegisterHotKey(chord, () => Task.Run(() => Emergency(owner, emergencySignal, journal, coordinator, log)));
            log.Info("watchdog", reg.Registered
                ? $"Emergency restore hotkey registered: {reg.Chord}."
                : $"Emergency hotkey {reg.Chord} could not be registered (Win32 error {reg.Win32Error}{(reg.IsConflict ? ", already used by another application" : string.Empty)}). Use the tray menu or dza-recover.exe instead.");
        }

        using var ownerHandle = new ManualResetEvent(false) { SafeWaitHandle = new SafeWaitHandle(owner.Handle, ownsHandle: false) };
        var ownerDied = false;
        var waiter = new Thread(() =>
        {
            var which = WaitHandle.WaitAny([stop, ownerHandle]);
            ownerDied = which == 1;
            host.Post(() => UiThread.Quit());
        }) { IsBackground = true, Name = "DZA.WatchdogWait" };
        waiter.Start();

        armed.Set();   // tells the app we are protecting it; it will not hide the taskbar before this is set
        log.Info("watchdog", $"Watching process {ownerPid}.");
        UiThread.Run();

        host.UnregisterAllHotKeys();
        if (ownerDied)
        {
            log.Warn("watchdog", "App exited without a clean shutdown; restoring recorded Windows settings.");
            var report = coordinator.RecoverIfNeeded();
            log.Info("watchdog", report.AllRestored ? "Restored." : "Restore incomplete.");
        }
        else
        {
            log.Info("watchdog", "Stopped by the app (clean shutdown).");
        }
        return 0;
    }

    private static void Emergency(Process owner, EventWaitHandle signal, ChangeJournal journal, RecoveryCoordinator coordinator, IDiagnosticLog log)
    {
        log.Warn("watchdog", "EMERGENCY RESTORE requested by hotkey.");
        signal.Set(); // ask the app to switch back to Windows mode gracefully (it restores everything itself)

        var deadline = DateTime.UtcNow.AddSeconds(4);
        while (DateTime.UtcNow < deadline)
        {
            journal.Reload();
            if (!journal.HasPending)
            {
                log.Info("watchdog", "App restored Windows mode gracefully.");
                return;
            }
            Thread.Sleep(150);
        }

        // The app did not respond in time (hung). Stop ONLY our own app process, then restore from the journal.
        log.Warn("watchdog", "App did not respond; ending the app process and restoring from the journal.");
        try
        {
            owner.Kill(entireProcessTree: false);
        }
        catch (Exception ex)
        {
            log.Error("watchdog", "Could not end the app process.", ex);
        }
        coordinator.RecoverIfNeeded(force: true);
    }
}
