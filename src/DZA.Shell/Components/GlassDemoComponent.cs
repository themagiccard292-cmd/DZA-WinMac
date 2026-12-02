using DZA.Core.Configuration;
using DZA.Core.Lifecycle;
using DZA.Core.Rendering;
using DZA.Core.Logging;
using DZA.Glass;
using DZA.Platform.Win32.Display;
using DZA.Platform.Win32.Shell;
using DZA.Platform.Win32.Windowing;

namespace DZA.Shell.Components;

/// <summary>
/// Phase-0 visual: one Liquid Glass Dock shelf at the bottom of the primary display. All windows are ours; no other
/// window is touched. Created and destroyed on the UI thread whatever thread the controller runs on.
/// </summary>
public sealed class GlassDemoComponent(
    HostWindow host, Func<AppConfig> config, IDiagnosticLog log) : IShellComponent, IDisposable
{
    private GlassDevice? _device;
    private GlassPipeline? _pipeline;
    private GlassRenderer? _renderer;
    private GlassWindow? _window;
    private DockDemoContent? _content;
    private DesktopSampler? _sampler;
    private ForegroundWatcher? _foreground;
    private bool _suspended;

    public string Name => "Glass Dock (demo)";
    public bool IsCritical => true;

    public string AdapterName => _device?.AdapterName ?? "n/a";
    public bool IsSoftwareRendering => _device?.IsSoftware ?? false;
    public SamplerStatus? SamplerStatus => _sampler?.Status;
    public long FramesRendered => _renderer?.FramesRendered ?? 0;
    public (int X, int Y, int Width, int Height)? WindowBounds { get; private set; }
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
            _window.Dark = IsDark(config());
            ApplyPlan();
            _renderer?.RequestFrame();
        });
    }

    private static bool IsDark(AppConfig cfg) => cfg.Appearance.Mode switch
    {
        AppearanceMode.Dark => true,
        AppearanceMode.Light => false,
        _ => SystemTheme.IsDarkModePreferred(),
    };

    private static BackdropMode ToBackdrop(BackdropKind k) => k switch
    {
        BackdropKind.DesktopSample => BackdropMode.DesktopSample,
        BackdropKind.ReducedTint => BackdropMode.ReducedTint,
        _ => BackdropMode.OwnWallpaper,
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
            _window.SetExcludeFromCapture(true);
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
            _window.SetExcludeFromCapture(false);   // only after sampling has stopped
        }
        _window.Complexity = ToComplexity(plan.Tier);
        _window.Backdrop = ToBackdrop(plan.Backdrop);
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
        var (w, h) = DockDemoContent.RecommendedWindowSize(scale);
        var margin = (int)(10 * scale);
        var x = monitor.Bounds.Left + ((monitor.Bounds.Width - w) / 2);
        var y = monitor.Bounds.Bottom - h - margin;
        _content = new DockDemoContent(w, h, scale);

        var plan = RenderPlan.Resolve(cfg.Glass, EffectiveSoftware);
        var options = new GlassWindowOptions(x, y, w, h,
            monitor.Bounds.Left, monitor.Bounds.Top, monitor.Bounds.Width, monitor.Bounds.Height,
            ToBackdrop(plan.Backdrop), ExcludeFromCapture: plan.ExcludeFromCapture,
            (float)cfg.Glass.RefractionStrength, (float)cfg.Glass.BlurStrength, (float)cfg.Glass.Transparency,
            ToComplexity(plan.Tier));

        WindowBounds = (x, y, w, h);
        _window = new GlassWindow(_device, _pipeline, _content, options, IsDark(cfg), log);
        _renderer.Add(_window);
        ApplyPlan();   // starts the sampler (after the capture exclusion is in place) when the plan calls for it
        _window.Show();

        _foreground = new ForegroundWatcher();
        _foreground.Changed += _ => host.Post(UpdateSuspension);
        _foreground.Start();
        log.Info("glass", $"Glass dock shown on {_device.AdapterName} ({(_device.IsSoftware ? "software" : "hardware")}), {w}x{h}px at {scale:0.##}x.");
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
            log.Info("glass", "Full-screen app detected; dock hidden and sampling stopped.");
        }
        else
        {
            _window.Show();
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
        _foreground?.Dispose();
        _foreground = null;
        _sampler?.Stop();
        if (_window is not null)
        {
            _window.Hide();
            _renderer?.Remove(_window);
        }
        _renderer?.SetSampler(null);
        _renderer?.Dispose();
        _sampler?.Dispose();
        _window?.Dispose();
        _pipeline?.Dispose();
        _device?.Dispose();
        _renderer = null;
        _sampler = null;
        _window = null;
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
