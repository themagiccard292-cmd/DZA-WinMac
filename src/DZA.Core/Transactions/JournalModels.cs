namespace DZA.Core.Transactions;

public enum JournalEntryState
{
    /// <summary>Original value recorded; apply has NOT been attempted. Nothing to restore.</summary>
    Captured,

    /// <summary>Apply is about to run or is running. A crash here must be treated as applied.</summary>
    Applying,

    /// <summary>Applied and verified.</summary>
    Applied,

    /// <summary>Restored and read-back verified.</summary>
    Restored,

    /// <summary>Restore was attempted and could not be confirmed. Retried by recovery.</summary>
    RestoreFailed,
}

public sealed record JournalEntry
{
    public string Kind { get; init; } = string.Empty;
    public string Original { get; init; } = string.Empty;
    public JournalEntryState State { get; init; }
    public DateTimeOffset UpdatedUtc { get; init; }
    public string? Error { get; init; }

    public bool NeedsRestore => State is JournalEntryState.Applying or JournalEntryState.Applied
        or JournalEntryState.RestoreFailed;
}

public sealed record JournalDocument
{
    public int SchemaVersion { get; init; } = 1;
    public int OwnerPid { get; init; }
    public DateTimeOffset OwnerStartUtc { get; init; }
    public List<JournalEntry> Entries { get; init; } = [];
}

public sealed class ChangeFailedException(string kind, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public string Kind { get; } = kind;
}

public sealed record RestoreReport(IReadOnlyList<RestoreOutcome> Outcomes)
{
    public bool AllRestored => Outcomes.All(o => o.Restored);
    public static RestoreReport Empty { get; } = new([]);
}

public sealed record RestoreOutcome(string Kind, bool Restored, string? Detail);
