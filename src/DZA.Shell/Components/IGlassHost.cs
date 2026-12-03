using DZA.Core.Logging;
using DZA.Glass;
using DZA.Platform.Win32.Display;
using DZA.Platform.Win32.Windowing;

namespace DZA.Shell.Components;

/// <summary>
/// What every glass surface (Spotlight, Control Center, launcher, ...) needs from the shell: the shared GPU device, the primary
/// monitor, the appearance, and a way to create a window that follows the same rendering plan (mode, capture exclusion) as the rest.
/// </summary>
public interface IGlassHost
{
    HostWindow Host { get; }
    GlassDevice? Device { get; }
    MonitorDescriptor? Monitor { get; }
    IDiagnosticLog Log { get; }
    bool IsDark { get; }
    bool IsActive { get; }

    GlassWindow CreateWindow(IGlassContent content, int x, int y, int width, int height, bool activatable);
    void DestroyWindow(GlassWindow window);

    /// <summary>Raised on the UI thread just before the GPU device is torn down; surfaces must release their GPU resources.</summary>
    event Action? Destroying;
}
