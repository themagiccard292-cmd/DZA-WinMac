using System.Text.Json;
using DZA.Core.IO;

namespace DZA.Core.Update;

/// <summary>
/// Remembers signing keys that a Production-signed manifest declared revoked. Once revoked, a key is never trusted
/// again on this machine, even if an attacker replays an old manifest signed by it. Persisted so it survives restarts.
/// </summary>
public sealed class RevokedKeyStore(string path)
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public IReadOnlySet<string> Load()
    {
        try
        {
            return File.Exists(path)
                ? JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(path)) ?? []
                : new HashSet<string>();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new HashSet<string>();
        }
    }

    /// <summary>Adds ids (validated as 16 hex chars) and returns the full set.</summary>
    public IReadOnlySet<string> Add(IEnumerable<string> keyIds)
    {
        var set = new HashSet<string>(Load(), StringComparer.OrdinalIgnoreCase);
        foreach (var id in keyIds)
        {
            if (id.Length == 16 && id.All(Uri.IsHexDigit))
            {
                set.Add(id.ToLowerInvariant());
            }
        }
        AtomicFile.WriteAllText(path, JsonSerializer.Serialize(set.Order().ToList(), Options));
        return set;
    }
}
