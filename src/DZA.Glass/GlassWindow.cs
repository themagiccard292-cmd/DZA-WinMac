using System.Runtime.InteropServices;
using DZA.Core.Logging;
using DZA.Platform.Win32.Windowing;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;

namespace DZA.Glass;

public sealed record GlassWindowOptions(
    int X, int Y, int Width, int Height,
    int MonitorLeft, int MonitorTop, int MonitorWidth, int MonitorHeight,
    BackdropMode Backdrop, bool ExcludeFromCapture, float RefractionStrength, float BlurStrength, float Transparency,
    GlassComplexity Complexity = GlassComplexity.Maximum,
    bool Activatable = false);

/// <summary>
/// A borderless, non-activating, per-pixel-transparent window presented through DirectComposition. It is OUR
/// window only: nothing about any other application's window is changed. Rendering happens on the shared
/// render thread; this class is created and resized on the UI thread.
/// </summary>
public sealed class GlassWindow : NativeWindow
{
    private const string ClassName = "DZAWinMac.GlassWindow";

    private readonly GlassDevice _device;
    private readonly GlassPipeline _pipeline;
    private readonly IGlassContent _content;
    private readonly IDiagnosticLog _log;
    private readonly Lock _renderLock = new();
    private IDCompositionTarget? _target;
    private IDCompositionVisual? _visual;
    private IDXGISwapChain1? _swapChain;
    private ID3D11RenderTargetView? _rtv;
    private GlassWindowOptions _options;
    private bool _visible;
    private bool _trackingMouse;
    private bool _dark;

    public GlassWindow(GlassDevice device, GlassPipeline pipeline, IGlassContent content,
        GlassWindowOptions options, bool dark, IDiagnosticLog log)
    {
        _device = device;
        _pipeline = pipeline;
        _content = content;
        _options = options;
        _dark = dark;
        _log = log;

        // Display surfaces (Dock, menu bar) never take focus. Surfaces with a text field (Spotlight, settings) must be activatable.
        var exStyle = WINDOW_EX_STYLE.WS_EX_NOREDIRECTIONBITMAP | WINDOW_EX_STYLE.WS_EX_TOPMOST | WINDOW_EX_STYLE.WS_EX_TOOLWINDOW;
        if (!options.Activatable)
        {
            exStyle |= WINDOW_EX_STYLE.WS_EX_NOACTIVATE;
        }
        CreateNative(ClassName, WINDOW_STYLE.WS_POPUP, exStyle, options.X, options.Y, options.Width, options.Height);

        if (options.ExcludeFromCapture)
        {
            // Prevents the desktop sampler from seeing our own glass (no feedback loop). Trade-off: while
            // sampling is enabled our overlays are also absent from screenshots/screen shares.
            if (!PInvoke.SetWindowDisplayAffinity(Handle, WINDOW_DISPLAY_AFFINITY.WDA_EXCLUDEFROMCAPTURE))
            {
                log.Warn("glass", $"SetWindowDisplayAffinity failed (Win32 error {Marshal.GetLastWin32Error()}).");
            }
        }

        CreateSurface(options.Width, options.Height);
    }

    public bool IsVisible => _visible;
    public bool Dark { get => _dark; set { _dark = value; } }
    public BackdropMode Backdrop { get => _options.Backdrop; set { lock (_renderLock) { _options = _options with { Backdrop = value }; } } }

    public GlassComplexity Complexity { get => _options.Complexity; set { lock (_renderLock) { _options = _options with { Complexity = value }; } } }

    /// <summary>Changes whether our window is hidden from screenshots/screen sharing and desktop capture.</summary>
    public void SetExcludeFromCapture(bool exclude)
    {
        lock (_renderLock)
        {
            _options = _options with { ExcludeFromCapture = exclude };
        }
        if (!PInvoke.SetWindowDisplayAffinity(Handle,
                exclude ? WINDOW_DISPLAY_AFFINITY.WDA_EXCLUDEFROMCAPTURE : WINDOW_DISPLAY_AFFINITY.WDA_NONE))
        {
            _log.Warn("glass", $"SetWindowDisplayAffinity failed (Win32 error {Marshal.GetLastWin32Error()}).");
        }
    }

    /// <summary>Raised on the UI thread when an activatable window loses keyboard focus (the user clicked elsewhere).</summary>
    public event Action? Deactivated;

    /// <summary>Brings an activatable window to the foreground with keyboard focus.</summary>
    public void Activate()
    {
        PInvoke.SetForegroundWindow(Handle);
        PInvoke.SetFocus(Handle);
    }

    /// <summary>Raised on the UI thread when a frame is needed (pointer activity).</summary>
    public event Action? FrameRequested;

    public void Show()
    {
        _visible = true;
        PInvoke.SetWindowPos(Handle, HWND.HWND_TOPMOST, _options.X, _options.Y, _options.Width, _options.Height,
            SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE | SET_WINDOW_POS_FLAGS.SWP_SHOWWINDOW);
        FrameRequested?.Invoke();
    }

    public void Hide()
    {
        _visible = false;
        PInvoke.ShowWindow(Handle, SHOW_WINDOW_CMD.SW_HIDE);
    }

    /// <summary>Changes the user-adjustable look (refraction, blur, transparency) without recreating anything.</summary>
    public void Tune(float refraction, float blur, float transparency)
    {
        lock (_renderLock)
        {
            _options = _options with { RefractionStrength = refraction, BlurStrength = blur, Transparency = transparency };
        }
        FrameRequested?.Invoke();
    }

    /// <summary>The current options with a new position (size unchanged).</summary>
    public GlassWindowOptions CurrentOptionsWithPosition(int x, int y) => _options with { X = x, Y = y };

    /// <summary>Moves/resizes the window (e.g. after a display change) keeping it on a valid monitor.</summary>
    public void SetBounds(GlassWindowOptions options)
    {
        lock (_renderLock)
        {
            var resize = options.Width != _options.Width || options.Height != _options.Height;
            _options = options;
            PInvoke.SetWindowPos(Handle, HWND.HWND_TOPMOST, options.X, options.Y, options.Width, options.Height,
                SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
            if (resize && _swapChain is not null)
            {
                _rtv?.Dispose();
                _rtv = null;
                _swapChain.ResizeBuffers(0, (uint)options.Width, (uint)options.Height, Format.Unknown, SwapChainFlags.None);
                CreateRenderTarget();
            }
        }
        FrameRequested?.Invoke();
    }

    /// <summary>Draws one frame. Render thread only. Returns true while animation needs more frames.</summary>
    internal bool RenderFrame(double dt, double time, ID3D11ShaderResourceView? backdropView, int backdropWidth, int backdropHeight,
        ID3D11ShaderResourceView? wallpaperView = null, int wallpaperWidth = 0, int wallpaperHeight = 0)
    {
        lock (_renderLock)
        {
            if (!_visible || _swapChain is null || _rtv is null)
            {
                return false;
            }

            _content.Atlas?.Flush(_device.Context);
            _content.Overlay?.Flush(_device.Context);

            var c = new GlassConstants();
            var again = _content.Update(dt, time, ref c);

            var mode = _options.Backdrop;
            ID3D11ShaderResourceView? srv = null;
            if (mode == BackdropMode.DesktopSample)
            {
                if (backdropView is null)
                {
                    mode = BackdropMode.ReducedTint;   // no frame yet: never show a fake backdrop over real windows
                }
                else
                {
                    srv = backdropView;
                }
            }

            var shaderMode = (float)mode;
            if (mode == BackdropMode.WallpaperImage)
            {
                if (wallpaperView is null)
                {
                    mode = BackdropMode.OwnWallpaper;   // not loaded yet (or no wallpaper image): the procedural stand-in
                    shaderMode = 0f;
                }
                else
                {
                    srv = wallpaperView;
                    backdropWidth = wallpaperWidth;
                    backdropHeight = wallpaperHeight;
                    shaderMode = 1f;   // "sampled texture" in the shader
                }
            }

            c.ViewSize = new System.Numerics.Vector2(_options.Width, _options.Height);
            c.MonitorSize = srv is not null
                ? new System.Numerics.Vector2(backdropWidth, backdropHeight)
                : new System.Numerics.Vector2(_options.MonitorWidth, _options.MonitorHeight);
            c.WindowOrigin = new System.Numerics.Vector2(_options.X - _options.MonitorLeft, _options.Y - _options.MonitorTop);
            c.TimeSeconds = (float)time;
            c.Dark = _dark ? 1f : 0f;
            c.Refraction = _options.RefractionStrength;
            // Content may scale blur / transparency (a frosted full-screen launcher); 0 means "not set".
            c.BlurLod = 2.5f * _options.BlurStrength * (c.BlurLod > 0 ? c.BlurLod : 1f);
            c.Transparency = _options.Transparency * (c.Transparency > 0 ? c.Transparency : 1f);
            c.BackdropMode = shaderMode;
            c.Complexity = (float)_options.Complexity;
            if (_options.Complexity == GlassComplexity.Performance)
            {
                c.Dispersion = 0f;
            }

            var ctx = _device.Context;
            ctx.UpdateSubresource(in c, _pipeline.Constants);
            ctx.OMSetRenderTargets(_rtv);
            ctx.RSSetViewport(0, 0, _options.Width, _options.Height);
            ctx.ClearRenderTargetView(_rtv, new Vortice.Mathematics.Color4(0f, 0f, 0f, 0f));
            ctx.IASetPrimitiveTopology(Vortice.Direct3D.PrimitiveTopology.TriangleList);
            ctx.VSSetShader(_pipeline.VertexShader);
            ctx.PSSetShader(_pipeline.PixelShader);
            ctx.PSSetConstantBuffer(0, _pipeline.Constants);
            ctx.PSSetShaderResource(0, srv!);
            ctx.PSSetShaderResource(1, _content.Atlas?.View!);
            ctx.PSSetShaderResource(2, _content.Overlay?.View!);
            ctx.PSSetSampler(0, _pipeline.Sampler);
            ctx.Draw(3, 0);
            ctx.PSSetShaderResource(0, null!);
            ctx.PSSetShaderResource(1, null!);
            ctx.PSSetShaderResource(2, null!);
            _swapChain.Present(0, PresentFlags.None);
            return again;
        }
    }

    internal override LRESULT OnMessage(HWND hwnd, uint msg, WPARAM wParam, LPARAM lParam)
    {
        switch (msg)
        {
            case var m when m == PInvoke.WM_MOUSEACTIVATE:
                // Display surfaces never steal focus from the user's app; text surfaces take it when clicked.
                return (LRESULT)(nint)(_options.Activatable ? 1 /* MA_ACTIVATE */ : PInvoke.MA_NOACTIVATE);

            case var m when m == PInvoke.WM_CHAR:
                _content.KeyChar((char)wParam.Value);
                FrameRequested?.Invoke();
                return (LRESULT)0;

            case var m when m == PInvoke.WM_KEYDOWN:
                _content.KeyDown((int)wParam.Value);
                FrameRequested?.Invoke();
                return (LRESULT)0;

            case var m when m == PInvoke.WM_KILLFOCUS:
                if (_options.Activatable)
                {
                    Deactivated?.Invoke();
                }
                return (LRESULT)0;

            case var m when m == PInvoke.WM_MOUSEWHEEL:
                _content.PointerWheel((short)((wParam.Value >> 16) & 0xFFFF));
                FrameRequested?.Invoke();
                return (LRESULT)0;

            case var m when m == PInvoke.WM_NCHITTEST:
            {
                // Transparent parts of the window (shadow, space above the Dock) must not swallow clicks meant for other apps.
                var sx = (short)(lParam.Value & 0xFFFF) - _options.X;
                var sy = (short)((lParam.Value >> 16) & 0xFFFF) - _options.Y;
                return _content.HitTest(sx, sy) ? (LRESULT)1 /* HTCLIENT */ : (LRESULT)(-1) /* HTTRANSPARENT */;
            }

            case var m when m == PInvoke.WM_ERASEBKGND:
                return (LRESULT)1;

            case var m when m == PInvoke.WM_MOUSEMOVE:
                if (!_trackingMouse)
                {
                    var track = new TRACKMOUSEEVENT
                    {
                        cbSize = (uint)Marshal.SizeOf<TRACKMOUSEEVENT>(),
                        dwFlags = TRACKMOUSEEVENT_FLAGS.TME_LEAVE,
                        hwndTrack = hwnd,
                    };
                    _trackingMouse = PInvoke.TrackMouseEvent(ref track);
                }
                _content.PointerMoved((short)(lParam.Value & 0xFFFF), (short)((lParam.Value >> 16) & 0xFFFF));
                FrameRequested?.Invoke();
                return (LRESULT)0;

            case var m when m == PInvoke.WM_LBUTTONDOWN:
                PInvoke.SetCapture(hwnd);   // keep receiving the drag even if the pointer leaves the window
                _content.PointerDown((short)(lParam.Value & 0xFFFF), (short)((lParam.Value >> 16) & 0xFFFF), PointerButton.Left);
                FrameRequested?.Invoke();
                return (LRESULT)0;

            case var m when m == PInvoke.WM_LBUTTONUP:
                PInvoke.ReleaseCapture();
                _content.PointerUp((short)(lParam.Value & 0xFFFF), (short)((lParam.Value >> 16) & 0xFFFF), PointerButton.Left);
                FrameRequested?.Invoke();
                return (LRESULT)0;

            case var m when m == PInvoke.WM_RBUTTONUP:
                _content.PointerUp((short)(lParam.Value & 0xFFFF), (short)((lParam.Value >> 16) & 0xFFFF), PointerButton.Right);
                return (LRESULT)0;

            case var m when m == PInvoke.WM_MOUSELEAVE:
                _trackingMouse = false;
                _content.PointerLeft();
                FrameRequested?.Invoke();
                return (LRESULT)0;
        }
        return base.OnMessage(hwnd, msg, wParam, lParam);
    }

    private void CreateSurface(int width, int height)
    {
        var desc = new SwapChainDescription1
        {
            Width = (uint)width,
            Height = (uint)height,
            Format = Format.B8G8R8A8_UNorm,
            Stereo = false,
            SampleDescription = new SampleDescription(1, 0),
            BufferUsage = Usage.RenderTargetOutput,
            BufferCount = 2,
            Scaling = Scaling.Stretch,
            SwapEffect = SwapEffect.FlipSequential,
            AlphaMode = AlphaMode.Premultiplied,
        };
        _swapChain = _device.Factory.CreateSwapChainForComposition(_device.Device, desc, null);
        _device.Composition.CreateTargetForHwnd(HandleValue, true, out var target);
        _target = target;
        _visual = _device.Composition.CreateVisual();
        _visual.SetContent(_swapChain);
        _target.SetRoot(_visual);
        _device.Composition.Commit();
        CreateRenderTarget();
        _log.Info("glass", $"Glass window created ({width}x{height}).");
    }

    private void CreateRenderTarget()
    {
        using var backBuffer = _swapChain!.GetBuffer<ID3D11Texture2D>(0);
        _rtv = _device.Device.CreateRenderTargetView(backBuffer);
    }

    protected override void OnDestroyed()
    {
        _rtv?.Dispose();
        _swapChain?.Dispose();
        _visual?.Dispose();
        _target?.Dispose();
        base.OnDestroyed();
    }
}
