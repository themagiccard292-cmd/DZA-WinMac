using System.Text.Json;
using DZA.Core.Transactions;

namespace DZA.Core.Changes;

/// <summary>Reads and writes the Windows taskbar appbar state flags (ABS_AUTOHIDE / ABS_ALWAYSONTOP).</summary>
public interface ITaskbarStateAccessor
{
    int GetState();
    void SetState(int state);
}

/// <summary>
/// Temporarily turns on the taskbar's auto-hide option. Follows the journalled change protocol: the
/// user's ORIGINAL full state value (both flags) is recorded and later restored exactly, rather than
/// assuming a default. The taskbar is never closed, replaced or patched; this only flips the same
/// supported setting the user can change in Windows Settings.
/// </summary>
public sealed class TaskbarAutoHideChange(
    ITaskbarStateAccessor accessor, TimeSpan? settleTimeout = null, Action<TimeSpan>? sleep = null) : IReversibleChange
{
    public const string ChangeKind = "taskbar.autohide";
    public const int AutoHideFlag = 0x1;

    private static readonly TimeSpan DefaultSettle = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan PollStep = TimeSpan.FromMilliseconds(50);
    private readonly TimeSpan _settle = settleTimeout ?? DefaultSettle;
    private readonly Action<TimeSpan> _sleep = sleep ?? Thread.Sleep;

    public string Kind => ChangeKind;

    public string Capture() => JsonSerializer.Serialize(new Snapshot(accessor.GetState()));

    public void Apply() => accessor.SetState(accessor.GetState() | AutoHideFlag);

    public bool Verify() => WaitFor(s => (s & AutoHideFlag) != 0);

    public bool Restore(string originalSnapshot)
    {
        var original = JsonSerializer.Deserialize<Snapshot>(originalSnapshot)
            ?? throw new InvalidOperationException("Taskbar snapshot is unreadable.");
        accessor.SetState(original.State);
        return WaitFor(s => s == original.State);
    }

    // Explorer applies the new state asynchronously, so read-back is polled for a short bounded time.
    private bool WaitFor(Func<int, bool> predicate)
    {
        var waited = TimeSpan.Zero;
        while (true)
        {
            if (predicate(accessor.GetState()))
            {
                return true;
            }
            if (waited >= _settle)
            {
                return false;
            }
            _sleep(PollStep);
            waited += PollStep;
        }
    }

    private sealed record Snapshot(int State);
}
