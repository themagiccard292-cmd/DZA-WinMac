using DZA.Core.Configuration;

namespace DZA.Core.Rendering;

public enum BackdropKind { OwnWallpaper, DesktopSample, ReducedTint }

public enum ShaderTier { Performance, Standard, Maximum }

/// <summary>
/// The single decision of how the glass is drawn, derived from the user's mode and consent. Pure and unit tested so
/// the privacy rules (never read desktop pixels without consent; never hide from captures unless sampling) cannot
/// silently regress.
/// </summary>
public sealed record RenderPlan(
    BackdropKind Backdrop, ShaderTier Tier, bool SampleDesktop, bool ExcludeFromCapture, int FrameRateCap, string Summary)
{
    public const int PerformanceFrameCap = 45;

    public static RenderPlan Resolve(GlassConfig glass, bool softwareRendering)
    {
        if (softwareRendering)
        {
            // No usable GPU: draw the cheapest possible glass whatever was asked for.
            return new RenderPlan(BackdropKind.ReducedTint, ShaderTier.Performance, false, false, PerformanceFrameCap,
                "Software rendering detected: using the lightweight tinted glass.");
        }

        switch (glass.Mode)
        {
            case RenderingMode.MaximumFidelity when glass.DesktopSampling:
                return new RenderPlan(BackdropKind.DesktopSample, ShaderTier.Maximum, true, true, 0,
                    "Maximum Fidelity: real-time desktop sampling. The dock is hidden from screenshots and screen sharing.");

            case RenderingMode.MaximumFidelity:
                // Consent not given: never read pixels. Behave like Compatibility, but say why.
                return new RenderPlan(BackdropKind.OwnWallpaper, ShaderTier.Maximum, false, false, 0,
                    "Maximum Fidelity needs your permission to sample the desktop; showing the Compatibility look until you allow it.");

            case RenderingMode.Performance:
                return new RenderPlan(BackdropKind.OwnWallpaper, ShaderTier.Performance, false, false, PerformanceFrameCap,
                    "Performance: simplified glass, capped animation rate, no desktop capture.");

            default:
                return new RenderPlan(BackdropKind.OwnWallpaper, ShaderTier.Standard, false, false, 0,
                    "Compatibility: no desktop capture; visible in screenshots and screen sharing.");
        }
    }
}
