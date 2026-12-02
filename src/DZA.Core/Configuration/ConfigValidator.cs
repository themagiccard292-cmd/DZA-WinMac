using System.Text.RegularExpressions;
using DZA.Core.Input;

namespace DZA.Core.Configuration;

/// <summary>
/// Clamps and repairs configuration values so a hand-edited or corrupted file can never produce an
/// unusable or unsafe state. Invalid values fall back to safe defaults rather than failing the load.
/// </summary>
public static partial class ConfigValidator
{
    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex HexColor();

    public static (AppConfig Config, IReadOnlyList<string> Repairs) Sanitize(AppConfig input)
    {
        var repairs = new List<string>();
        var defaults = AppConfig.Default;

        var glass = input.Glass with
        {
            RefractionStrength = Clamp(input.Glass.RefractionStrength, 0, 2, "Glass.RefractionStrength", repairs),
            BlurStrength = Clamp(input.Glass.BlurStrength, 0, 2, "Glass.BlurStrength", repairs),
            Transparency = Clamp(input.Glass.Transparency, 0, 1.5, "Glass.Transparency", repairs),
            AnimationIntensity = Clamp(input.Glass.AnimationIntensity, 0, 2, "Glass.AnimationIntensity", repairs),
        };

        var appearance = input.Appearance;
        if (!HexColor().IsMatch(appearance.AccentColor ?? string.Empty))
        {
            repairs.Add("Appearance.AccentColor invalid; reset to default.");
            appearance = appearance with { AccentColor = defaults.Appearance.AccentColor };
        }

        var update = input.Update;
        var interval = Math.Clamp(update.CheckIntervalMinutes, 5, 24 * 60);
        if (interval != update.CheckIntervalMinutes)
        {
            repairs.Add("Update.CheckIntervalMinutes out of range; clamped.");
            update = update with { CheckIntervalMinutes = interval };
        }

        var shortcuts = input.Shortcuts with
        {
            Spotlight = Shortcut(input.Shortcuts.Spotlight, defaults.Shortcuts.Spotlight, "Spotlight", repairs),
            Launcher = Shortcut(input.Shortcuts.Launcher, defaults.Shortcuts.Launcher, "Launcher", repairs),
            MissionControl = Shortcut(input.Shortcuts.MissionControl, defaults.Shortcuts.MissionControl, "MissionControl", repairs),
            ShowDesktop = Shortcut(input.Shortcuts.ShowDesktop, defaults.Shortcuts.ShowDesktop, "ShowDesktop", repairs),
            ToggleEnvironment = Shortcut(input.Shortcuts.ToggleEnvironment, defaults.Shortcuts.ToggleEnvironment, "ToggleEnvironment", repairs),
            EmergencyRestore = Shortcut(input.Shortcuts.EmergencyRestore, defaults.Shortcuts.EmergencyRestore, "EmergencyRestore", repairs),
        };

        var general = input.General;
        if (string.IsNullOrWhiteSpace(general.Language) || general.Language.Length > 35)
        {
            repairs.Add("General.Language invalid; reset to default.");
            general = general with { Language = defaults.General.Language };
        }

        var result = input with
        {
            General = general,
            Appearance = appearance,
            Glass = glass,
            Update = update,
            Shortcuts = shortcuts,
            SchemaVersion = AppConfig.CurrentSchemaVersion,
        };
        return (result, repairs);
    }

    private static double Clamp(double value, double min, double max, string name, List<string> repairs)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            repairs.Add($"{name} was not a finite number; reset to 1.");
            return 1;
        }
        var clamped = Math.Clamp(value, min, max);
        if (clamped != value)
        {
            repairs.Add($"{name} out of range; clamped to {clamped}.");
        }
        return clamped;
    }

    private static string Shortcut(string? value, string fallback, string name, List<string> repairs)
    {
        if (KeyChord.TryParse(value, out var chord))
        {
            return chord.Format();
        }
        repairs.Add($"Shortcuts.{name} invalid; reset to {fallback}.");
        return fallback;
    }
}
