using Windows.Devices.Radios;

namespace DZA.Platform.Win32.Shell;

public enum RadioKind
{
    WiFi,
    Bluetooth,
}

/// <summary>Wi-Fi and Bluetooth radios through the documented Windows.Devices.Radios API (the same switches Windows' own quick settings use).</summary>
public static class SystemRadios
{
    /// <summary>On/off state, or null when this PC has no such radio (or access was not granted).</summary>
    public static async Task<bool?> GetAsync(RadioKind kind)
    {
        try
        {
            var radio = await FindAsync(kind).ConfigureAwait(false);
            return radio is null ? null : radio.State == RadioState.On;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Switches the radio. Returns false when Windows refuses (no radio, no permission).</summary>
    public static async Task<bool> SetAsync(RadioKind kind, bool on)
    {
        try
        {
            var radio = await FindAsync(kind).ConfigureAwait(false);
            if (radio is null)
            {
                return false;
            }
            return await radio.SetStateAsync(on ? RadioState.On : RadioState.Off) == RadioAccessStatus.Allowed;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static async Task<Radio?> FindAsync(RadioKind kind)
    {
        if (await Radio.RequestAccessAsync() != RadioAccessStatus.Allowed)
        {
            return null;
        }
        var want = kind == RadioKind.WiFi ? Windows.Devices.Radios.RadioKind.WiFi : Windows.Devices.Radios.RadioKind.Bluetooth;
        var radios = await Radio.GetRadiosAsync();
        return radios.FirstOrDefault(r => r.Kind == want);
    }
}
