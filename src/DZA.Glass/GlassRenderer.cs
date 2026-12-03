using System.Diagnostics;
using DZA.Core.Logging;
using DZA.Platform.Win32.Windowing;
using Windows.Win32;

namespace DZA.Glass;

/// <summary>
/// One dedicated render thread that draws every glass window. It sleeps on an event while nothing animates,
/// so an idle desktop costs no CPU or GPU. While animating it is paced to the compositor with DwmFlush.
/// </summary>
public sealed class GlassRenderer : IDisposable
{
    private readonly IDiagnosticLog _log;
    private readonly List<GlassWindow> _windows = [];
    private readonly Lock _gate = new();
    private readonly Lock _frameLock = new();   // held while a frame is being drawn with the sampler's texture
    private readonly ManualResetEventSlim _wake = new(false);
    private readonly Thread _thread;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private DesktopSampler? _sampler;
    private volatile bool _stop;

    public GlassRenderer(IDiagnosticLog log)
    {
        _log = log;
        _thread = new Thread(Loop) { IsBackground = true, Name = "DZA.GlassRender" };
        _thread.Start();
    }

    public long FramesRendered { get; private set; }

    /// <summary>0 = follow the display refresh rate. Otherwise cap animation frames per second (Performance mode).</summary>
    public int FrameRateCap { get; set; }

    private WallpaperTexture? _wallpaper;

    /// <summary>The wallpaper picture used when a window's backdrop is <see cref="BackdropMode.WallpaperImage"/>.</summary>
    public void SetWallpaper(WallpaperTexture? wallpaper)
    {
        lock (_gate)
        {
            _wallpaper = wallpaper;
        }
        lock (_frameLock) { }
        RequestFrame();
    }

    public void SetSampler(DesktopSampler? sampler)
    {
        lock (_gate)
        {
            _sampler = sampler;
        }
        // Once this returns, no in-flight frame can still be using the previous sampler's texture, so it can be disposed.
        lock (_frameLock) { }
        RequestFrame();
    }

    public void Add(GlassWindow window)
    {
        lock (_gate)
        {
            _windows.Add(window);
        }
        window.FrameRequested += RequestFrame;
        RequestFrame();
    }

    public void Remove(GlassWindow window)
    {
        window.FrameRequested -= RequestFrame;
        lock (_gate)
        {
            _windows.Remove(window);
        }
    }

    public void RequestFrame() => _wake.Set();

    private void Loop()
    {
        var last = _clock.Elapsed.TotalSeconds;
        while (!_stop)
        {
            _wake.Wait();
            if (_stop)
            {
                return;
            }
            _wake.Reset();

            var now = _clock.Elapsed.TotalSeconds;
            var dt = Math.Clamp(now - last, 0, 0.1);
            last = now;

            GlassWindow[] windows;
            DesktopSampler? sampler;
            WallpaperTexture? wallpaper;
            lock (_gate)
            {
                windows = [.. _windows];
                sampler = _sampler;
                wallpaper = _wallpaper;
            }

            var needMore = false;
            try
            {
                lock (_frameLock)
                {
                    var view = sampler?.View;
                    wallpaper?.Flush();
                    foreach (var w in windows)
                    {
                        needMore |= w.RenderFrame(dt, now, view, sampler?.Width ?? 0, sampler?.Height ?? 0,
                            wallpaper?.View, wallpaper?.Width ?? 0, wallpaper?.Height ?? 0);
                    }
                    FramesRendered++;
                }
            }
            catch (Exception ex)
            {
                _log.Error("glass", "Render loop error.", ex);
            }

            if (needMore)
            {
                PInvoke.DwmFlush();   // pace to the compositor: no busy loop, follows the display refresh rate
                var cap = FrameRateCap;
                if (cap > 0)
                {
                    var spare = (1.0 / cap) - (_clock.Elapsed.TotalSeconds - now);
                    if (spare > 0.002)
                    {
                        Thread.Sleep(TimeSpan.FromSeconds(spare));
                    }
                }
                _wake.Set();
            }
        }
    }

    public void Dispose()
    {
        _stop = true;
        _wake.Set();
        _thread.Join(2000);
        _wake.Dispose();
    }
}
