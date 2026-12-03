using Windows.Win32;
using Windows.Win32.Media.Audio;
using Windows.Win32.Media.Audio.Endpoints;
using Windows.Win32.System.Com;

namespace DZA.Platform.Win32.Shell;

/// <summary>
/// The default playback device's master volume and mute, through the documented Core Audio endpoint API (the same one the
/// Windows volume flyout uses). Call from the UI (STA) thread.
/// </summary>
public static unsafe class AudioEndpoint
{
    private static IAudioEndpointVolume* Open(out IMMDevice* device, out IMMDeviceEnumerator* enumerator)
    {
        device = null;
        enumerator = null;
        IMMDeviceEnumerator* e = null;
        var clsid = typeof(MMDeviceEnumerator).GUID;
        var iid = IMMDeviceEnumerator.IID_Guid;
        if (PInvoke.CoCreateInstance(&clsid, null, CLSCTX.CLSCTX_ALL, &iid, (void**)&e).Failed || e is null)
        {
            return null;
        }
        enumerator = e;
        try
        {
            IMMDevice* d = null;
            e->GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, &d);   // throws when there is no playback device
            if (d is null)
            {
                return null;
            }
            device = d;
            IAudioEndpointVolume* volume = null;
            var vid = IAudioEndpointVolume.IID_Guid;
            d->Activate(&vid, CLSCTX.CLSCTX_ALL, null, (void**)&volume);
            return volume;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    private static void Close(IAudioEndpointVolume* volume, IMMDevice* device, IMMDeviceEnumerator* enumerator)
    {
        if (volume is not null)
        {
            volume->Release();
        }
        if (device is not null)
        {
            device->Release();
        }
        if (enumerator is not null)
        {
            enumerator->Release();
        }
    }

    /// <summary>Master volume 0..1 and mute state, or null when there is no playback device.</summary>
    public static (float Volume, bool Muted)? Read()
    {
        var volume = Open(out var device, out var enumerator);
        try
        {
            if (volume is null)
            {
                return null;
            }
            float level = 0;
            Windows.Win32.Foundation.BOOL muted = default;
            volume->GetMasterVolumeLevelScalar(&level);
            volume->GetMute(&muted);
            return (level, muted);
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return null;
        }
        finally
        {
            Close(volume, device, enumerator);
        }
    }

    public static bool SetVolume(float level)
    {
        var volume = Open(out var device, out var enumerator);
        try
        {
            if (volume is null)
            {
                return false;
            }
            volume->SetMasterVolumeLevelScalar(Math.Clamp(level, 0f, 1f), null);
            return true;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return false;
        }
        finally
        {
            Close(volume, device, enumerator);
        }
    }

    public static bool SetMute(bool muted)
    {
        var volume = Open(out var device, out var enumerator);
        try
        {
            if (volume is null)
            {
                return false;
            }
            volume->SetMute(muted, null);
            return true;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return false;
        }
        finally
        {
            Close(volume, device, enumerator);
        }
    }
}
