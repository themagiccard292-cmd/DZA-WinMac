using System.Text;
using System.Security.Cryptography;
using System.Text.Json;
using DZA.Core.IO;

namespace DZA.Core.Update;

public enum UpdateTxState
{
    /// <summary>Update downloaded and a rollback copy of the current version preserved; not yet applied.</summary>
    Staged,

    /// <summary>The installer was asked to apply the update. The new version has not yet proven itself healthy.</summary>
    Applying,

    /// <summary>The new version ran stably; this update is permanent and its package is the new known-good.</summary>
    Committed,

    /// <summary>A rollback to the known-good package has been requested.</summary>
    RollingBack,

    /// <summary>The previous version is running again.</summary>
    RolledBack,

    /// <summary>Rollback could not be completed. The desktop stays in Windows mode (safe mode) and the user is told.</summary>
    RollbackFailed,
}

public sealed record UpdateTransaction
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string FromVersion { get; init; } = string.Empty;
    public string ToVersion { get; init; } = string.Empty;
    public UpdateTxState State { get; init; } = UpdateTxState.Staged;
    public DateTimeOffset CreatedUtc { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedUtc { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>File name (inside the known-good folder) of the preserved package of <see cref="FromVersion"/>.</summary>
    public string KnownGoodFile { get; init; } = string.Empty;
    public string KnownGoodSha256 { get; init; } = string.Empty;

    /// <summary>Full path of the installer's Update.exe, recorded so an independent guard can drive the rollback.</summary>
    public string UpdateExePath { get; init; } = string.Empty;
    public int RollbackAttempts { get; init; }
    public string? Reason { get; init; }
}

/// <summary>Atomic, corruption-tolerant persistence of the single in-flight update transaction.</summary>
public sealed class UpdateTransactionStore(string path)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public string FilePath => path;

    public UpdateTransaction? Load()
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<UpdateTransaction>(File.ReadAllText(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public UpdateTransaction Save(UpdateTransaction tx)
    {
        var updated = tx with { UpdatedUtc = DateTimeOffset.UtcNow };
        AtomicFile.WriteAllText(path, JsonSerializer.Serialize(updated, Options));
        return updated;
    }

    public void Clear()
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // best effort
        }
    }
}

public enum RollbackAction
{
    None,

    /// <summary>Restore the Windows desktop, then reinstall the known-good version.</summary>
    RollBack,

    /// <summary>Rollback is impossible or exhausted: stay in Windows mode, overlays disabled, tell the user.</summary>
    EnterSafeMode,

    /// <summary>The known-good version is running again: record it and move on.</summary>
    MarkRolledBack,

    /// <summary>The update never actually took effect; drop the stale transaction.</summary>
    ClearStale,
}

public sealed record RollbackDecision(RollbackAction Action, string Reason);

/// <summary>Pure decision logic for update rollback, kept free of I/O so every branch is unit tested.</summary>
public static class RollbackPolicy
{
    public const int MaxUnhealthyStarts = 2;
    public const int MaxRollbackAttempts = 2;
    public static readonly TimeSpan HealthyWithin = TimeSpan.FromMinutes(15);

    public static RollbackDecision Decide(
        UpdateTransaction? tx, string runningVersion, int unhealthyStartsOfRunningVersion, DateTimeOffset now,
        bool knownGoodAvailable)
    {
        if (tx is null || tx.State is UpdateTxState.Committed or UpdateTxState.RolledBack)
        {
            return new(RollbackAction.None, "No update is pending verification.");
        }
        if (tx.State == UpdateTxState.RollbackFailed)
        {
            return new(RollbackAction.EnterSafeMode, "An earlier rollback failed; staying in Windows mode.");
        }

        var runningIsNew = string.Equals(runningVersion, tx.ToVersion, StringComparison.OrdinalIgnoreCase);
        var runningIsOld = string.Equals(runningVersion, tx.FromVersion, StringComparison.OrdinalIgnoreCase);

        if (tx.State == UpdateTxState.RollingBack)
        {
            if (runningIsOld)
            {
                return new(RollbackAction.MarkRolledBack, "The previous version is running again.");
            }
            return tx.RollbackAttempts >= MaxRollbackAttempts || !knownGoodAvailable
                ? new(RollbackAction.EnterSafeMode, "Rollback did not take effect and cannot be retried.")
                : new(RollbackAction.RollBack, "Retrying rollback.");
        }

        // Staged / Applying
        if (runningIsOld)
        {
            return new(RollbackAction.ClearStale, "The update was not installed; the original version is still running.");
        }
        if (!runningIsNew)
        {
            return new(RollbackAction.ClearStale, "Running version is unrelated to the pending update.");
        }

        var unhealthy = unhealthyStartsOfRunningVersion >= MaxUnhealthyStarts;
        var overdue = now - tx.UpdatedUtc > HealthyWithin;
        if (!unhealthy && !overdue)
        {
            return new(RollbackAction.None, "The new version is still proving itself.");
        }

        var why = unhealthy ? "The updated version failed to start cleanly." : "The updated version did not become healthy in time.";
        return knownGoodAvailable
            ? new(RollbackAction.RollBack, why)
            : new(RollbackAction.EnterSafeMode, why + " No verified previous version is available.");
    }
}

/// <summary>Preserves the last verified-working package so a broken update can be undone, even offline.</summary>
public sealed class KnownGoodStore(string directory)
{
    /// <summary>The main assembly whose content hash anchors a folder snapshot.</summary>
    public const string AnchorFile = "DZAWinMac.dll";

    private sealed record Record(string Version, string FileName, string Sha256, DateTimeOffset PreservedUtc, string Kind = "package");

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    private string IndexPath => Path.Combine(directory, "known-good.json");

    /// <summary>
    /// A way back to a verified-good version. <see cref="IsFolder"/> = a snapshot of the installed app folder (hard-linked,
    /// so it costs no extra disk space and survives the installer replacing the live folder); otherwise a Velopack package.
    /// </summary>
    public sealed record KnownGood(string Version, string FilePath, string Sha256, bool IsFolder = false);

    public KnownGood Preserve(string packagePath, string version)
    {
        Directory.CreateDirectory(directory);
        var name = Path.GetFileName(packagePath);
        var dest = Path.Combine(directory, name);
        if (!string.Equals(Path.GetFullPath(packagePath), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(packagePath, dest + ".tmp", overwrite: true);
            File.Move(dest + ".tmp", dest, overwrite: true);
        }
        var hash = HashFile(dest);
        AtomicFile.WriteAllText(IndexPath, JsonSerializer.Serialize(new Record(version, name, hash, DateTimeOffset.UtcNow), Options));
        PruneExcept(name);
        return new KnownGood(version, dest, hash);
    }

    /// <summary>
    /// Snapshots the installed app folder of a version that has proven itself healthy. <paramref name="stage"/> links or copies
    /// <c>source -> target</c> (hard links on Windows). Only the newest snapshot is kept.
    /// </summary>
    public KnownGood PreserveFolder(string sourceDirectory, string version, Func<string, string, int> stage)
    {
        Directory.CreateDirectory(directory);
        var name = "app-" + SanitizeVersion(version);
        var dest = Path.Combine(directory, name);
        if (Directory.Exists(dest))
        {
            Directory.Delete(dest, recursive: true);
        }
        stage(sourceDirectory, dest);
        var digest = FolderDigest(dest);
        AtomicFile.WriteAllText(IndexPath, JsonSerializer.Serialize(new Record(version, name, digest, DateTimeOffset.UtcNow, "folder"), Options));
        PruneExcept(name);
        return new KnownGood(version, dest, digest, IsFolder: true);
    }

    /// <summary>Returns the preserved version only if it still exists and still matches what was recorded.</summary>
    public KnownGood? TryGet()
    {
        try
        {
            if (!File.Exists(IndexPath))
            {
                return null;
            }
            var rec = JsonSerializer.Deserialize<Record>(File.ReadAllText(IndexPath));
            if (rec is null || rec.FileName != Path.GetFileName(rec.FileName))
            {
                return null;
            }
            var path = Path.Combine(directory, rec.FileName);
            if (string.Equals(rec.Kind, "folder", StringComparison.Ordinal))
            {
                return Directory.Exists(path) && string.Equals(FolderDigest(path), rec.Sha256, StringComparison.OrdinalIgnoreCase)
                    ? new KnownGood(rec.Version, path, rec.Sha256, IsFolder: true)
                    : null;
            }
            return File.Exists(path) && string.Equals(HashFile(path), rec.Sha256, StringComparison.OrdinalIgnoreCase)
                ? new KnownGood(rec.Version, path, rec.Sha256)
                : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Digest of a folder snapshot: every file's relative path and size (detects missing or truncated files) plus the full
    /// content hash of the main assembly. Cheap enough to check at every start-up.
    /// </summary>
    public static string FolderDigest(string folder)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                     .Select(f => (Rel: Path.GetRelativePath(folder, f).Replace('\\', '/'), Full: f))
                     .OrderBy(f => f.Rel, StringComparer.Ordinal))
        {
            sha.AppendData(Encoding.UTF8.GetBytes($"{file.Rel}|{new FileInfo(file.Full).Length}\n"));
        }
        var anchor = Path.Combine(folder, AnchorFile);
        if (File.Exists(anchor))
        {
            sha.AppendData(SHA256.HashData(File.ReadAllBytes(anchor)));
        }
        return Convert.ToHexString(sha.GetHashAndReset());
    }

    private void PruneExcept(string keepName)
    {
        foreach (var other in Directory.GetFileSystemEntries(directory))
        {
            var n = Path.GetFileName(other);
            if (string.Equals(n, keepName, StringComparison.OrdinalIgnoreCase) || n == "known-good.json")
            {
                continue;
            }
            try
            {
                if (Directory.Exists(other))
                {
                    Directory.Delete(other, recursive: true);
                }
                else if (n.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(other);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // best effort; the index decides which copy counts
            }
        }
    }

    private static string SanitizeVersion(string v) => new(v.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' ? c : '_').ToArray());

    private static string HashFile(string file)
    {
        using var fs = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(fs));
    }
}

/// <summary>Keeps the user's settings compatible across an update and its rollback.</summary>
public static class ConfigSnapshots
{
    public static string SnapshotPath(string backupDirectory, string version) =>
        Path.Combine(backupDirectory, $"pre-update-{Sanitize(version)}.json");

    /// <summary>Copies the current settings aside before an update, so a rollback can restore what the old version understands.</summary>
    public static bool Take(string configFile, string backupDirectory, string fromVersion)
    {
        if (!File.Exists(configFile))
        {
            return false;
        }
        Directory.CreateDirectory(backupDirectory);
        File.Copy(configFile, SnapshotPath(backupDirectory, fromVersion), overwrite: true);
        return true;
    }

    /// <summary>
    /// After a rollback: puts the pre-update settings back (the newer version may have migrated them to a schema the old
    /// version cannot read) and keeps the newer file aside, so nothing is lost.
    /// </summary>
    public static bool RestoreForRollback(string configFile, string backupDirectory, string fromVersion, string failedVersion)
    {
        var snapshot = SnapshotPath(backupDirectory, fromVersion);
        if (!File.Exists(snapshot))
        {
            return false;
        }
        if (File.Exists(configFile))
        {
            File.Copy(configFile, Path.Combine(backupDirectory, $"from-failed-{Sanitize(failedVersion)}.json"), overwrite: true);
        }
        File.Copy(snapshot, configFile, overwrite: true);
        return true;
    }

    private static string Sanitize(string v) => new(v.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' ? c : '_').ToArray());
}

public enum GuardAction { Wait, Exit, RollBack }

/// <summary>
/// Decisions of the independent guard process that outlives the old version during an update. It exists for the failure
/// the new version cannot handle itself: crashing before any of our managed code runs.
/// </summary>
public static class GuardPolicy
{
    public static readonly TimeSpan Deadline = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan CrashGrace = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan NeverAppliedAfter = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan RollbackStuckAfter = TimeSpan.FromMinutes(5);

    public static GuardAction Decide(UpdateTransaction? tx, DateTimeOffset now, bool installedAppRunning, TimeSpan? crashGrace = null)
    {
        if (tx is null)
        {
            return GuardAction.Exit;
        }
        var age = now - tx.UpdatedUtc;
        switch (tx.State)
        {
            case UpdateTxState.Committed or UpdateTxState.RolledBack or UpdateTxState.RollbackFailed:
                return GuardAction.Exit;

            case UpdateTxState.Staged:
                return age > NeverAppliedAfter ? GuardAction.Exit : GuardAction.Wait;

            case UpdateTxState.RollingBack:
                return age > RollbackStuckAfter ? GuardAction.RollBack : GuardAction.Wait;

            default: // Applying
                if (age > Deadline)
                {
                    return GuardAction.RollBack;
                }
                // Not running and never committed shortly after the apply = it crashed (a clean exit commits first).
                return age > (crashGrace ?? CrashGrace) && !installedAppRunning ? GuardAction.RollBack : GuardAction.Wait;
        }
    }
}
