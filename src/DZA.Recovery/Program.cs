using System.Diagnostics;
using DZA.Core.Input;
using DZA.Core.Logging;
using DZA.Core.Paths;
using DZA.Core.Transactions;
using DZA.Core.Update;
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
///   dza-recover --guard-update        independent update guard (started by the OLD version before it applies an update)
///   dza-recover --rollback-now        restore the preserved previous version immediately (used by a new version that
///                                     detected it cannot run properly)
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
            if (args.Contains("--rollback-now"))
            {
                var tx0 = new UpdateTransactionStore(paths.UpdateTransactionFile).Load();
                return tx0 is null ? 0 : RollBack(new UpdateTransactionStore(paths.UpdateTransactionFile), tx0, paths, journal, coordinator, log, forced: true);
            }
            var guardIndex = Array.IndexOf(args, "--guard-update");
            if (guardIndex >= 0)
            {
                return Guard(paths, journal, coordinator, log);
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

    /// <summary>
    /// Independent update guard: started by the OLD version from a hard-linked copy of itself just before an update is
    /// applied. If the NEW version never proves healthy (crashes before any of our code runs, or hangs), it restores the
    /// Windows desktop and reinstalls the preserved known-good version through the installer's Update.exe. If that is not
    /// possible it leaves Windows restored and records the failure so the next start stays in safe (Windows) mode.
    /// </summary>
    private static int Guard(AppPaths paths, ChangeJournal journal, RecoveryCoordinator coordinator, IDiagnosticLog log)
    {
        var store = new UpdateTransactionStore(paths.UpdateTransactionFile);
        log.Info("guard", "Update guard started.");
        while (true)
        {
            var tx = store.Load();
            var installRoot = string.IsNullOrEmpty(tx?.UpdateExePath) ? null : Path.GetDirectoryName(tx.UpdateExePath);
            var action = GuardPolicy.Decide(tx, DateTimeOffset.UtcNow, InstalledAppRunning(installRoot), TestGuardGrace());
            switch (action)
            {
                case GuardAction.Exit:
                    log.Info("guard", "Update settled; guard exiting.");
                    return 0;
                case GuardAction.RollBack:
                    return RollBack(store, tx!, paths, journal, coordinator, log);
                default:
                    Thread.Sleep(3000);
                    break;
            }
        }
    }

    /// <summary>Automated-test hook only (needs DZA_ALLOW_TEST_HOOKS=1): shortens the crash grace period.</summary>
    private static TimeSpan? TestGuardGrace() =>
        Environment.GetEnvironmentVariable("DZA_ALLOW_TEST_HOOKS") == "1" &&
        int.TryParse(Environment.GetEnvironmentVariable("DZA_TEST_GUARD_GRACE_SECONDS"), out var s) && s is > 0 and < 600
            ? TimeSpan.FromSeconds(s)
            : null;

    private static bool InstalledAppRunning(string? installRoot)
    {
        if (installRoot is null)
        {
            return false;
        }
        foreach (var p in Process.GetProcessesByName("DZAWinMac"))
        {
            try
            {
                var path = p.MainModule?.FileName;
                if (path is not null && path.StartsWith(installRoot, StringComparison.OrdinalIgnoreCase) && !p.HasExited)
                {
                    return true;
                }
            }
            catch (Exception)
            {
                // Access denied for another user's process: not ours.
            }
            finally
            {
                p.Dispose();
            }
        }
        return false;
    }

    private static int RollBack(UpdateTransactionStore store, UpdateTransaction tx, AppPaths paths,
        ChangeJournal journal, RecoveryCoordinator coordinator, IDiagnosticLog log, bool forced = false)
    {
        // Two actors may notice the same failed update (the new version itself and this guard): only one rolls back.
        using var gate = new Mutex(false, @"Local\DZAWinMac.Rollback");
        bool owned;
        try
        {
            owned = gate.WaitOne(TimeSpan.FromSeconds(forced ? 60 : 1));
        }
        catch (AbandonedMutexException)
        {
            owned = true;
        }
        if (!owned)
        {
            log.Info("guard", "Another rollback is already running; nothing to do.");
            return 0;
        }
        try
        {
            var fresh = store.Load() ?? tx;
            if (!forced && fresh.State != UpdateTxState.Applying)
            {
                log.Info("guard", $"Update state is now {fresh.State}; no rollback needed from the guard.");
                return 0;
            }
            return RollBackLocked(store, fresh, paths, journal, coordinator, log);
        }
        finally
        {
            gate.ReleaseMutex();
        }
    }

    private static int RollBackLocked(UpdateTransactionStore store, UpdateTransaction tx, AppPaths paths,
        ChangeJournal journal, RecoveryCoordinator coordinator, IDiagnosticLog log)
    {
        log.Warn("guard", $"Version {tx.ToVersion} did not become healthy; rolling back to {tx.FromVersion}.");
        var installRoot = string.IsNullOrEmpty(tx.UpdateExePath) ? null : Path.GetDirectoryName(tx.UpdateExePath);
        var installers = Process.GetProcessesByName("Update").Length;
        log.Info("guard", $"Before rollback: {Process.GetProcessesByName("DZAWinMac").Length} DZAWinMac process(es), {installers} installer (Update.exe) process(es) running.");
        foreach (var p in Process.GetProcessesByName("DZAWinMac"))
        {
            // Only our own, possibly hung, processes from the install folder (never this tool's own process).
            try
            {
                if (installRoot is not null && p.Id != Environment.ProcessId &&
                    p.MainModule?.FileName.StartsWith(installRoot, StringComparison.OrdinalIgnoreCase) == true)
                {
                    p.Kill();
                    p.WaitForExit(5000);
                }
            }
            catch (Exception)
            {
                // best effort
            }
            finally
            {
                p.Dispose();
            }
        }

        // 1. The Windows desktop always comes first.
        journal.Reload();
        coordinator.RecoverIfNeeded(force: true);

        // 2. Settings the old version understands.
        ConfigSnapshots.RestoreForRollback(paths.ConfigFile, paths.ConfigBackupDirectory, tx.FromVersion, tx.ToVersion);

        // 3. Bring back the verified known-good version.
        var known = new KnownGoodStore(paths.KnownGoodDirectory).TryGet();
        if (known is null || installRoot is null)
        {
            log.Error("guard", "No verified known-good version (or no install folder) available; leaving Windows restored.");
            store.Save(tx with { State = UpdateTxState.RollbackFailed, Reason = "Guard could not find a verified previous version." });
            return 2;
        }
        store.Save(tx with { State = UpdateTxState.RollingBack, RollbackAttempts = tx.RollbackAttempts + 1, Reason = "Rolled back by the update guard." });

        if (known.IsFolder)
        {
            var swap = FolderRollback.SwapIn(installRoot, known.FilePath, tx.Id);
            if (!swap.Success)
            {
                log.Error("guard", $"Could not restore the previous version: {swap.Message}");
                store.Save(tx with { State = UpdateTxState.RollbackFailed, Reason = swap.Message });
                return 2;
            }
            var cur = Path.Combine(installRoot, "current");
            log.Info("guard", $"After swap: current has {Directory.GetFiles(cur, "*", SearchOption.AllDirectories).Length} files, fault-marker={File.Exists(Path.Combine(cur, "fault-crash-on-start.txt"))}, " +
                              $"digest-matches-snapshot={string.Equals(KnownGoodStore.FolderDigest(cur), known.Sha256, StringComparison.OrdinalIgnoreCase)}, attributes={new DirectoryInfo(cur).Attributes}.");
            var started = FolderRollback.StartRestored(installRoot, "--rolled-back");
            log.Info("guard", $"Previous version {known.Version} restored; it {started}.");
            log.Info("guard", $"After start: fault-marker={File.Exists(Path.Combine(cur, "fault-crash-on-start.txt"))}, running DZAWinMac processes={Process.GetProcessesByName("DZAWinMac").Length}, Update.exe processes={Process.GetProcessesByName("Update").Length}.");
            return 0;
        }

        var updateExe = tx.UpdateExePath;
        if (!File.Exists(updateExe))
        {
            store.Save(tx with { State = UpdateTxState.RollbackFailed, Reason = "The installer is missing." });
            return 2;
        }
        var packages = Path.Combine(installRoot, "packages");
        Directory.CreateDirectory(packages);
        var staged = Path.Combine(packages, Path.GetFileName(known.FilePath));
        File.Copy(known.FilePath, staged, overwrite: true);

        try
        {
            var psi = new ProcessStartInfo(updateExe) { UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add("apply");
            psi.ArgumentList.Add("--package");
            psi.ArgumentList.Add(staged);
            using var proc = Process.Start(psi);
            proc?.WaitForExit(120_000);
            log.Info("guard", $"Installer finished with exit code {proc?.ExitCode}.");
            return proc?.ExitCode == 0 ? 0 : 2;
        }
        catch (Exception ex)
        {
            log.Error("guard", "Could not run the installer for the rollback.", ex);
            store.Save(tx with { State = UpdateTxState.RollbackFailed, Reason = ex.Message });
            return 2;
        }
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
