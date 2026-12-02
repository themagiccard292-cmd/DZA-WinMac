using System.Text.Json;
using DZA.Core.IO;

namespace DZA.Core.Update;

public sealed record StartupHealthState
{
    public string Version { get; init; } = string.Empty;

    /// <summary>Consecutive launches of this version that never reached "healthy".</summary>
    public int UnhealthyStarts { get; init; }

    public bool LastStartHealthy { get; init; } = true;
    public DateTimeOffset LastStartUtc { get; init; }
    public List<string> BadVersions { get; init; } = [];
}

public enum StartupVerdict
{
    Normal,

    /// <summary>Repeated failed starts: do NOT activate the environment; offer safe mode and recovery.</summary>
    CrashLoop,
}

/// <summary>
/// Detects crash loops after an update. A launch is recorded as unhealthy at start and only marked healthy once the
/// app has run stably for a while. After <see cref="CrashLoopThreshold"/> unhealthy starts of the same version the
/// environment must stay in Windows mode.
/// </summary>
public sealed class StartupHealthTracker(string path, Func<DateTimeOffset>? clock = null)
{
    public const int CrashLoopThreshold = 3;
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public StartupVerdict RecordStart(string version)
    {
        var state = Load();
        var sameVersion = string.Equals(state.Version, version, StringComparison.Ordinal);
        var unhealthy = sameVersion && !state.LastStartHealthy ? state.UnhealthyStarts + 1 : 0;

        // A start whose predecessor never became healthy counts as a failure of that predecessor.
        var next = state with
        {
            Version = version,
            UnhealthyStarts = unhealthy,
            LastStartHealthy = false,
            LastStartUtc = _clock(),
        };
        Save(next);

        if (unhealthy >= CrashLoopThreshold)
        {
            if (!next.BadVersions.Contains(version))
            {
                Save(next with { BadVersions = [.. next.BadVersions, version] });
            }
            return StartupVerdict.CrashLoop;
        }
        return StartupVerdict.Normal;
    }

    /// <summary>Call once the app has been running stably (e.g. 60 s after a successful start).</summary>
    public void MarkHealthy()
    {
        var state = Load();
        Save(state with { LastStartHealthy = true, UnhealthyStarts = 0 });
    }

    /// <summary>User chose to retry after a crash loop (or a newer version arrived): clear the counter.</summary>
    public void Reset()
    {
        var state = Load();
        Save(state with { UnhealthyStarts = 0, LastStartHealthy = true });
    }

    /// <summary>Remembers a version that had to be rolled back so it is not offered again automatically.</summary>
    public void MarkBad(string version)
    {
        var state = Load();
        if (!state.BadVersions.Contains(version))
        {
            Save(state with { BadVersions = [.. state.BadVersions, version] });
        }
    }

    public bool IsKnownBad(string version) => Load().BadVersions.Contains(version);

    public StartupHealthState Load()
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<StartupHealthState>(File.ReadAllText(path)) ?? new StartupHealthState()
                : new StartupHealthState();
        }
        catch
        {
            return new StartupHealthState();
        }
    }

    private void Save(StartupHealthState state) => AtomicFile.WriteAllText(path, JsonSerializer.Serialize(state, Options));
}
