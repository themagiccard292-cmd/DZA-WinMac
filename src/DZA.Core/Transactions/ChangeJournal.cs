using System.Text.Json;
using System.Text.Json.Serialization;
using DZA.Core.IO;
using DZA.Core.Logging;

namespace DZA.Core.Transactions;

/// <summary>
/// Persistent record of every temporary Windows change this app has made. The journal file exists
/// only while something is pending: when every entry is restored the file is deleted. Every state
/// transition is flushed to disk BEFORE the corresponding system call so a crash at any instant
/// leaves enough information for the recovery process to restore the user's real previous value.
/// </summary>
public sealed class ChangeJournal
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path;
    private readonly IDiagnosticLog _log;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Lock _gate = new();
    private JournalDocument _doc;

    public ChangeJournal(string path, IDiagnosticLog log, Func<DateTimeOffset>? clock = null)
    {
        _path = path;
        _log = log;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _doc = LoadOrNew();
    }

    public string FilePath => _path;

    /// <summary>Entries that still need restoring, in the order they were applied.</summary>
    public IReadOnlyList<JournalEntry> Pending
    {
        get
        {
            lock (_gate)
            {
                return _doc.Entries.Where(e => e.NeedsRestore).ToList();
            }
        }
    }

    public bool HasPending => Pending.Count > 0;

    public JournalDocument Snapshot()
    {
        lock (_gate)
        {
            return _doc with { Entries = [.. _doc.Entries] };
        }
    }

    /// <summary>Re-reads the file (used by a separate process after the owner crashed).</summary>
    public void Reload()
    {
        lock (_gate)
        {
            _doc = LoadOrNew();
        }
    }

    /// <summary>
    /// Executes the full change protocol for one change. On any failure the change is immediately
    /// restored from the recorded original and <see cref="ChangeFailedException"/> is thrown.
    /// </summary>
    public void Apply(IReversibleChange change)
    {
        string original;
        try
        {
            original = change.Capture();   // 1. read the original value
        }
        catch (Exception ex)
        {
            throw new ChangeFailedException(change.Kind, $"Could not read the original value of '{change.Kind}'.", ex);
        }

        lock (_gate)
        {
            // Claim ownership for this process so another instance won't "recover" our live state.
            _doc = _doc with { OwnerPid = Environment.ProcessId, OwnerStartUtc = ProcessStartUtc() };
            Upsert(change.Kind, original, JournalEntryState.Applying);   // 2. record it durably BEFORE applying
        }

        try
        {
            change.Apply();                                              // 3. apply
            if (!change.Verify())                                        // 4. verify
            {
                throw new InvalidOperationException("Read-back did not match the requested change.");
            }
        }
        catch (Exception ex)
        {
            _log.Error("journal", $"Change '{change.Kind}' failed; rolling it back.", ex);
            var restored = TryRestoreOne(change, original);
            lock (_gate)
            {
                SetState(change.Kind, restored ? JournalEntryState.Restored : JournalEntryState.RestoreFailed,
                    ex.Message);
                CleanupIfClean();
            }
            throw new ChangeFailedException(change.Kind, $"Change '{change.Kind}' failed and was rolled back: {ex.Message}", ex);
        }

        lock (_gate)
        {
            SetState(change.Kind, JournalEntryState.Applied, null);
        }
        _log.Info("journal", $"Applied '{change.Kind}'.");
    }

    /// <summary>Restores one kind of change (5th protocol step). Returns true when verified restored.</summary>
    public bool Restore(IChangeRestorer restorer)
    {
        JournalEntry? entry;
        lock (_gate)
        {
            entry = _doc.Entries.LastOrDefault(e => e.Kind == restorer.Kind && e.NeedsRestore);
        }
        if (entry is null)
        {
            return true;
        }

        var ok = TryRestoreOne(restorer, entry.Original);
        lock (_gate)
        {
            SetState(restorer.Kind, ok ? JournalEntryState.Restored : JournalEntryState.RestoreFailed,
                ok ? null : "Restore could not be verified.");
            CleanupIfClean();
        }
        _log.Info("journal", ok ? $"Restored '{restorer.Kind}'." : $"Restore of '{restorer.Kind}' NOT verified.");
        return ok;
    }

    /// <summary>Restores everything pending in reverse order of application.</summary>
    public RestoreReport RestoreAll(IEnumerable<IChangeRestorer> restorers)
    {
        var map = restorers.ToDictionary(r => r.Kind);
        var outcomes = new List<RestoreOutcome>();
        foreach (var entry in Pending.Reverse())
        {
            if (!map.TryGetValue(entry.Kind, out var restorer))
            {
                // Unknown kind: we cannot restore it, and we must not pretend we did.
                _log.Error("journal", $"No restorer registered for '{entry.Kind}'.");
                outcomes.Add(new RestoreOutcome(entry.Kind, false, "No restorer is registered for this change."));
                continue;
            }
            var ok = Restore(restorer);
            outcomes.Add(new RestoreOutcome(entry.Kind, ok, ok ? null : "Restore could not be verified."));
        }
        return new RestoreReport(outcomes);
    }

    private bool TryRestoreOne(IChangeRestorer restorer, string original)
    {
        try
        {
            return restorer.Restore(original);
        }
        catch (Exception ex)
        {
            _log.Error("journal", $"Restore of '{restorer.Kind}' threw.", ex);
            return false;
        }
    }

    private void Upsert(string kind, string original, JournalEntryState state)
    {
        var entry = new JournalEntry
        {
            Kind = kind,
            Original = original,
            State = state,
            UpdatedUtc = _clock(),
        };

        // A kind that is still pending keeps its ORIGINAL first-recorded value. Re-applying must never
        // overwrite the user's true original with our own already-modified value.
        var existingIdx = _doc.Entries.FindLastIndex(e => e.Kind == kind && e.NeedsRestore);
        if (existingIdx >= 0)
        {
            var kept = _doc.Entries[existingIdx];
            _doc.Entries[existingIdx] = kept with { State = state, UpdatedUtc = entry.UpdatedUtc, Error = null };
        }
        else
        {
            _doc.Entries.Add(entry);
        }
        Persist();
    }

    private void SetState(string kind, JournalEntryState state, string? error)
    {
        var idx = _doc.Entries.FindLastIndex(e => e.Kind == kind);
        if (idx < 0)
        {
            return;
        }
        _doc.Entries[idx] = _doc.Entries[idx] with { State = state, UpdatedUtc = _clock(), Error = error };
        Persist();
    }

    private void CleanupIfClean()
    {
        if (_doc.Entries.Any(e => e.NeedsRestore))
        {
            return;
        }
        _doc.Entries.Clear();
        try
        {
            if (File.Exists(_path))
            {
                File.Delete(_path);
            }
        }
        catch (Exception ex)
        {
            _log.Warn("journal", "Could not delete the empty journal file.", ex);
        }
    }

    private void Persist() => AtomicFile.WriteAllText(_path, JsonSerializer.Serialize(_doc, Options));

    private JournalDocument LoadOrNew()
    {
        if (!File.Exists(_path))
        {
            return new JournalDocument();
        }
        try
        {
            return JsonSerializer.Deserialize<JournalDocument>(File.ReadAllText(_path), Options) ?? new JournalDocument();
        }
        catch (Exception ex)
        {
            // An unreadable journal must be preserved for diagnosis, never silently discarded.
            _log.Error("journal", "Journal file is unreadable; preserving it as .corrupt.", ex);
            try
            {
                File.Move(_path, _path + $".corrupt.{DateTime.UtcNow:yyyyMMddHHmmss}", overwrite: false);
            }
            catch
            {
                // best effort
            }
            return new JournalDocument();
        }
    }

    private static DateTimeOffset ProcessStartUtc()
    {
        try
        {
            return new DateTimeOffset(System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime());
        }
        catch
        {
            return DateTimeOffset.UtcNow;
        }
    }
}
