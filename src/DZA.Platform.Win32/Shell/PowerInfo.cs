using Windows.Win32;
using Windows.Win32.System.Power;

namespace DZA.Platform.Win32.Shell;

public sealed record BatteryInfo(int Percent, bool PluggedIn, bool Charging);

public static class PowerInfo
{
    /// <summary>Battery state, or null on a machine without a battery (desktop PCs).</summary>
    public static BatteryInfo? Battery()
    {
        if (!PInvoke.GetSystemPowerStatus(out SYSTEM_POWER_STATUS s))
        {
            return null;
        }
        const byte NoBattery = 128;
        const byte Unknown = 255;
        if ((s.BatteryFlag & NoBattery) != 0 || s.BatteryFlag == Unknown || s.BatteryLifePercent > 100)
        {
            return null;
        }
        return new BatteryInfo(s.BatteryLifePercent, s.ACLineStatus == 1, (s.BatteryFlag & 8) != 0);
    }
}
