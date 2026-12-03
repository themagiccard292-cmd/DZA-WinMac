using Vortice.Direct3D11;
using Vortice.DXGI;

namespace DZA.Glass;

/// <summary>
/// A window-sized GPU texture of premultiplied BGRA pixels (UI text and glyphs rasterised on the CPU). The latest image
/// wins; it is copied to the GPU by the render thread. Stays in GPU memory; nothing is read back.
/// </summary>
public sealed class OverlayTexture : IDisposable
{
    private readonly ID3D11Texture2D _texture;
    private readonly Lock _gate = new();
    private byte[]? _pending;

    public OverlayTexture(GlassDevice device, int width, int height)
    {
        Width = width;
        Height = height;
        _texture = device.Device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource,
            CPUAccessFlags = CpuAccessFlags.None,
        });
        View = device.Device.CreateShaderResourceView(_texture);
    }

    public int Width { get; }
    public int Height { get; }
    public ID3D11ShaderResourceView View { get; }

    /// <summary>Queues a full image (Width x Height x 4 bytes). Any thread.</summary>
    public void Set(byte[] bgra)
    {
        if (bgra.Length != Width * Height * 4)
        {
            return;
        }
        lock (_gate)
        {
            _pending = (byte[])bgra.Clone();
        }
    }

    internal unsafe void Flush(ID3D11DeviceContext context)
    {
        byte[]? data;
        lock (_gate)
        {
            data = _pending;
            _pending = null;
        }
        if (data is null)
        {
            return;
        }
        fixed (byte* p = data)
        {
            context.UpdateSubresource(_texture, 0, new Vortice.Mathematics.Box(0, 0, 0, Width, Height, 1), (nint)p, (uint)(Width * 4), 0);
        }
    }

    public void Dispose()
    {
        View.Dispose();
        _texture.Dispose();
    }
}
