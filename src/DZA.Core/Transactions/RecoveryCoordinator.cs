using DZA.Core.Logging;

namespace DZA.Core.Transactions;

/// <summary>Abstraction over "is the process that owns the journal still alive?" for testability.</summary>
public interface IProcessProbe
{
    bool IsAlive(int pid, DateTimeOffset expectedStartUtc);
}

/// <summary>
/// Decides whether pending journal entries are orphaned (their owner died) and restores them.
/// Used by startup checks, the watchdog and the standalone recovery executable.
/// </summary>
public sealed class RecoveryCoordinator(
    ChangeJournal journal, IEnumerable<IChangeRestorer> restorers, IProcessProbe probe, IDiagnosticLog log)
{
    private readonly IReadOnlyList<IChangeRestorer> _restorers = restorers.ToList();

    /// <summary>True when something is pending and the owning process is no longer running.</summary>
    public bool IsOrphaned()
    {
        journal.Reload();
        if (!journal.HasPending)
        {
            return false;
        }
        var doc = journal.Snapshot();
        if (doc.OwnerPid == Environment.ProcessId)
        {
            return false; // our own live state
        }
        return !probe.IsAlive(doc.OwnerPid, doc.OwnerStartUtc);
    }

    /// <summary>Restores orphaned changes. When <paramref name="force"/> is true the owner check is skipped (user-initiated).</summary>
    public RestoreReport RecoverIfNeeded(bool force = false)
    {
        journal.Reload();
        if (!journal.HasPending)
        {
            return RestoreReport.Empty;
        }
        if (!force && !IsOrphaned())
        {
            log.Info("recovery", "Pending changes belong to a running instance; not recovering.");
            return RestoreReport.Empty;
        }

        log.Warn("recovery", $"Restoring {journal.Pending.Count} pending change(s).");
        var report = journal.RestoreAll(_restorers);
        log.Info("recovery", report.AllRestored ? "All changes restored." : "Some changes could not be restored.");
        return report;
    }
}
