using DZA.Core.Configuration;
using DZA.Core.Lifecycle;
using DZA.Core.Logging;
using DZA.Core.Transactions;

namespace DZA.Core.Changes;

/// <summary>
/// Hides the native taskbar via the journalled auto-hide change while macOS mode is active.
/// Non-critical: if hiding cannot be verified, the environment still works in compatibility mode.
/// </summary>
public sealed class TaskbarComponent(
    Func<TaskbarMode> mode, ChangeJournal journal, TaskbarAutoHideChange change, IDiagnosticLog log,
    Func<bool>? recoveryIsArmed = null) : IShellComponent
{
    public TaskbarComponent(
        TaskbarMode fixedMode, ChangeJournal journal, TaskbarAutoHideChange change, IDiagnosticLog log,
        Func<bool>? recoveryIsArmed = null)
        : this(() => fixedMode, journal, change, log, recoveryIsArmed)
    {
    }

    public string Name => "Taskbar";
    public bool IsCritical => false;

    public Task EnableAsync(CancellationToken cancellationToken)
    {
        if (mode() == TaskbarMode.Compatibility)
        {
            log.Info("taskbar", "Compatibility mode: the Windows taskbar is left untouched.");
            return Task.CompletedTask;
        }

        // Safety rule: never make a change we cannot guarantee to undo. If the independent recovery watchdog
        // is not running, refuse to hide the taskbar (the controller then continues in compatibility mode).
        if (recoveryIsArmed is not null && !recoveryIsArmed())
        {
            throw new InvalidOperationException("The recovery watchdog is not running; refusing to hide the taskbar.");
        }

        // ChangeFailedException propagates; the controller reports this component as skipped.
        journal.Apply(change);
        return Task.CompletedTask;
    }

    public Task DisableAsync(CancellationToken cancellationToken)
    {
        if (!journal.Restore(change))
        {
            throw new InvalidOperationException(
                "The taskbar state could not be confirmed restored. Run dza-recover.exe to retry.");
        }
        return Task.CompletedTask;
    }
}
