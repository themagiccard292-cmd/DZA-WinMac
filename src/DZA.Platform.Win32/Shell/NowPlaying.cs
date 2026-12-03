using Windows.Media.Control;

namespace DZA.Platform.Win32.Shell;

public sealed record MediaInfo(string Title, string Artist, string Source, bool Playing);

/// <summary>What is playing, from the same system media session Windows' own media overlay uses (documented WinRT API).</summary>
public static class NowPlaying
{
    public static async Task<MediaInfo?> GetAsync()
    {
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = manager.GetCurrentSession();
            if (session is null)
            {
                return null;
            }
            var props = await session.TryGetMediaPropertiesAsync();
            var playback = session.GetPlaybackInfo();
            if (string.IsNullOrWhiteSpace(props.Title))
            {
                return null;
            }
            return new MediaInfo(props.Title, props.Artist, session.SourceAppUserModelId,
                playback.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public static Task TogglePlayPauseAsync() => ControlAsync(s => s.TryTogglePlayPauseAsync().AsTask());
    public static Task NextAsync() => ControlAsync(s => s.TrySkipNextAsync().AsTask());
    public static Task PreviousAsync() => ControlAsync(s => s.TrySkipPreviousAsync().AsTask());

    private static async Task ControlAsync(Func<GlobalSystemMediaTransportControlsSession, Task> action)
    {
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = manager.GetCurrentSession();
            if (session is not null)
            {
                await action(session).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            // No media session; nothing to control.
        }
    }
}
