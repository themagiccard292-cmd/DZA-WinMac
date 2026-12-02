namespace DZA.Core.Transactions;

/// <summary>
/// Knows how to put one kind of system setting back, using only the originally recorded value.
/// Implementations must be stateless so the standalone recovery process can restore a change
/// that was applied by a different (possibly crashed) process.
/// </summary>
public interface IChangeRestorer
{
    /// <summary>Stable identifier persisted in the journal, e.g. "taskbar.autohide".</summary>
    string Kind { get; }

    /// <summary>
    /// Restores the value recorded by <see cref="IReversibleChange.Capture"/>. Returns true only if a
    /// read-back confirms the original value is in effect again.
    /// </summary>
    bool Restore(string originalSnapshot);
}

/// <summary>
/// One temporary change to Windows state, following the mandatory protocol:
/// read original, record it, apply, verify, and later restore the recorded value.
/// </summary>
public interface IReversibleChange : IChangeRestorer
{
    /// <summary>Reads the CURRENT value and returns it as an opaque snapshot string.</summary>
    string Capture();

    /// <summary>Applies the temporary change.</summary>
    void Apply();

    /// <summary>Reads back and confirms the change took effect.</summary>
    bool Verify();
}
