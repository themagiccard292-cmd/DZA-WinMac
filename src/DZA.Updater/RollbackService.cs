using DZA.Core.Logging;
using DZA.Core.Update;
using Velopack;
using Velopack.Locators;

namespace DZA.Updater;

public enum RollbackOutcome
{
    /// <summary>The installer was asked to reinstall the known-good version; this process is about to be replaced.</summary>
    Requested,

    /// <summary>Rollback could not be started. The caller must stay in Windows mode (safe mode).</summary>
    Failed,
}

/// <summary>
/// Reinstalls the preserved known-good package through Velopack. The caller restores the Windows desktop first. This
/// class never throws: a failure is reported so the app can fall back to the safe Windows-only state.
/// </summary>
public static class RollbackService
{
    /// <summary>The package of the version that is running right now, as kept by the installer (null if not installed).</summary>
    public static string? FindInstalledPackage(string version)
    {
        try
        {
            if (!VelopackLocator.IsCurrentSet || VelopackLocator.Current.IsPortable)
            {
                return null;
            }
            var locator = VelopackLocator.Current;
            var packagesDir = locator.PackagesDir;
            if (string.IsNullOrEmpty(packagesDir))
            {
                return null;
            }
            var match = locator.GetLocalPackages()
                .Where(p => p.Type == VelopackAssetType.Full && string.Equals(p.Version.ToString(), version, StringComparison.OrdinalIgnoreCase))
                .Select(p => Path.Combine(packagesDir, p.FileName))
                .FirstOrDefault(File.Exists);
            return match;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static string? UpdateExePath()
    {
        try
        {
            return VelopackLocator.IsCurrentSet && !VelopackLocator.Current.IsPortable ? VelopackLocator.Current.UpdateExePath : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static RollbackOutcome Execute(KnownGoodStore.KnownGood known, IDiagnosticLog log, string[] restartArgs)
    {
        try
        {
            if (!VelopackLocator.IsCurrentSet || VelopackLocator.Current.IsPortable)
            {
                log.Error("rollback", "Not an installed build; cannot reinstall the previous version.");
                return RollbackOutcome.Failed;
            }
            var locator = VelopackLocator.Current;
            var packagesDir = locator.PackagesDir;
            if (string.IsNullOrEmpty(packagesDir))
            {
                log.Error("rollback", "The installer's packages folder is unknown.");
                return RollbackOutcome.Failed;
            }
            Directory.CreateDirectory(packagesDir);
            var target = Path.Combine(packagesDir, Path.GetFileName(known.FilePath));
            if (!File.Exists(target))
            {
                File.Copy(known.FilePath, target, overwrite: true);
            }

            var asset = VelopackAsset.FromNupkgNoChecksum(target);
            var manager = new UpdateManager(packagesDir, new UpdateOptions { AllowVersionDowngrade = true });
            log.Warn("rollback", $"Reinstalling known-good version {asset.Version}.");
            manager.ApplyUpdatesAndRestart(asset, restartArgs);   // exits this process on success
            return RollbackOutcome.Requested;
        }
        catch (Exception ex)
        {
            log.Error("rollback", "Could not start the rollback.", ex);
            return RollbackOutcome.Failed;
        }
    }
}
