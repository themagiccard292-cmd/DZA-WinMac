using DZA.Core.Search;

namespace DZA.Platform.Win32.Shell;

/// <summary>
/// Builds the list of things Spotlight and the launcher can find: Start Menu shortcuts (the same list Windows' own Start menu
/// shows), running applications and the user's recent files (Windows' own Recent folder). Read-only; nothing is indexed to disk.
/// </summary>
public static class AppIndex
{
    private static readonly string[] Noise = ["uninstall", "readme", "documentation", "release notes", "license", "what's new", "help", "manual"];

    public static IReadOnlyList<Candidate> Build(bool includeRecentFiles = true)
    {
        var list = new List<Candidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in StartMenuRoots())
        {
            foreach (var file in SafeFiles(root, "*.lnk", recurse: true))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                if (Noise.Any(n => name.Contains(n, StringComparison.OrdinalIgnoreCase)) || !seen.Add(name))
                {
                    continue;
                }
                list.Add(new Candidate(ResultKind.Application, name, file, file));
            }
        }

        foreach (var app in WindowEnumerator.RunningApps())
        {
            if (seen.Add(app.Name))
            {
                list.Add(new Candidate(ResultKind.Application, app.Name, app.ExePath, app.ExePath));
            }
        }

        if (includeRecentFiles)
        {
            var recent = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
            foreach (var file in SafeFiles(recent, "*.lnk", recurse: false)
                         .OrderByDescending(f => SafeWriteTime(f)).Take(40))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                if (seen.Add("file:" + name))
                {
                    list.Add(new Candidate(ResultKind.File, name, file, file));
                }
            }
        }
        return list;
    }

    /// <summary>Applications only (for the launcher grid), sorted by name.</summary>
    public static IReadOnlyList<Candidate> Applications() =>
        [.. Build(includeRecentFiles: false).Where(c => c.Kind == ResultKind.Application).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)];

    private static IEnumerable<string> StartMenuRoots()
    {
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms));
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs));
    }

    private static List<string> SafeFiles(string root, string pattern, bool recurse)
    {
        try
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            {
                return [];
            }
            return Directory.EnumerateFiles(root, pattern, recurse ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static DateTime SafeWriteTime(string path)
    {
        try
        {
            return File.GetLastWriteTimeUtc(path);
        }
        catch (IOException)
        {
            return DateTime.MinValue;
        }
    }
}
