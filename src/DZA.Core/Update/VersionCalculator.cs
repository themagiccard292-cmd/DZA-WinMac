using System.Text.RegularExpressions;
using DZA.Core.Configuration;

namespace DZA.Core.Update;

/// <summary>
/// Computes the next release version from Git tags and Conventional Commit messages so releases are
/// fully automatic. Pure function; the tool wrapper feeds it `git` output.
/// </summary>
public static partial class VersionCalculator
{
    [GeneratedRegex(@"^(?<type>[a-z]+)(\([^)]*\))?(?<bang>!)?:", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex ConventionalHeader();

    [GeneratedRegex(@"^BREAKING[ -]CHANGE:", RegexOptions.Multiline)]
    private static partial Regex BreakingFooter();

    /// <param name="tags">All tags in the repository (e.g. "v1.2.3", "v1.3.0-beta.2").</param>
    /// <param name="commitMessagesSinceLastStable">Full commit messages since the last STABLE tag.</param>
    public static SemanticVersion Next(
        IEnumerable<string> tags, IReadOnlyList<string> commitMessagesSinceLastStable, UpdateChannel channel)
    {
        var versions = tags
            .Select(t => t.StartsWith('v') ? t[1..] : t)
            .Select(t => SemanticVersion.TryParse(t, out var v) ? v : null)
            .Where(v => v is not null)
            .Select(v => v!)
            .ToList();

        var lastStable = versions.Where(v => !v.IsPreRelease).DefaultIfEmpty().Max();
        var target = lastStable is null
            ? SemanticVersion.Parse("0.1.0")
            : Bump(lastStable, commitMessagesSinceLastStable);

        if (channel == UpdateChannel.Stable)
        {
            return target;
        }

        var label = channel == UpdateChannel.Beta ? "beta" : "dev";
        var existing = versions
            .Where(v => v.IsPreRelease && v.Major == target.Major && v.Minor == target.Minor && v.Patch == target.Patch
                        && v.PreRelease.Count == 2 && v.PreRelease[0] == label && int.TryParse(v.PreRelease[1], out _))
            .Select(v => int.Parse(v.PreRelease[1]))
            .DefaultIfEmpty(0)
            .Max();
        return SemanticVersion.Parse($"{target.Major}.{target.Minor}.{target.Patch}-{label}.{existing + 1}");
    }

    private static SemanticVersion Bump(SemanticVersion last, IReadOnlyList<string> messages)
    {
        var breaking = false;
        var feature = false;
        foreach (var message in messages)
        {
            var header = ConventionalHeader().Match(message);
            if (header.Success)
            {
                if (header.Groups["bang"].Success) breaking = true;
                if (header.Groups["type"].Value.Equals("feat", StringComparison.OrdinalIgnoreCase)) feature = true;
            }
            if (BreakingFooter().IsMatch(message)) breaking = true;
        }

        // Pre-1.0: breaking changes bump minor, features bump patch (SemVer §4 allows this).
        if (last.Major == 0)
        {
            return breaking || feature
                ? SemanticVersion.Parse($"0.{last.Minor + 1}.0")
                : SemanticVersion.Parse($"0.{last.Minor}.{last.Patch + 1}");
        }
        if (breaking) return SemanticVersion.Parse($"{last.Major + 1}.0.0");
        if (feature) return SemanticVersion.Parse($"{last.Major}.{last.Minor + 1}.0");
        return SemanticVersion.Parse($"{last.Major}.{last.Minor}.{last.Patch + 1}");
    }
}
