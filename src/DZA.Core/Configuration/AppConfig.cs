using System.Text.Json.Serialization;

namespace DZA.Core.Configuration;

public enum AppearanceMode { Auto, Light, Dark }

/// <summary>How the native Windows taskbar is handled while macOS mode is active.</summary>
public enum TaskbarMode
{
    /// <summary>Use the supported auto-hide setting (journalled and restored). Default.</summary>
    AutoHide,

    /// <summary>Never touch the taskbar; the Dock/menu bar simply sit above it.</summary>
    Compatibility,
}

/// <summary>
/// How the glass is rendered. MaximumFidelity samples the real desktop (excluded from screenshots/screen sharing),
/// Compatibility never reads desktop pixels and stays visible in captures, Performance is the lightest.
/// </summary>
public enum RenderingMode { MaximumFidelity, Compatibility, Performance }

public enum UpdateChannel { Stable, Beta, Developer }

public enum UpdateBehavior
{
    AutoDownloadAndInstall,
    AutoDownloadAskBeforeInstall,
    NotifyOnly,
}

public sealed record GeneralConfig
{
    /// <summary>Whether macOS mode was active when the app last ran (restored when RestoreState is true).</summary>
    public bool EnvironmentEnabled { get; init; }
    public bool RestoreState { get; init; } = true;
    public bool StartWithWindows { get; init; }
    public bool StartMinimized { get; init; }
    public string Language { get; init; } = "en-US";
}

public sealed record AppearanceConfig
{
    public AppearanceMode Mode { get; init; } = AppearanceMode.Auto;
    public string AccentColor { get; init; } = "#0A84FF";
    public bool ReducedMotion { get; init; }
}

public sealed record TaskbarConfig
{
    public TaskbarMode Mode { get; init; } = TaskbarMode.AutoHide;
}

public sealed record GlassConfig
{
    /// <summary>Default is Compatibility: no pixel capture, and the glass shows up in screenshots and screen shares.</summary>
    public RenderingMode Mode { get; init; } = RenderingMode.Compatibility;

    /// <summary>True when the effective settings read desktop pixels (needs Maximum Fidelity AND the user's consent).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool UsesDesktopSampling => Mode == RenderingMode.MaximumFidelity && DesktopSampling;

    /// <summary>
    /// Consent to desktop sampling in Maximum Fidelity mode. When false, glass never samples the real
    /// desktop whatever the mode. Default is OFF until the user opts in.
    /// </summary>
    public bool DesktopSampling { get; init; }

    /// <summary>User has seen and answered the one-time desktop sampling explanation.</summary>
    public bool DesktopSamplingPromptAnswered { get; init; }

    public double RefractionStrength { get; init; } = 1.0;
    public double BlurStrength { get; init; } = 1.0;
    public double Transparency { get; init; } = 1.0;
    public double AnimationIntensity { get; init; } = 1.0;
}

public sealed record ShortcutConfig
{
    // Alt+Space is the Windows window-menu shortcut in every app, so it is NOT the default.
    public string Spotlight { get; init; } = "Ctrl+Alt+Space";
    public string Launcher { get; init; } = "Ctrl+Alt+L";
    public string MissionControl { get; init; } = "Ctrl+Alt+Up";
    public string ShowDesktop { get; init; } = "Ctrl+Alt+D";
    public string ToggleEnvironment { get; init; } = "Ctrl+Alt+M";
    public string EmergencyRestore { get; init; } = "Ctrl+Alt+Shift+R";
}

public sealed record UpdateConfig
{
    public bool CheckAutomatically { get; init; } = true;
    public UpdateBehavior Behavior { get; init; } = UpdateBehavior.AutoDownloadAndInstall;
    public UpdateChannel Channel { get; init; } = UpdateChannel.Stable;
    public int CheckIntervalMinutes { get; init; } = 15;
}

public sealed record PerformanceConfig
{
    public bool BatterySaver { get; init; }
    public bool HardwareAcceleration { get; init; } = true;
}

/// <summary>Root of the versioned per-user configuration document.</summary>
public sealed record AppConfig
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public GeneralConfig General { get; init; } = new();
    public AppearanceConfig Appearance { get; init; } = new();
    public TaskbarConfig Taskbar { get; init; } = new();
    public GlassConfig Glass { get; init; } = new();
    public ShortcutConfig Shortcuts { get; init; } = new();
    public UpdateConfig Update { get; init; } = new();
    public PerformanceConfig Performance { get; init; } = new();

    [JsonIgnore]
    public static AppConfig Default => new();
}
