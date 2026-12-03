using System.Collections.Concurrent;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace DZA.Glass;

/// <summary>
/// A 512 x 512 GPU texture holding up to 16 application icons (4 x 4 slots of 128 x 128, premultiplied BGRA). Icons are
/// queued from any thread and copied to the GPU by the render thread. Only icon pixels of applications the user put in
/// the Dock (or that are running) are ever stored here, and only in GPU memory.
/// </summary>
public sealed class IconAtlas : IDisposable
{
    public const int SlotSize = 128;
    public const int Grid = 4;
    public const int Size = SlotSize * Grid;
    public const int Slots = Grid * Grid;

    private readonly ID3D11Texture2D _texture;
    private readonly ConcurrentQueue<(int Slot, byte[]? Pixels)> _pending = new();

    public IconAtlas(GlassDevice device)
    {
        _texture = device.Device.CreateTexture2D(new Texture2DDescription
        {
            Width = Size,
            Height = Size,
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

    public ID3D11ShaderResourceView View { get; }

    /// <summary>Queues a 128 x 128 premultiplied BGRA icon for a slot (null clears it). Any thread.</summary>
    public void Set(int slot, byte[]? bgra)
    {
        if (slot is < 0 or >= Slots || (bgra is not null && bgra.Length != SlotSize * SlotSize * 4))
        {
            return;
        }
        _pending.Enqueue((slot, bgra));
    }

    /// <summary>Copies queued icons to the GPU. Render thread only.</summary>
    internal unsafe void Flush(ID3D11DeviceContext context)
    {
        var clear = new byte[SlotSize * SlotSize * 4];
        while (_pending.TryDequeue(out var item))
        {
            var x = item.Slot % Grid * SlotSize;
            var y = item.Slot / Grid * SlotSize;
            fixed (byte* p = item.Pixels ?? clear)
            {
                context.UpdateSubresource(_texture, 0, new Vortice.Mathematics.Box(x, y, 0, x + SlotSize, y + SlotSize, 1), (nint)p, SlotSize * 4, 0);
            }
        }
    }

    public void Dispose()
    {
        View.Dispose();
        _texture.Dispose();
    }
}
