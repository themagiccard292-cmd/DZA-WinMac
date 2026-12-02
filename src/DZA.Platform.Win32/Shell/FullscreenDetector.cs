using Windows.Win32;
using Windows.Win32.UI.Shell;

namespace DZA.Platform.Win32.Shell;

/// <summary>
/// Uses the documented SHQueryUserNotificationState to decide whether a full-screen game, video or
/// presentation owns the screen, in which case every overlay must hide and capture must stop.
/// </summary>
public static class FullscreenDetector
{
    public static bool IsFullscreenOrPresenting()
    {
        if (PInvoke.SHQueryUserNotificationState(out var state).Failed)
        {
            return false;
        }
        return state is QUERY_USER_NOTIFICATION_STATE.QUNS_BUSY
            or QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN
            or QUERY_USER_NOTIFICATION_STATE.QUNS_PRESENTATION_MODE;
    }

    public static string Describe() =>
        PInvoke.SHQueryUserNotificationState(out var state).Succeeded ? state.ToString() : "Unknown";
}
