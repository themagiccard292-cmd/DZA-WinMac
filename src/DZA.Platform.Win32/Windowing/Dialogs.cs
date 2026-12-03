using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace DZA.Platform.Win32.Windowing;

/// <summary>Minimal native message boxes (consent prompts, fatal errors) with no UI framework dependency.</summary>
public static class Dialogs
{
    /// <summary>Automated tests only: never block on a message box.</summary>
    public static bool Suppressed { get; set; }

    public static bool Confirm(string title, string message) =>
        Show(title, message, MESSAGEBOX_STYLE.MB_YESNO | MESSAGEBOX_STYLE.MB_ICONQUESTION | MESSAGEBOX_STYLE.MB_SETFOREGROUND) == MESSAGEBOX_RESULT.IDYES;

    public static void Info(string title, string message) =>
        Show(title, message, MESSAGEBOX_STYLE.MB_OK | MESSAGEBOX_STYLE.MB_ICONINFORMATION | MESSAGEBOX_STYLE.MB_SETFOREGROUND);

    public static void Error(string title, string message) =>
        Show(title, message, MESSAGEBOX_STYLE.MB_OK | MESSAGEBOX_STYLE.MB_ICONERROR | MESSAGEBOX_STYLE.MB_SETFOREGROUND);

    private static MESSAGEBOX_RESULT Show(string title, string message, MESSAGEBOX_STYLE style) =>
        Suppressed ? MESSAGEBOX_RESULT.IDNO : PInvoke.MessageBox(HWND.Null, message, title, style);
}
