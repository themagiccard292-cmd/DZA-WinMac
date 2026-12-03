using DZA.Core.Logging;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace DZA.Glass;

public enum SamplerStatus
{
    /// <summary>Not running (disabled, hidden, or full-screen app active).</summary>
    Stopped,
    Running,

    /// <summary>The desktop cannot be duplicated right now (secure desktop, lock screen, mode change). Retrying with backoff.</summary>
    Suspended,

    /// <summary>Duplication is not available on this system. Glass falls back to the reduced tier.</summary>
    Unavailable,
}

/// <summary>
/// Optional local desktop pixel sampling using the documented DXGI Desktop Duplication API.
///
/// Guarantees (enforced by construction):
///  * frames stay in GPU memory: there is no CPU read-back, no staging texture, no file, no network;
///  * protected / DRM content is returned black by the OS and is not worked around;
///  * the secure desktop (UAC, lock screen, Ctrl+Alt+Del) cannot be duplicated and is never attempted:
///    on access loss the sampler stops and retries only with backoff once the normal desktop returns;
///  * capture runs only between <see cref="Start"/> and <see cref="Stop"/> (i.e. only while glass is visible,
///    sampling is enabled and no full-screen app is active);
///  * the app's own windows are excluded from the copy via WDA_EXCLUDEFROMCAPTURE (set by the window).
/// </summary>
public sealed class DesktopSampler : IDisposable
{
    private const int WaitTimeout = unchecked((int)0x887A0027);
    private const int AccessLost = unchecked((int)0x887A0026);

    private readonly GlassDevice _device;
    private readonly nint _monitor;
    private readonly IDiagnosticLog _log;
    private readonly Action _onFrame;
    private readonly TimeSpan _minFrameInterval;
    private readonly Lock _gate = new();
    private readonly ManualResetEventSlim _run = new(false);
    private readonly ManualResetEventSlim _parked = new(true);   // set while the worker is idle and owns no duplication
    private Thread? _thread;
    private volatile bool _disposed;
    private IDXGIOutputDuplication? _duplication;
    private ID3D11Texture2D? _texture;
    private ID3D11ShaderResourceView? _view;
    private int _width;
    private int _height;

    public DesktopSampler(GlassDevice device, nint monitor, Action onFrame, TimeSpan minFrameInterval, IDiagnosticLog log)
    {
        _device = device;
        _monitor = monitor;
        _onFrame = onFrame;
        _minFrameInterval = minFrameInterval;
        _log = log;
    }

    public SamplerStatus Status { get; private set; } = SamplerStatus.Stopped;

    public int Width => _width;
    public int Height => _height;

    /// <summary>The latest copy as a shader resource, or null if none yet. Safe to read from the render thread.</summary>
    public ID3D11ShaderResourceView? View
    {
        get
        {
            lock (_gate)
            {
                return _view;
            }
        }
    }

    public void Start()
    {
        if (_disposed)
        {
            return;
        }
        if (_thread is null)
        {
            _thread = new Thread(Loop) { IsBackground = true, Name = "DZA.DesktopSampler" };
            _thread.Start();
        }
        _run.Set();
    }

    /// <summary>
    /// Stops capture and releases the duplication so no frames are acquired while idle. The duplication COM object is
    /// only ever used and released on the worker thread (releasing it from another thread while the worker is inside
    /// AcquireNextFrame/ReleaseFrame is a use-after-release), so this signals the worker and waits for it to park.
    /// </summary>
    public void Stop()
    {
        _run.Reset();
        if (_thread is not null && Environment.CurrentManagedThreadId != _thread.ManagedThreadId)
        {
            _parked.Wait(TimeSpan.FromSeconds(2));
        }
        lock (_gate)
        {
            if (Status != SamplerStatus.Unavailable)
            {
                Status = SamplerStatus.Stopped;
            }
        }
    }

    private void Loop()
    {
        var backoff = TimeSpan.FromSeconds(1);
        var lastCopy = DateTime.MinValue;
        while (!_disposed)
        {
            if (!_run.IsSet)
            {
                // Idle: release the duplication on THIS thread, then sleep until started again.
                lock (_gate) { ReleaseDuplication(); }
                _parked.Set();
                _run.Wait();
                _parked.Reset();
                continue;
            }

            try
            {
                if (_duplication is null && !TryCreate())
                {
                    Nap(backoff);
                    backoff = TimeSpan.FromSeconds(Math.Min(30, backoff.TotalSeconds * 2));
                    continue;
                }
                backoff = TimeSpan.FromSeconds(1);

                IDXGIOutputDuplication? dup;
                lock (_gate) { dup = _duplication; }
                if (dup is null)
                {
                    continue;
                }

                var hr = dup.AcquireNextFrame(250, out _, out var resource);
                if (hr.Code == WaitTimeout)
                {
                    continue; // desktop unchanged; nothing to do, no work done
                }
                if (hr.Code == AccessLost)
                {
                    _log.Info("sampler", "Desktop duplication access lost (secure desktop, lock, or display change). Pausing with backoff.");
                    lock (_gate)
                    {
                        ReleaseDuplication();
                        Status = SamplerStatus.Suspended;
                    }
                    Nap(backoff);
                    backoff = TimeSpan.FromSeconds(Math.Min(30, backoff.TotalSeconds * 2));
                    continue;
                }
                if (hr.Failure)
                {
                    _log.Warn("sampler", $"AcquireNextFrame failed (0x{hr.Code:X8}).");
                    lock (_gate) { ReleaseDuplication(); Status = SamplerStatus.Suspended; }
                    Nap(backoff);
                    continue;
                }

                try
                {
                    var now = DateTime.UtcNow;
                    if (now - lastCopy >= _minFrameInterval)
                    {
                        using var frame = resource!.QueryInterface<ID3D11Texture2D>();
                        CopyFrame(frame);
                        lastCopy = now;
                        _onFrame();
                    }
                }
                finally
                {
                    resource?.Dispose();
                    dup.ReleaseFrame();
                }
            }
            catch (Exception ex)
            {
                _log.Error("sampler", "Desktop sampler loop error; pausing.", ex);
                lock (_gate) { ReleaseDuplication(); Status = SamplerStatus.Suspended; }
                Nap(backoff);
            }
        }
    }

    /// <summary>Sleeps in short steps so <see cref="Stop"/> and <see cref="Dispose"/> are never kept waiting by a long backoff.</summary>
    private void Nap(TimeSpan duration)
    {
        var end = DateTime.UtcNow + duration;
        while (_run.IsSet && !_disposed && DateTime.UtcNow < end)
        {
            Thread.Sleep(50);
        }
    }

    private bool TryCreate()
    {
        using var adapter = GlassDevice.FindAdapterForMonitor(_device.Factory, _monitor);
        if (adapter is null)
        {
            Fail("No DXGI output owns the target monitor.");
            return false;
        }

        for (uint o = 0; adapter.EnumOutputs(o, out var output).Success; o++)
        {
            using (output)
            {
                if (output.Description.Monitor != _monitor)
                {
                    continue;
                }
                using var output1 = output.QueryInterfaceOrNull<IDXGIOutput1>();
                if (output1 is null)
                {
                    Fail("IDXGIOutput1 is not supported.");
                    return false;
                }

                try
                {
                    var dup = output1.DuplicateOutput(_device.Device);
                    var desc = output.Description.DesktopCoordinates;
                    EnsureTexture(desc.Right - desc.Left, desc.Bottom - desc.Top);
                    lock (_gate)
                    {
                        _duplication = dup;
                        Status = SamplerStatus.Running;
                    }
                    _log.Info("sampler", $"Desktop sampling started ({_width}x{_height}).");
                    return true;
                }
                catch (Exception ex)
                {
                    // Typical causes: another app already duplicates this output, session limits, RDP, or
                    // access denied on the secure desktop. All are expected; we back off and retry.
                    _log.Info("sampler", $"DuplicateOutput not available right now: {ex.Message}");
                    lock (_gate) { Status = SamplerStatus.Suspended; }
                    return false;
                }
            }
        }
        Fail("Monitor output not found.");
        return false;
    }

    private void Fail(string reason)
    {
        _log.Warn("sampler", $"Desktop sampling unavailable: {reason}");
        lock (_gate) { Status = SamplerStatus.Unavailable; }
    }

    private void EnsureTexture(int width, int height)
    {
        lock (_gate)
        {
            if (_texture is not null && _width == width && _height == height)
            {
                return;
            }
            _view?.Dispose();
            _texture?.Dispose();
            _texture = _device.Device.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)width,
                Height = (uint)height,
                MipLevels = 0, // full mip chain: used for cheap adaptive blur
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
                CPUAccessFlags = CpuAccessFlags.None,       // never CPU-readable
                MiscFlags = ResourceOptionFlags.GenerateMips,
            });
            _view = _device.Device.CreateShaderResourceView(_texture);
            _width = width;
            _height = height;
        }
    }

    private void CopyFrame(ID3D11Texture2D frame)
    {
        lock (_gate)
        {
            if (_texture is null || _view is null)
            {
                return;
            }
            _device.Context.CopySubresourceRegion(_texture, 0, 0, 0, 0, frame, 0);
            _device.Context.GenerateMips(_view);
        }
    }

    private void ReleaseDuplication()
    {
        _duplication?.Dispose();
        _duplication = null;
    }

    public void Dispose()
    {
        _disposed = true;
        _run.Set();
        var exited = _thread?.Join(TimeSpan.FromSeconds(3)) ?? true;
        lock (_gate)
        {
            if (exited)
            {
                ReleaseDuplication();   // never release a COM object another thread may still be inside
            }
            _view?.Dispose();
            _texture?.Dispose();
            _view = null;
            _texture = null;
        }
        _run.Dispose();
    }
}
