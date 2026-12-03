namespace DZA.Core.Search;

public enum ResultKind
{
    Application,
    File,
    Calculation,
    Web,
}

/// <param name="Title">Main line.</param>
/// <param name="Subtitle">Secondary line (kind or path).</param>
/// <param name="Target">What to open (exe/lnk path, file path, URL) or the text to copy for a calculation.</param>
public sealed record SearchResult(ResultKind Kind, string Title, string Subtitle, string Target, string? IconPath = null);

/// <summary>An item the user can find by name: an installed app (Start Menu entry), a running app or a recent file.</summary>
public sealed record Candidate(ResultKind Kind, string Name, string Target, string? IconPath = null);

/// <summary>Ranks candidates for a query. Pure logic (unit tested): prefix and word-start matches beat substring and fuzzy matches.</summary>
public static class SpotlightEngine
{
    public const int MaxResults = 8;

    public static IReadOnlyList<SearchResult> Search(string query, IReadOnlyList<Candidate> candidates, IReadOnlyCollection<string>? recentTargets = null)
    {
        var q = query.Trim();
        var results = new List<SearchResult>();
        if (q.Length == 0)
        {
            return results;
        }

        if (Calculator.TryEvaluate(q, out var value))
        {
            var text = Calculator.Format(value);
            results.Add(new SearchResult(ResultKind.Calculation, text, $"{q} =  (press Enter to copy)", text));
        }

        var scored = new List<(int Score, Candidate C)>();
        foreach (var c in candidates)
        {
            var score = Score(q, c.Name);
            if (score <= 0)
            {
                continue;
            }
            if (c.Kind == ResultKind.Application)
            {
                score += 25;   // applications outrank files with equally good names
            }
            if (recentTargets?.Contains(c.Target, StringComparer.OrdinalIgnoreCase) == true)
            {
                score += 15;
            }
            scored.Add((score, c));
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, c) in scored.OrderByDescending(x => x.Score).ThenBy(x => x.C.Name.Length).ThenBy(x => x.C.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (!seen.Add(c.Name + "|" + c.Kind))
            {
                continue;
            }
            results.Add(new SearchResult(c.Kind, c.Name, c.Kind == ResultKind.Application ? "Application" : c.Target, c.Target, c.IconPath ?? c.Target));
            if (results.Count >= MaxResults - 1)
            {
                break;
            }
        }

        results.Add(new SearchResult(ResultKind.Web, $"Search the web for “{q}”", "Opens your default browser",
            "https://www.bing.com/search?q=" + Uri.EscapeDataString(q)));
        return results.Take(MaxResults).ToList();
    }

    /// <summary>0 = no match; higher is better.</summary>
    public static int Score(string query, string name)
    {
        if (query.Length == 0 || name.Length == 0)
        {
            return 0;
        }
        if (string.Equals(name, query, StringComparison.OrdinalIgnoreCase))
        {
            return 1000;
        }
        if (name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
        {
            return 800 - Math.Min(name.Length, 100);
        }
        // Word-start match: every query token begins a word of the name ("vs code" -> "Visual Studio Code" works through initials below).
        var words = name.Split([' ', '-', '_', '.', '(', ')'], StringSplitOptions.RemoveEmptyEntries);
        var tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.All(t => words.Any(w => w.StartsWith(t, StringComparison.OrdinalIgnoreCase))))
        {
            return 600 - Math.Min(name.Length, 100);
        }
        var initials = new string(words.Select(w => w[0]).ToArray());
        if (initials.StartsWith(query.Replace(" ", string.Empty), StringComparison.OrdinalIgnoreCase) && query.Length >= 2)
        {
            return 500 - Math.Min(name.Length, 100);
        }
        if (name.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return 300 - Math.Min(name.Length, 100);
        }
        return IsSubsequence(query, name) && query.Length >= 3 ? 100 - Math.Min(name.Length, 90) : 0;
    }

    private static bool IsSubsequence(string needle, string hay)
    {
        var i = 0;
        foreach (var ch in hay)
        {
            if (i < needle.Length && char.ToLowerInvariant(ch) == char.ToLowerInvariant(needle[i]))
            {
                i++;
            }
        }
        return i == needle.Length;
    }
}
