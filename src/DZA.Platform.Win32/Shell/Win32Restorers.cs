using DZA.Core.Changes;
using DZA.Core.Transactions;

namespace DZA.Platform.Win32.Shell;

/// <summary>
/// The single registry of restorers for every kind of change that can appear in the journal. The standalone
/// recovery executable and the main app both use this, so a change written by one can always be undone by the other.
/// </summary>
public static class Win32Restorers
{
    public static IReadOnlyList<IChangeRestorer> All() =>
    [
        new TaskbarAutoHideChange(new Win32TaskbarState()),
    ];
}
