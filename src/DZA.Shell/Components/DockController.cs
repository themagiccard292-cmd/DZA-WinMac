using System.Diagnostics;
using DZA.Core.Dock;
using DZA.Core.Logging;
using DZA.Glass;
using DZA.Platform.Win32.Shell;
using DZA.Platform.Win32.Windowing;

namespace DZA.Shell.Components;

/// <summary>
/// Keeps the Dock's contents true: pinned apps (persisted), running apps and the active app (polled and on foreground
/// change), real icons (loaded in the background into the GPU atlas), launching, activation, quitting and reordering.
/// Underlying applications are only ever asked politely (activate window, WM_CLOSE, normal process start).
/// </summary>
public sealed class DockController : IDisposable
{
    private readonly HostWindow _host;
    private readonly DockContent _content;
    private readonly IconAtlas _atlas;
    private readonly DockStore _store;
    private readonly IDiagnosticLog _log;
    private readonly Action<int> _countChanged;
    private readonly Dictionary<string, int> _slots = [];
    private readonly HashSet<int> _loaded = [];
    private readonly HashSet<string> _failedIcons = [];
    private readonly Timer _timer;
    private List<DockApp> _pinned = [];
    private IReadOnlyList<DockEntry> _entries = [];
    private int _refreshing;
    private volatile bool _disposed;

    public DockController(HostWindow host, DockContent content, IconAtlas atlas, DockStore store, IDiagnosticLog log, Action<int> countChanged)
    {
        _host = host;
        _content = content;
        _atlas = atlas;
        _store = store;
        _log = log;
        _countChanged = countChanged;

        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        _pinned = _store.Load() ?? DockModel.Defaults(File.Exists, windows, pf86);
        _content.Activated += i => Do(() => OnActivated(i));
        _content.ContextMenuRequested += i => _host.Post(() => ShowMenu(i));
        _content.Reordered += (id, index) => Do(() => OnReordered(id, index));
        _timer = new Timer(_ => RequestRefresh(), null, TimeSpan.Zero, TimeSpan.FromSeconds(2));
    }

    /// <summary>Entries currently shown (UI thread).</summary>
    public int EntryCount => _entries.Count;

    /// <summary>Entries whose icon has been uploaded.</summary>
    public int IconsLoaded
    {
        get
        {
            lock (_loaded)
            {
                return _loaded.Count;
            }
        }
    }

    public int RunningCount => _entries.Count(e => e.Running);

    /// <summary>Polls Windows for running apps and the foreground app off the UI thread, then applies the result on it.</summary>
    public void RequestRefresh()
    {
        if (_disposed || Interlocked.Exchange(ref _refreshing, 1) == 1)
        {
            return;
        }
        Task.Run(() =>
        {
            try
            {
                var running = WindowEnumerator.RunningApps();
                var active = WindowEnumerator.ForegroundAppId();
                if (!_disposed)
                {
                    _host.Post(() => Apply(running, active));
                }
            }
            catch (Exception ex)
            {
                _log.Warn("dock", $"Could not read the running apps: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _refreshing, 0);
            }
        });
    }

    private void Apply(IReadOnlyList<RunningApp> running, string? activeId)
    {
        if (_disposed)
        {
            return;
        }
        var previousCount = _entries.Count;
        // Never show our own windows (the glass dock) as an app.
        var self = DockApp.MakeId(Environment.ProcessPath ?? string.Empty);
        var entries = DockModel.Merge(_pinned, [.. running.Where(r => r.Id != self)], activeId);
        if (entries.Count > GlassConstants.MaxTiles)
        {
            entries = [.. entries.Take(GlassConstants.MaxTiles)];
        }
        _entries = entries;

        // Free the icon slots of apps that left, give slots to new ones and load their icons.
        var ids = entries.Select(e => e.App.Id).ToHashSet();
        foreach (var gone in _slots.Keys.Where(k => !ids.Contains(k)).ToList())
        {
            var slot = _slots[gone];
            _slots.Remove(gone);
            lock (_loaded)
            {
                _loaded.Remove(slot);
            }
            _atlas.Set(slot, null);
        }
        foreach (var e in entries)
        {
            if (_slots.ContainsKey(e.App.Id))
            {
                continue;
            }
            var free = Enumerable.Range(0, IconAtlas.Slots).FirstOrDefault(s => !_slots.ContainsValue(s), -1);
            if (free < 0)
            {
                continue;
            }
            _slots[e.App.Id] = free;
            LoadIcon(e.App, free);
        }

        if (entries.Count != previousCount)
        {
            _countChanged(entries.Count);
        }
        Publish();
    }

    private void Publish()
    {
        HashSet<int> loaded;
        lock (_loaded)
        {
            loaded = [.. _loaded];
        }
        _content.SetItems([.. _entries.Select(e =>
        {
            var slot = _slots.TryGetValue(e.App.Id, out var s) && loaded.Contains(s) ? s : -1;
            return new DockTileView(e.App.Id, e.Pinned, e.Running, e.Active, slot, e.App.Name);
        })]);
    }

    private void LoadIcon(DockApp app, int slot)
    {
        var path = app.IconPath ?? app.Target;
        Task.Run(() =>
        {
            byte[]? pixels = null;
            try
            {
                pixels = IconExtractor.Extract(path, IconAtlas.SlotSize);
            }
            catch (Exception ex)
            {
                _log.Warn("dock", $"Icon for {app.Name} failed: {ex.Message}");
            }
            if (_disposed)
            {
                return;
            }
            _host.Post(() =>
            {
                // The slot may have been reassigned while the icon was loading.
                if (!_slots.TryGetValue(app.Id, out var current) || current != slot)
                {
                    return;
                }
                if (pixels is null)
                {
                    _failedIcons.Add(app.Id);
                    return;
                }
                _atlas.Set(slot, pixels);
                lock (_loaded)
                {
                    _loaded.Add(slot);
                }
                Publish();
            });
        });
    }

    private void OnActivated(int index)
    {
        if (index < 0 || index >= _entries.Count)
        {
            return;
        }
        var e = _entries[index];
        if (e.Running && WindowEnumerator.Activate(e.App.Id))
        {
            return;
        }
        Launch(e.App);
    }

    private void Launch(DockApp app)
    {
        try
        {
            Process.Start(new ProcessStartInfo(app.Target) { UseShellExecute = true })?.Dispose();
            _log.Info("dock", $"Launched {app.Name}.");
        }
        catch (Exception ex)
        {
            _log.Warn("dock", $"Could not launch {app.Name}: {ex.Message}");
        }
    }

    private void ShowMenu(int index)
    {
        if (index < 0 || index >= _entries.Count)
        {
            return;
        }
        var e = _entries[index];
        var items = new List<TrayMenuItem>
        {
            new(e.Running ? "Show" : "Open", () => OnActivated(index)),
            TrayMenuItem.Separator,
        };
        if (e.Pinned)
        {
            items.Add(new TrayMenuItem("Remove from Dock", () => Do(() => SetPinned(e.App, pin: false))));
        }
        else
        {
            items.Add(new TrayMenuItem("Keep in Dock", () => Do(() => SetPinned(e.App, pin: true))));
        }
        if (e.Running)
        {
            items.Add(TrayMenuItem.Separator);
            items.Add(new TrayMenuItem("Quit", () => WindowEnumerator.Quit(e.App.Id)));
        }
        _host.ShowPopup(items);
    }

    private void SetPinned(DockApp app, bool pin)
    {
        _pinned = pin ? DockModel.Pin(_pinned, app) : DockModel.Unpin(_pinned, app.Id);
        SavePinned();
        RequestRefresh();
    }

    private void OnReordered(string id, int newIndex)
    {
        if (!_pinned.Any(p => p.Id == id))
        {
            return;   // only pinned apps have a stored order
        }
        _pinned = DockModel.Reorder(_pinned, id, Math.Min(newIndex, _pinned.Count - 1));
        SavePinned();
        RequestRefresh();
    }

    /// <summary>Puts the Dock back to the default apps (the user's choice from Settings). UI thread.</summary>
    public void ResetToDefaults()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        _pinned = DockModel.Defaults(File.Exists, windows, pf86);
        SavePinned();
        RequestRefresh();
    }

    private void SavePinned()
    {
        try
        {
            _store.Save(_pinned);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Warn("dock", $"Could not save the Dock: {ex.Message}");
        }
    }

    private void Do(Action action) => _host.Post(() =>
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            _log.Warn("dock", $"Dock action failed: {ex.Message}");
        }
    });

    public void Dispose()
    {
        _disposed = true;
        _timer.Dispose();
    }
}
