using DZA.Core.Logging;
using DZA.Core.Paths;
using DZA.Core.Transactions;
using DZA.Core.Update;
using DZA.Platform.Win32.Shell;
using DZA.Platform.Win32.Windowing;
using Velopack;

namespace DZA.Shell;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Velopack must run first: it handles install/update/uninstall hooks and exits when invoked by the installer.
        // Before an update or uninstall we undo anything we changed, so Windows is never left modified.
        // Test hook for the automated rollback test: only honoured when explicitly allowed by the test harness.
        var testHooks = Environment.GetEnvironmentVariable("DZA_ALLOW_TEST_HOOKS") == "1";
        Dialogs.Suppressed = testHooks;
        if (testHooks &&
            File.Exists(Path.Combine(AppContext.BaseDirectory, "fault-crash-on-start.txt")))
        {
            Environment.FailFast("Injected start-up crash (rollback test).");
        }

        // SetAutoApplyOnStartup(false): Velopack would otherwise silently re-apply any downloaded package at start-up, which
        // would roll a rolled-back installation FORWARD to the broken version again. Applying is always our explicit decision.
        VelopackApp.Build()
            .SetAutoApplyOnStartup(false)
            .OnBeforeUpdateFastCallback(_ => RestoreEverythingQuietly())
            .OnBeforeUninstallFastCallback(_ => RestoreEverythingQuietly())
            .Run();

        var paths = AppPaths.ForCurrentUser();
        paths.EnsureCreated();
        var log = new FileDiagnosticLog(paths.LogDirectory, "app");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            log.Error("crash", "Unhandled exception.", e.ExceptionObject as Exception);

        try
        {
            if (args.Contains("--selftest"))
            {
                var (path, failed) = SelfTest.Run(paths, log);
                File.WriteAllText(Path.Combine(paths.DiagnosticsDirectory, "selftest-last.path"), path);
                return failed ? 1 : 0;
            }
            if (args.Contains("--restore"))
            {
                RestoreEverythingQuietly();
                return 0;
            }

            using var single = new Mutex(true, @"Local\DZAWinMac.Singleton", out var created);
            if (!created)
            {
                return 0; // already running; the tray icon is the way in
            }

            // Anything a previous run left behind (crash, power loss) is undone before we do anything else.
            var journal = new ChangeJournal(paths.JournalFile, log);
            var recovery = new RecoveryCoordinator(journal, Win32Restorers.All(), new SystemProcessProbe(), log);
            if (recovery.IsOrphaned())
            {
                log.Warn("startup", "A previous session did not exit cleanly; restoring recorded Windows settings.");
                recovery.RecoverIfNeeded();
            }

            var health = new StartupHealthTracker(paths.HealthFile);
            var verdict = health.RecordStart(BuildInfo.Version);
            log.Info("startup", $"DZA WinMac {BuildInfo.Version} starting (verdict {verdict}, safe-mode flag {args.Contains("--safe-mode")}).");

            var smokeIndex = Array.IndexOf(args, "--smoke");
            var smokeDir = smokeIndex >= 0 && smokeIndex + 1 < args.Length ? args[smokeIndex + 1] : null;
            var outcome = UpdateLifecycle.EvaluateAtStartup(paths, log, health, () => recovery);
            using var app = new ShellApp(paths, log, args.Contains("--safe-mode") || outcome.SafeMode, verdict, smokeDir, outcome.Notice);
            return app.Run();
        }
        catch (Exception ex)
        {
            log.Error("crash", "Fatal startup error.", ex);
            Dialogs.Error("DZA WinMac", $"DZA WinMac could not start and has left Windows unchanged.\n\n{ex.Message}\n\nDetails: {paths.LogDirectory}");
            return 1;
        }
    }

    private static void RestoreEverythingQuietly()
    {
        try
        {
            var paths = AppPaths.ForCurrentUser();
            paths.EnsureCreated();
            var log = new FileDiagnosticLog(paths.LogDirectory, "app");
            var journal = new ChangeJournal(paths.JournalFile, log);
            new RecoveryCoordinator(journal, Win32Restorers.All(), new SystemProcessProbe(), log).RecoverIfNeeded(force: true);
        }
        catch (Exception)
        {
            // Hooks must never block an install, update or uninstall.
        }
    }
}
