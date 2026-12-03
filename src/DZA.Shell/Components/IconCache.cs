using System.Collections.Concurrent;
using DZA.Platform.Win32.Shell;

namespace DZA.Shell.Components;

/// <summary>Application icons (128 x 128 premultiplied BGRA) loaded from the Windows shell once and kept in memory only.</summary>
public sealed class IconCache
{
    private readonly ConcurrentDictionary<string, byte[]?> _icons = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> _loading = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _icons.Count;

    /// <summary>The icon if loaded (null when not yet loaded or when the shell has none).</summary>
    public bool TryGet(string path, out byte[]? icon) => _icons.TryGetValue(path, out icon);

    /// <summary>Starts loading in the background if needed; <paramref name="loaded"/> is invoked on a worker thread when ready.</summary>
    public void Request(string path, Action loaded)
    {
        if (_icons.ContainsKey(path) || !_loading.TryAdd(path, true))
        {
            return;
        }
        Task.Run(() =>
        {
            _icons[path] = IconExtractor.ExtractBest(Path.GetFileNameWithoutExtension(path), [path], 128);
            _loading.TryRemove(path, out _);
            loaded();
        });
    }
}
