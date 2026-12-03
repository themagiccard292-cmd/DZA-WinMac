using System.Diagnostics;
using DZA.Core.Logging;
using DZA.Core.Paths;
using DZA.Core.Transactions;
using DZA.Core.Update;
using DZA.Platform.Win32.Shell;
using DZA.Updater;

namespace DZA.Shell;

/// <summary>What the start-up rollback check concluded.</summary>
internal sealed record StartupOutcome(bool SafeMode, string? Notice);

/// <summary>
/// Everything that keeps a bad update from trapping the user: verify at start-up whether the update that brought us here
/// is healthy, roll back if not, commit it once it is, and start the independent guard before an update is applied.
/// </summary>
internal static class UpdateLifecycle
{
    public static StartupOutcome EvaluateAtStartup(AppPaths paths, IDiagnosticLog log, StartupHealthTracker health, Func<RecoveryCoordinator> recovery)
    {
        var store = new UpdateTransactionStore(paths.UpdateTransactionFile);
        var tx = store.Load();
        var known = new KnownGoodStore(paths.KnownGoodDirectory).TryGet();
        var unhealthy = health.Load().UnhealthyStarts;
        var decision = RollbackPolicy.Decide(tx, BuildInfo.Version, unhealthy, DateTimeOffset.UtcNow, known is not null);
        log.Info("update", $"Start-up update check: {decision.Action} ({decision.Reason})");

        switch (decision.Action)
        {
            case RollbackAction.ClearStale:
                store.Clear();
                return new(false, null);

            case RollbackAction.MarkRolledBack:
                store.Save(tx! with { State = UpdateTxState.RolledBack });
                health.MarkBad(tx!.ToVersion);
                health.Reset();
                CleanupGuard(paths);
                return new(false, $"Version {tx.ToVersion} did not work on this PC and was automatically rolled back to {tx.FromVersion}. Your settings were kept.");

            case RollbackAction.RollBack:
                return RollBack(paths, log, health, recovery, store, tx!, known!, decision.Reason);

            case RollbackAction.EnterSafeMode:
                return SafeMode(paths, log, recovery, store, tx, decision.Reason);

            default:
                return new(false, null);
        }
    }

    private static StartupOutcome RollBack(AppPaths paths, IDiagnosticLog log, StartupHealthTracker health,
        Func<RecoveryCoordinator> recovery, UpdateTransactionStore store, UpdateTransaction tx, KnownGoodStore.KnownGood known, string reason)
    {
        log.Warn("update", $"Rolling back {tx.ToVersion} -> {tx.FromVersion}: {reason}");
        // The Windows desktop is restored before anything else.
        recovery().RecoverIfNeeded(force: true);
        ConfigSnapshots.RestoreForRollback(paths.ConfigFile, paths.ConfigBackupDirectory, tx.FromVersion, tx.ToVersion);
        health.MarkBad(tx.ToVersion);
        var saved = store.Save(tx with { State = UpdateTxState.RollingBack, RollbackAttempts = tx.RollbackAttempts + 1, Reason = reason });

        var outcome = known.IsFolder
            ? StartRollbackTool(paths, log, saved)   // the tool replaces the installed folder, which this process cannot do to itself
            : RollbackService.Execute(known, log, ["--rolled-back"]);   // exits this process when it works
        if (outcome == RollbackOutcome.Requested)
        {
            return new(true, "Rolling back to the previous version...");
        }
        return SafeMode(paths, log, recovery, store, saved, "The rollback could not be started.");
    }

    private static RollbackOutcome StartRollbackTool(AppPaths paths, IDiagnosticLog log, UpdateTransaction tx)
    {
        try
        {
            var dir = Path.Combine(paths.GuardDirectory, "rollback-" + tx.Id);
            FileLinks.StageDirectory(AppContext.BaseDirectory, dir);
            Process.Start(new ProcessStartInfo(Path.Combine(dir, "dza-recover.exe"))
            {
                ArgumentList = { "--rollback-now" },
                UseShellExecute = false,
                CreateNoWindow = true,
            })?.Dispose();
            log.Warn("update", "Rollback tool started; this version will exit now.");
            return RollbackOutcome.Requested;
        }
        catch (Exception ex)
        {
            log.Error("update", "Could not start the rollback tool.", ex);
            return RollbackOutcome.Failed;
        }
    }

    /// <summary>Snapshots the running (healthy) version's folder as the rollback target. Null if this is not an installed build.</summary>
    public static KnownGoodStore.KnownGood? SnapshotRunningVersion(KnownGoodStore store, IDiagnosticLog log)
    {
        try
        {
            if (RollbackService.UpdateExePath() is null)
            {
                return null;   // portable / development build: nothing to roll back to
            }
            var good = store.PreserveFolder(AppContext.BaseDirectory.TrimEnd('\\', '/'), BuildInfo.Version, FileLinks.StageDirectory);
            log.Info("update", $"Rollback snapshot of {BuildInfo.Version} saved.");
            return good;
        }
        catch (Exception ex)
        {
            log.Warn("update", "Could not make a rollback snapshot.", ex);
            return null;
        }
    }

    private static StartupOutcome SafeMode(AppPaths paths, IDiagnosticLog log, Func<RecoveryCoordinator> recovery,
        UpdateTransactionStore store, UpdateTransaction? tx, string reason)
    {
        // Last resort: the desktop is Windows, our overlays stay off, and the user is told how to repair.
        log.Error("update", $"Entering safe mode: {reason}");
        recovery().RecoverIfNeeded(force: true);
        if (tx is not null && tx.State != UpdateTxState.RollbackFailed)
        {
            store.Save(tx with { State = UpdateTxState.RollbackFailed, Reason = reason });
        }
        return new(true,
            "This version could not start correctly and an automatic rollback was not possible, so DZA WinMac is running in safe mode: your Windows desktop is normal and no overlays are active. " +
            "Reinstall DZA WinMac from the latest Setup package to repair it.");
    }

    /// <summary>Marks the update permanent once the new version has run stably (or exited cleanly after running a while).</summary>
    public static void CommitIfPending(AppPaths paths, IDiagnosticLog log)
    {
        try
        {
            var store = new UpdateTransactionStore(paths.UpdateTransactionFile);
            var tx = store.Load();
            if (tx is null || tx.State != UpdateTxState.Applying ||
                !string.Equals(tx.ToVersion, BuildInfo.Version, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            SnapshotRunningVersion(new KnownGoodStore(paths.KnownGoodDirectory), log);   // this version is now the safety net
            store.Save(tx with { State = UpdateTxState.Committed });
            log.Info("update", $"Update to {BuildInfo.Version} committed.");
            CleanupGuard(paths);
        }
        catch (Exception ex)
        {
            log.Warn("update", "Could not commit the update.", ex);
        }
    }

    /// <summary>Starts the independent guard from a hard-linked copy of this version, so it survives the installer replacing us.</summary>
    public static void LaunchGuard(AppPaths paths, IDiagnosticLog log, UpdateTransaction tx)
    {
        try
        {
            var dir = Path.Combine(paths.GuardDirectory, tx.Id);
            var staged = FileLinks.StageDirectory(AppContext.BaseDirectory, dir);
            var exe = Path.Combine(dir, "dza-recover.exe");
            Process.Start(new ProcessStartInfo(exe)
            {
                ArgumentList = { "--guard-update" },
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            log.Info("update", $"Update guard started ({staged} files staged).");
        }
        catch (Exception ex)
        {
            // Layer A (the new version's own start-up check) still protects the update.
            log.Warn("update", "Could not start the independent update guard.", ex);
        }
    }

    public static void CleanupGuard(AppPaths paths)
    {
        try
        {
            if (Directory.Exists(paths.GuardDirectory))
            {
                foreach (var d in Directory.GetDirectories(paths.GuardDirectory))
                {
                    try
                    {
                        Directory.Delete(d, recursive: true);
                    }
                    catch (IOException)
                    {
                        // The guard may still be running from it; the next start retries.
                    }
                }
            }
        }
        catch (Exception)
        {
            // housekeeping only
        }
    }
}
