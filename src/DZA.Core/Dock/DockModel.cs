using System.Text.Json;
using DZA.Core.IO;

namespace DZA.Core.Dock;

/// <summary>An application the user keeps in the Dock. <see cref="Target"/> is what gets launched (an .exe path or a URI such as ms-settings:).</summary>
public sealed record DockApp(string Id, string Name, string Target, string? IconPath = null)
{
    /// <summary>Stable identity: the normalised executable path, or the lower-cased URI.</summary>
    public static string MakeId(string target) => target.Trim().Trim('"').Replace('/', '\\').ToLowerInvariant();

    public static DockApp FromTarget(string name, string target, string? iconPath = null) => new(MakeId(target), name, target, iconPath);
}

/// <summary>A running application (one or more top-level windows of the same executable).</summary>
public sealed record RunningApp(string Id, string Name, string ExePath);

/// <summary>One tile in the Dock: a pinned app and/or a running app.</summary>
public sealed record DockEntry(DockApp App, bool Pinned, bool Running, bool Active);

/// <summary>Pure Dock list logic (no Windows calls): merging pinned and running apps, reordering, pinning.</summary>
public static class DockModel
{
    public const int MaxItems = 16;

    /// <summary>Pinned apps in the user's order, then running apps that are not pinned, in the order they were first seen.</summary>
    public static IReadOnlyList<DockEntry> Merge(IReadOnlyList<DockApp> pinned, IReadOnlyList<RunningApp> running, string? activeId)
    {
        var runningIds = new HashSet<string>(running.Select(r => r.Id), StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<DockEntry>();

        foreach (var app in pinned)
        {
            if (seen.Add(app.Id))
            {
                result.Add(new DockEntry(app, true, runningIds.Contains(app.Id), activeId is not null && string.Equals(app.Id, activeId, StringComparison.OrdinalIgnoreCase)));
            }
        }
        foreach (var r in running)
        {
            if (seen.Add(r.Id))
            {
                var app = new DockApp(r.Id, r.Name, r.ExePath, r.ExePath);
                result.Add(new DockEntry(app, false, true, activeId is not null && string.Equals(r.Id, activeId, StringComparison.OrdinalIgnoreCase)));
            }
        }
        return result.Count > MaxItems ? result.GetRange(0, MaxItems) : result;
    }

    /// <summary>Moves a pinned app to <paramref name="newIndex"/> (clamped to the pinned range). Unknown ids change nothing.</summary>
    public static List<DockApp> Reorder(IReadOnlyList<DockApp> pinned, string id, int newIndex)
    {
        var list = pinned.ToList();
        var from = list.FindIndex(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
        if (from < 0)
        {
            return list;
        }
        var app = list[from];
        list.RemoveAt(from);
        list.Insert(Math.Clamp(newIndex, 0, list.Count), app);
        return list;
    }

    public static List<DockApp> Pin(IReadOnlyList<DockApp> pinned, DockApp app)
    {
        var list = pinned.ToList();
        if (!list.Any(a => string.Equals(a.Id, app.Id, StringComparison.OrdinalIgnoreCase)))
        {
            list.Add(app);
        }
        return list;
    }

    public static List<DockApp> Unpin(IReadOnlyList<DockApp> pinned, string id) =>
        pinned.Where(a => !string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>The first-run Dock: well-known Windows apps that actually exist on this PC.</summary>
    public static List<DockApp> Defaults(Func<string, bool> exists, string windowsDirectory, string programFilesX86)
    {
        var list = new List<DockApp>();
        void Add(string name, string path, string? icon = null)
        {
            if (exists(icon ?? path))
            {
                list.Add(DockApp.FromTarget(name, path, icon));
            }
        }
        Add("File Explorer", Path.Combine(windowsDirectory, "explorer.exe"));
        Add("Microsoft Edge", Path.Combine(programFilesX86, "Microsoft", "Edge", "Application", "msedge.exe"));
        Add("Notepad", Path.Combine(windowsDirectory, "notepad.exe"));
        Add("Calculator", Path.Combine(windowsDirectory, "System32", "calc.exe"));
        Add("Settings", "ms-settings:", Path.Combine(windowsDirectory, "ImmersiveControlPanel", "SystemSettings.exe"));
        Add("Command Prompt", Path.Combine(windowsDirectory, "System32", "cmd.exe"));
        return list;
    }
}

/// <summary>Persists the pinned apps. A missing or damaged file means "use the defaults"; it never throws.</summary>
public sealed class DockStore(string path)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    private sealed record File(int Version, List<DockApp> Pinned);

    public List<DockApp>? Load()
    {
        try
        {
            if (!System.IO.File.Exists(path))
            {
                return null;
            }
            var file = JsonSerializer.Deserialize<File>(System.IO.File.ReadAllText(path));
            return file?.Pinned?.Where(a => !string.IsNullOrWhiteSpace(a.Target) && !string.IsNullOrWhiteSpace(a.Id)).ToList();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Save(IReadOnlyList<DockApp> pinned) =>
        AtomicFile.WriteAllText(path, JsonSerializer.Serialize(new File(1, [.. pinned]), Options));
}
