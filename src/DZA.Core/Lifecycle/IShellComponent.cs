namespace DZA.Core.Lifecycle;

/// <summary>
/// An independently enable-able part of the macOS-style environment (Dock, menu bar, ...).
/// Implementations must be idempotent and must release every window, hook and shortcut in
/// <see cref="DisableAsync"/>.
/// </summary>
public interface IShellComponent
{
    string Name { get; }

    /// <summary>
    /// Critical components abort the whole activation (with full rollback) if they fail.
    /// Non-critical ones are skipped and reported as degraded.
    /// </summary>
    bool IsCritical { get; }

    Task EnableAsync(CancellationToken cancellationToken);

    Task DisableAsync(CancellationToken cancellationToken);
}
