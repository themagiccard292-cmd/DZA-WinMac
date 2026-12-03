using Vortice.Direct3D11;
using Vortice.DXGI;

namespace DZA.Glass;

/// <summary>
/// The user's own wallpaper as a GPU texture with a mip chain (the glass blurs by sampling mips). It lives only in GPU memory.
/// Images are queued from any thread and uploaded by the render thread, which owns the immediate context.
/// </summary>
public sealed class WallpaperTexture : IDisposable
{
    private readonly GlassDevice _device;
    private readonly Lock _gate = new();
    private (byte[] Pixels, int Width, int Height)? _pending;
    private ID3D11Texture2D? _texture;
    private ID3D11ShaderResourceView? _view;

    public WallpaperTexture(GlassDevice device) => _device = device;

    public int Width { get; private set; }
    public int Height { get; private set; }
    public ID3D11ShaderResourceView? View => _view;

    public void Queue(byte[] bgra, int width, int height)
    {
        if (bgra.Length != width * height * 4)
        {
            return;
        }
        lock (_gate)
        {
            _pending = (bgra, width, height);
        }
    }

    internal unsafe void Flush()
    {
        var context = _device.Context;
        (byte[] Pixels, int Width, int Height)? next;
        lock (_gate)
        {
            next = _pending;
            _pending = null;
        }
        if (next is not { } image)
        {
            return;
        }
        _view?.Dispose();
        _texture?.Dispose();
        _texture = _device.Device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)image.Width,
            Height = (uint)image.Height,
            MipLevels = 0,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
            CPUAccessFlags = CpuAccessFlags.None,
            MiscFlags = ResourceOptionFlags.GenerateMips,
        });
        _view = _device.Device.CreateShaderResourceView(_texture);
        fixed (byte* p = image.Pixels)
        {
            context.UpdateSubresource(_texture, 0, new Vortice.Mathematics.Box(0, 0, 0, image.Width, image.Height, 1), (nint)p, (uint)(image.Width * 4), 0);
        }
        context.GenerateMips(_view);
        Width = image.Width;
        Height = image.Height;
    }

    public void Dispose()
    {
        _view?.Dispose();
        _texture?.Dispose();
        _view = null;
        _texture = null;
    }
}
