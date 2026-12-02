using DZA.Core.Logging;

namespace DZA.Core.Lifecycle;

public enum ShellState
{
    /// <summary>Normal Windows. Nothing of ours is active.</summary>
    WindowsMode,
    Activating,
    Active,
    Deactivating,
}

public sealed record ActivationResult(
    bool Success, IReadOnlyList<string> EnabledComponents, IReadOnlyList<string> SkippedComponents,
    string? FailedComponent, string? Error);

/// <summary>
/// Orchestrates switching between Windows Mode and macOS-inspired Mode. Components are enabled in
/// order and disabled in reverse order so that, for example, the Dock is visible before the taskbar
/// hides and the taskbar is restored before the Dock disappears.
/// </summary>
public sealed class ShellController(IEnumerable<IShellComponent> components, IDiagnosticLog log) : IDisposable
{
    private readonly IReadOnlyList<IShellComponent> _components = components.ToList();
    private readonly List<IShellComponent> _enabled = [];
    private readonly SemaphoreSlim _gate = new(1, 1);

    public void Dispose() => _gate.Dispose();

    public ShellState State { get; private set; } = ShellState.WindowsMode;

    public IReadOnlyList<string> EnabledComponentNames => _enabled.Select(c => c.Name).ToList();

    public event Action<ShellState>? StateChanged;

    public async Task<ActivationResult> EnableAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (State == ShellState.Active)
            {
                return new ActivationResult(true, EnabledComponentNames, [], null, null);
            }

            SetState(ShellState.Activating);
            var skipped = new List<string>();

            foreach (var component in _components)
            {
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await component.EnableAsync(cancellationToken).ConfigureAwait(false);
                    _enabled.Add(component);
                    log.Info("shell", $"Enabled {component.Name}.");
                }
                catch (Exception ex)
                {
                    log.Error("shell", $"Component '{component.Name}' failed to enable.", ex);
                    await SafeDisableAsync(component).ConfigureAwait(false);

                    if (component.IsCritical || ex is OperationCanceledException)
                    {
                        await DisableEnabledInReverseAsync().ConfigureAwait(false);
                        SetState(ShellState.WindowsMode);
                        return new ActivationResult(false, [], skipped, component.Name, ex.Message);
                    }

                    skipped.Add(component.Name);
                }
            }

            SetState(ShellState.Active);
            return new ActivationResult(true, EnabledComponentNames, skipped, null, null);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DisableAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (State == ShellState.WindowsMode && _enabled.Count == 0)
            {
                return;
            }
            SetState(ShellState.Deactivating);
            await DisableEnabledInReverseAsync().ConfigureAwait(false);
            SetState(ShellState.WindowsMode);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task DisableEnabledInReverseAsync()
    {
        for (var i = _enabled.Count - 1; i >= 0; i--)
        {
            await SafeDisableAsync(_enabled[i]).ConfigureAwait(false);
        }
        _enabled.Clear();
    }

    private async Task SafeDisableAsync(IShellComponent component)
    {
        try
        {
            // Disable must complete even if the caller cancelled the enable.
            await component.DisableAsync(CancellationToken.None).ConfigureAwait(false);
            log.Info("shell", $"Disabled {component.Name}.");
        }
        catch (Exception ex)
        {
            log.Error("shell", $"Component '{component.Name}' failed to disable cleanly.", ex);
        }
    }

    private void SetState(ShellState state)
    {
        State = state;
        StateChanged?.Invoke(state);
    }
}
