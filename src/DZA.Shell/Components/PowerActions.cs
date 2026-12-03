using System.Diagnostics;
using DZA.Core.Logging;
using DZA.Platform.Win32.Windowing;
using DZA.Platform.Win32.Shell;

namespace DZA.Shell.Components;

/// <summary>The system actions of the logo menu. Every one is an explicit user choice; destructive ones ask first.</summary>
public static class PowerActions
{
    public static void Lock() => SessionActions.Lock();

    public static void Sleep() => Run("rundll32.exe", "powrprof.dll,SetSuspendState 0,1,0");

    public static void Restart(IDiagnosticLog log)
    {
        if (Dialogs.Confirm("Restart", "Restart this PC now? Unsaved work in other apps may be lost."))
        {
            log.Info("power", "User chose Restart from the menu bar.");
            Run("shutdown.exe", "/r /t 0");
        }
    }

    public static void ShutDown(IDiagnosticLog log)
    {
        if (Dialogs.Confirm("Shut Down", "Shut down this PC now? Unsaved work in other apps may be lost."))
        {
            log.Info("power", "User chose Shut Down from the menu bar.");
            Run("shutdown.exe", "/s /t 0");
        }
    }

    public static void LogOut(IDiagnosticLog log)
    {
        if (Dialogs.Confirm("Log Out", "Log out of Windows now? Unsaved work in other apps may be lost."))
        {
            log.Info("power", "User chose Log Out from the menu bar.");
            Run("shutdown.exe", "/l");
        }
    }

    private static void Run(string file, string args)
    {
        try
        {
            Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // Nothing to undo; the action simply did not start.
        }
    }
}
