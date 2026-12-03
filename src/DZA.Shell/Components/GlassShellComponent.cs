using DZA.Core.Configuration;
using DZA.Core.Dock;
using DZA.Core.Paths;
using DZA.Core.Lifecycle;
using DZA.Core.Rendering;
using DZA.Core.Logging;
using DZA.Glass;
using DZA.Platform.Win32.Display;
using DZA.Platform.Win32.Shell;
using DZA.Platform.Win32.Windowing;

namespace DZA.Shell.Components;

/// <summary>
/// The visible desktop layer on the primary display: the Liquid Glass Dock at the bottom and the menu bar at the top. All
/// windows are ours; no other window is touched. Created and destroyed on the UI thread whatever thread the controller runs on.
/// </summary>
public sealed class GlassShellComponent(
    HostWindow host, Func<AppConfig> config, IDiagnosticLog log) : IShellComponent, IGlassHost, IDisposable
{
    private GlassDevice? _device;
    private GlassPipeline? _pipeline;
    private GlassRenderer? _renderer;
    private GlassWindow? _window;          // the Dock
    private GlassWindow? _barWindow;       // the menu bar
    private BarContent? _barContent;
    private OverlayTexture? _barOverlay;
    private MenuBarController? _menu;
    private AppBarReservation? _appBar;
    private (int X, int Y) _barOrigin;
    private DockContent? _content;
    private IconAtlas? _atlas;
    private DockController? _dock;
    private DockTooltip? _tooltip;
    private GlassWindowOptions? _options;
    private MonitorDescriptor? _monitor;
    private DesktopSampler? _sampler;
    private ForegroundWatcher? _foreground;
    private bool _suspended;

    public string Name => "Glass Dock";
    public bool IsCritical => true;

    public string AdapterName => _device?.AdapterName ?? "n/a";
    public bool IsSoftwareRendering => _device?.IsSoftware ?? false;
    public SamplerStatus? SamplerStatus => _sampler?.Status;
    public long FramesRendered => _renderer?.FramesRendered ?? 0;
    public (int X, int Y, int Width, int Height)? WindowBounds { get; private set; }
    private readonly List<GlassWindow> _extraWindows = [];
    private WallpaperTexture? _wallpaper;
    private System.Threading.Timer? _wallpaperTimer;
    private WallpaperSource? _loadedSource;
    private int _loadedWidth, _loadedHeight;
    private volatile bool _wallpaperReady;
    private int _wallpaperLoading;

    /// <summary>"loaded: path 1920x1080" / "none (solid colour or unreadable)" - for diagnostics and the smoke test.</summary>
    public string WallpaperState { get; private set; } = "not checked";
    public bool WallpaperLoaded => _wallpaperReady;

    public HostWindow Host => host;
    public GlassDevice? Device => _device;
    public MonitorDescriptor? Monitor => _monitor;
    public IDiagnosticLog Log => log;
    public bool IsDark => IsDarkMode(config());
    public bool IsActive => _window is not null;
    public event Action? Destroying;

    private IEnumerable<GlassWindow> AllWindows()
    {
        if (_window is not null)
        {
            yield return _window;
        }
        if (_barWindow is not null)
        {
            yield return _barWindow;
        }
        foreach (var w in _extraWindows)
        {
            yield return w;
        }
    }

    public GlassWindow CreateWindow(IGlassContent content, int x, int y, int width, int height, bool activatable)
    {
        var cfg = config();
        var monitor = _monitor ?? throw new InvalidOperationException("The glass layer is not running.");
        var plan = CurrentPlan;
        var options = new GlassWindowOptions(x, y, width, height,
            monitor.Bounds.Left, monitor.Bounds.Top, monitor.Bounds.Width, monitor.Bounds.Height,
            ToBackdrop(plan.Backdrop), ExcludeFromCapture: plan.ExcludeFromCapture,
            (float)cfg.Glass.RefractionStrength, (float)cfg.Glass.BlurStrength, (float)cfg.Glass.Transparency,
            ToComplexity(plan.Tier), activatable);
        var window = new GlassWindow(_device!, _pipeline!, content, options, IsDarkMode(cfg), log);
        _renderer!.Add(window);
        _extraWindows.Add(window);
        return window;
    }

    public void DestroyWindow(GlassWindow window)
    {
        window.Hide();
        _renderer?.Remove(window);
        _extraWindows.Remove(window);
        window.Dispose();
    }

    public Action? SearchRequested { get; set; }
    public Action? ControlCenterRequested { get; set; }
    public Action? ClockRequested { get; set; }
    public Action? LauncherRequested { get; set; }
    public Action? MissionControlRequested { get; set; }
    public Action? SettingsRequested { get; set; }
    public string MenuBarSummary => _menu?.Summary ?? "off";
    public int MenuBarPixels => _menu?.NonEmptyPixels ?? 0;
    public bool MenuBarVisible => _barWindow?.IsVisible ?? false;
    public bool MenuBarReservesSpace => _appBar?.IsActive ?? false;
    public (int X, int Y, int Width, int Height)? MenuBarBounds { get; private set; }

    /// <summary>Smoke test: shows the dock name label above the middle of the dock and reports whether its window appeared.</summary>
    public bool TooltipProbe(bool show)
    {
        if (show && _content is not null && WindowBounds is { } wb)
        {
            _tooltip?.Show("Finder", wb.Width / 2f, wb.Height - (90 * (_content.DpiScale)));
        }
        else
        {
            _tooltip?.Hide();
        }
        return _tooltip?.Visible ?? false;
    }

    public void ResetDock() => host.Post(() => _dock?.ResetToDefaults());

    public int DockEntries => _dock?.EntryCount ?? 0;
    public int DockIconsLoaded => _dock?.IconsLoaded ?? 0;
    public int DockRunning => _dock?.RunningCount ?? 0;
    public bool IsWindowVisible => _window?.IsVisible ?? false;

    public Task EnableAsync(CancellationToken cancellationToken) => OnUi(CreateAll);

    public Task DisableAsync(CancellationToken cancellationToken) => OnUi(DestroyAll);

    /// <summary>Test hook (smoke test only): treat a software adapter as hardware so the sampler path can be exercised on a VM.</summary>
    public bool AssumeHardwareForTesting { get; set; }

    private bool EffectiveSoftware => (_device?.IsSoftware ?? false) && !AssumeHardwareForTesting;

    public RenderPlan CurrentPlan { get; private set; } = RenderPlan.Resolve(new GlassConfig(), false);

    /// <summary>Applies appearance/mode changes without recreating anything.</summary>
    public void ApplyConfig()
    {
        host.Post(() =>
        {
            if (_window is null)
            {
                return;
            }
            var dark = IsDarkMode(config());
            foreach (var w in AllWindows())
            {
                w.Dark = dark;
            }
            _menu?.Redraw();
            ApplyPlan();
            _renderer?.RequestFrame();
        });
    }

    private static bool IsDarkMode(AppConfig cfg) => cfg.Appearance.Mode switch
    {
        AppearanceMode.Dark => true,
        AppearanceMode.Light => false,
        _ => SystemTheme.IsDarkModePreferred(),
    };

    private BackdropMode ToBackdrop(BackdropKind k) => k switch
    {
        BackdropKind.DesktopSample => BackdropMode.DesktopSample,
        BackdropKind.ReducedTint => BackdropMode.ReducedTint,
        _ => _wallpaperReady ? BackdropMode.WallpaperImage : BackdropMode.OwnWallpaper,
    };

    private static GlassComplexity ToComplexity(ShaderTier t) => t switch
    {
        ShaderTier.Performance => GlassComplexity.Performance,
        ShaderTier.Standard => GlassComplexity.Standard,
        _ => GlassComplexity.Maximum,
    };

    /// <summary>Makes the window, sampler and renderer match the plan for the current settings. UI thread.</summary>
    private void ApplyPlan()
    {
        if (_window is null || _device is null)
        {
            return;
        }
        var plan = RenderPlan.Resolve(config().Glass, EffectiveSoftware);
        CurrentPlan = plan;

        if (plan.SampleDesktop && _sampler is null && !_suspended)
        {
            // Hide our window from capture BEFORE the first frame is taken, so we never sample ourselves.
            foreach (var w in AllWindows())
            {
                w.SetExcludeFromCapture(true);
            }
            var monitor = MonitorEnumerator.Primary();
            if (monitor is not null)
            {
                StartSampler(monitor.Handle);
            }
        }
        else if (!plan.SampleDesktop && _sampler is not null)
        {
            _renderer?.SetSampler(null);
            _sampler.Stop();
            _sampler.Dispose();
            _sampler = null;
        }

        if (!plan.ExcludeFromCapture)
        {
            foreach (var w in AllWindows())
            {
                w.SetExcludeFromCapture(false);   // only after sampling has stopped
            }
        }
        var glass = config().Glass;
        foreach (var w in AllWindows())
        {
            w.Complexity = ToComplexity(plan.Tier);
            w.Backdrop = ToBackdrop(plan.Backdrop);
            var k = ReferenceEquals(w, _barWindow) ? 0.6f : 1f;   // the thin menu bar bends light less than the Dock
            w.Tune((float)glass.RefractionStrength * k, (float)glass.BlurStrength, (float)glass.Transparency);
        }
        if (_renderer is not null)
        {
            _renderer.FrameRateCap = plan.FrameRateCap;
        }
        log.Info("glass", plan.Summary);
    }

    private void CreateAll()
    {
        var cfg = config();
        var monitor = MonitorEnumerator.Primary() ?? throw new InvalidOperationException("No display was found.");
        _device = GlassDevice.Create(monitor.Handle, log);
        _pipeline = GlassPipeline.Create(_device, log);
        _renderer = new GlassRenderer(log);

        var scale = (float)monitor.Scale;
        _monitor = monitor;
        var (w, h) = DockContent.RecommendedWindowSize(8, scale);
        var margin = (int)(10 * scale);
        var x = monitor.Bounds.Left + ((monitor.Bounds.Width - w) / 2);
        var y = monitor.Bounds.Bottom - h - margin;
        _atlas = new IconAtlas(_device);
        _content = new DockContent(_atlas, w, h, scale);

        var plan = RenderPlan.Resolve(cfg.Glass, EffectiveSoftware);
        var options = new GlassWindowOptions(x, y, w, h,
            monitor.Bounds.Left, monitor.Bounds.Top, monitor.Bounds.Width, monitor.Bounds.Height,
            ToBackdrop(plan.Backdrop), ExcludeFromCapture: plan.ExcludeFromCapture,
            (float)cfg.Glass.RefractionStrength, (float)cfg.Glass.BlurStrength, (float)cfg.Glass.Transparency,
            ToComplexity(plan.Tier));

        _options = options;
        WindowBounds = (x, y, w, h);
        _window = new GlassWindow(_device, _pipeline, _content, options, IsDarkMode(cfg), log);
        _renderer.Add(_window);
        ApplyPlan();   // starts the sampler (after the capture exclusion is in place) when the plan calls for it
        _window.Show();
        CreateMenuBar(monitor, cfg, plan);

        // The user's own wallpaper becomes the glass backdrop (read from its file; no screen capture involved).
        log.Info("glass", "Starting wallpaper backdrop and Dock controller.");
        _wallpaper = new WallpaperTexture(_device);
        _renderer.SetWallpaper(_wallpaper);
        _wallpaperTimer = new System.Threading.Timer(_ => ReloadWallpaper(), null, TimeSpan.Zero, TimeSpan.FromSeconds(15));

        _tooltip = new DockTooltip(this, () => WindowBounds is { } wb ? (wb.X, wb.Y) : null);
        _content.HoverChanged += (label, cx, top) => host.Post(() =>
        {
            if (label is null)
            {
                _tooltip?.Hide();
            }
            else
            {
                _tooltip?.Show(label, cx, top);
            }
        });
        _dock = new DockController(host, _content, _atlas, new DockStore(AppPaths.ForCurrentUser().DockFile), log, ResizeForCount);
        _foreground = new ForegroundWatcher();
        _foreground.Changed += _ => { host.Post(UpdateSuspension); _dock?.RequestRefresh(); _menu?.RequestRefresh(); };
        _foreground.Start();
        log.Info("glass", $"Glass dock shown on {_device.AdapterName} ({(_device.IsSoftware ? "software" : "hardware")}), {w}x{h}px at {scale:0.##}x.");
    }

    /// <summary>Loads (or reloads after a change) the wallpaper picture on a worker thread, then switches the glass to it.</summary>
    public void ReloadWallpaper()
    {
        if (Interlocked.Exchange(ref _wallpaperLoading, 1) == 1)
        {
            return;
        }
        Task.Run(async () =>
        {
            try
            {
                var monitor = _monitor;
                var wallpaper = _wallpaper;
                if (monitor is null || wallpaper is null)
                {
                    return;
                }
                var width = monitor.Bounds.Width;
                var height = monitor.Bounds.Height;
                var source = WallpaperLoader.Current();
                if (source is null)
                {
                    if (_wallpaperReady)
                    {
                        _wallpaperReady = false;
                        host.Post(() => { ApplyPlan(); _renderer?.RequestFrame(); });
                    }
                    WallpaperState = "none (solid colour or unreadable); using the built-in backdrop";
                    return;
                }
                if (_wallpaperReady && source == _loadedSource && width == _loadedWidth && height == _loadedHeight)
                {
                    return;   // unchanged
                }
                var image = await WallpaperLoader.LoadAsync(source.Path, source.Style, width, height).ConfigureAwait(false);
                if (image is null)
                {
                    WallpaperState = $"could not decode {Path.GetFileName(source.Path)}; using the built-in backdrop";
                    return;
                }
                wallpaper.Queue(image.Bgra, image.Width, image.Height);
                _loadedSource = source;
                _loadedWidth = width;
                _loadedHeight = height;
                WallpaperState = $"loaded {Path.GetFileName(source.Path)} {image.Width}x{image.Height} (style {source.Style})";
                if (!_wallpaperReady)
                {
                    _wallpaperReady = true;
                    host.Post(() => { ApplyPlan(); _renderer?.RequestFrame(); });
                }
                else
                {
                    _renderer?.RequestFrame();
                }
                log.Info("glass", $"Wallpaper backdrop: {WallpaperState}.");
            }
            catch (Exception ex)
            {
                log.Warn("glass", $"Wallpaper backdrop failed: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _wallpaperLoading, 0);
            }
        });
    }

    private void CreateMenuBar(MonitorDescriptor monitor, AppConfig cfg, RenderPlan plan)
    {
        var scale = (float)monitor.Scale;
        var barHeight = (int)Math.Round(26 * scale);
        var windowHeight = barHeight + (int)Math.Round(10 * scale);   // room for the soft shadow below the strip
        var width = monitor.Bounds.Width;
        var x = monitor.Bounds.Left;
        var y = monitor.Bounds.Top;

        _barOverlay = new OverlayTexture(_device!, width, barHeight);
        _barContent = new BarContent(_barOverlay, width, barHeight, scale);
        var options = new GlassWindowOptions(x, y, width, windowHeight,
            monitor.Bounds.Left, monitor.Bounds.Top, monitor.Bounds.Width, monitor.Bounds.Height,
            ToBackdrop(plan.Backdrop), ExcludeFromCapture: plan.ExcludeFromCapture,
            (float)cfg.Glass.RefractionStrength * 0.6f, (float)cfg.Glass.BlurStrength, (float)cfg.Glass.Transparency,
            ToComplexity(plan.Tier));
        _barWindow = new GlassWindow(_device!, _pipeline!, _barContent, options, IsDarkMode(cfg), log);
        _renderer!.Add(_barWindow);

        // Reserve the strip through the documented appbar API so maximised windows stop below the bar.
        _appBar = new AppBarReservation();
        var reserved = _appBar.Reserve(_barWindow.HandleValue, monitor.Bounds.Left, monitor.Bounds.Top, monitor.Bounds.Right, barHeight);
        if (reserved is { } rect && rect.Top != y)
        {
            y = rect.Top;
            options = options with { Y = y };
            _barWindow.SetBounds(options);
        }
        _barOrigin = (x, y);
        MenuBarBounds = (x, y, width, windowHeight);
        _menu = new MenuBarController(host, _barContent, _barOverlay, () => IsDarkMode(config()), scale, barHeight, () => _barOrigin, log)
        {
            SearchRequested = () => SearchRequested?.Invoke(),
            ControlCenterRequested = () => ControlCenterRequested?.Invoke(),
            ClockRequested = () => ClockRequested?.Invoke(),
            LauncherRequested = () => LauncherRequested?.Invoke(),
            MissionControlRequested = () => MissionControlRequested?.Invoke(),
            SettingsRequested = () => SettingsRequested?.Invoke(),
        };
        _barWindow.Show();
        log.Info("menubar", $"Menu bar shown ({width}x{barHeight}px at {scale:0.##}x); space reserved: {reserved is not null}.");
    }

    /// <summary>Re-sizes and re-centres the glass window when the number of Dock items changes. UI thread.</summary>
    private void ResizeForCount(int count)
    {
        if (_window is null || _content is null || _options is null || _monitor is null)
        {
            return;
        }
        var scale = (float)_monitor.Scale;
        var (w, h) = DockContent.RecommendedWindowSize(Math.Max(count, 1), scale);
        w = Math.Min(w, _monitor.Bounds.Width);
        var x = _monitor.Bounds.Left + ((_monitor.Bounds.Width - w) / 2);
        var y = _monitor.Bounds.Bottom - h - (int)(10 * scale);
        _options = _options with { X = x, Y = y, Width = w, Height = h };
        _content.SetWindowSize(w, h);
        WindowBounds = (x, y, w, h);
        _window.SetBounds(_options);
    }

    private void StartSampler(nint monitor)
    {
        _sampler = new DesktopSampler(_device!, monitor, () => _renderer?.RequestFrame(), TimeSpan.FromMilliseconds(33), log);
        _renderer!.SetSampler(_sampler);
        _sampler.Start();
    }

    private void UpdateSuspension()
    {
        if (_window is null)
        {
            return;
        }
        var busy = FullscreenDetector.IsFullscreenOrPresenting();
        if (busy == _suspended)
        {
            return;
        }
        _suspended = busy;
        if (busy)
        {
            // Full-screen game/video/presentation: get out of the way and stop all sampling.
            _sampler?.Stop();
            _window.Hide();
            _barWindow?.Hide();
            log.Info("glass", "Full-screen app detected; dock hidden and sampling stopped.");
        }
        else
        {
            _window.Show();
            _barWindow?.Show();
            _sampler?.Start();
            log.Info("glass", "Full-screen app gone; dock restored.");
        }
    }

    public void Dispose()
    {
        if (_window is not null)
        {
            DestroyAll();
        }
    }

    private void DestroyAll()
    {
        Destroying?.Invoke();
        foreach (var extra in _extraWindows.ToList())
        {
            DestroyWindow(extra);
        }
        _wallpaperTimer?.Dispose();
        _wallpaperTimer = null;
        _tooltip?.Dispose();
        _tooltip = null;
        _dock?.Dispose();
        _dock = null;
        _menu?.Dispose();
        _menu = null;
        _appBar?.Dispose();     // gives the reserved strip back to Windows first
        _appBar = null;
        _foreground?.Dispose();
        _foreground = null;
        _sampler?.Stop();
        if (_window is not null)
        {
            _window.Hide();
            _renderer?.Remove(_window);
        }
        if (_barWindow is not null)
        {
            _barWindow.Hide();
            _renderer?.Remove(_barWindow);
        }
        _renderer?.SetSampler(null);
        _renderer?.SetWallpaper(null);
        _renderer?.Dispose();
        _sampler?.Dispose();
        _window?.Dispose();
        _barWindow?.Dispose();
        _barOverlay?.Dispose();
        _wallpaper?.Dispose();
        _wallpaper = null;
        _wallpaperReady = false;
        _loadedSource = null;
        _atlas?.Dispose();
        _pipeline?.Dispose();
        _device?.Dispose();
        _atlas = null;
        _renderer = null;
        _sampler = null;
        _window = null;
        _barWindow = null;
        _barContent = null;
        _barOverlay = null;
        MenuBarBounds = null;
        _pipeline = null;
        _device = null;
        _content = null;
        _suspended = false;
    }

    private Task OnUi(Action action)
    {
        if (UiThread.IsUiThread)
        {
            try
            {
                action();
                return Task.CompletedTask;
            }
            catch (Exception ex)
            {
                return Task.FromException(ex);
            }
        }
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Post(() =>
        {
            try
            {
                action();
                tcs.SetResult();
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        return tcs.Task;
    }
}
