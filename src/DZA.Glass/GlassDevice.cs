using DZA.Core.Logging;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;

namespace DZA.Glass;

/// <summary>
/// Owns the Direct3D 11 device, the DXGI factory and the DirectComposition device shared by every glass
/// surface. The adapter is chosen to be the GPU that actually drives the target monitor so that desktop
/// duplication (which requires same-adapter devices) works on hybrid-graphics laptops.
/// </summary>
public sealed class GlassDevice : IDisposable
{
    private GlassDevice(
        ID3D11Device device, ID3D11DeviceContext context, IDXGIFactory2 factory, IDXGIDevice dxgiDevice,
        IDCompositionDevice dcomp, FeatureLevel featureLevel, string adapterName, bool isSoftware)
    {
        Device = device;
        Context = context;
        Factory = factory;
        DxgiDevice = dxgiDevice;
        Composition = dcomp;
        FeatureLevel = featureLevel;
        AdapterName = adapterName;
        IsSoftware = isSoftware;
    }

    public ID3D11Device Device { get; }
    public ID3D11DeviceContext Context { get; }
    public IDXGIFactory2 Factory { get; }
    public IDXGIDevice DxgiDevice { get; }
    public IDCompositionDevice Composition { get; }
    public FeatureLevel FeatureLevel { get; }
    public string AdapterName { get; }

    /// <summary>True when running on the WARP software rasteriser (no usable GPU). Glass drops to Reduced.</summary>
    public bool IsSoftware { get; }

    public static GlassDevice Create(nint monitorHandle, IDiagnosticLog log)
    {
        var factory = DXGI.CreateDXGIFactory1<IDXGIFactory2>();
        IDXGIAdapter1? adapter = FindAdapterForMonitor(factory, monitorHandle);
        FeatureLevel[] levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0];
        const DeviceCreationFlags Flags = DeviceCreationFlags.BgraSupport;

        ID3D11Device device;
        ID3D11DeviceContext context;
        FeatureLevel level;
        var software = false;

        var hr = D3D11.D3D11CreateDevice(adapter, adapter is null ? DriverType.Hardware : DriverType.Unknown,
            Flags, levels, out device!, out level, out context!);
        if (hr.Failure)
        {
            log.Warn("glass", $"Hardware D3D11 device failed (0x{hr.Code:X8}); falling back to WARP software rendering.");
            hr = D3D11.D3D11CreateDevice(null, DriverType.Warp, Flags, levels, out device!, out level, out context!);
            software = true;
            if (hr.Failure)
            {
                factory.Dispose();
                throw new InvalidOperationException($"Could not create any Direct3D 11 device (0x{hr.Code:X8}).");
            }
        }

        // Surfaces are resized on the UI thread while the render thread draws.
        using (var mt = device.QueryInterfaceOrNull<ID3D11Multithread>())
        {
            mt?.SetMultithreadProtected(true);
        }

        var dxgiDevice = device.QueryInterface<IDXGIDevice>();
        var dcomp = DComp.DCompositionCreateDevice<IDCompositionDevice>(dxgiDevice);

        if (!software && adapter is not null)
        {
            // The "Microsoft Basic Render Driver" (WARP) shows up as an ordinary adapter on machines without a GPU driver.
            var d = adapter.Description1;
            software = d.Flags.HasFlag(AdapterFlags.Software) || d.VendorId == 0x1414;
        }
        var name = software && adapter is null ? "WARP (software)" : (adapter?.Description1.Description ?? "default adapter");
        adapter?.Dispose();
        log.Info("glass", $"Direct3D device ready: adapter '{name}', feature level {level}.");
        return new GlassDevice(device, context, factory, dxgiDevice, dcomp, level, name, software);
    }

    /// <summary>Finds the output (and thus adapter) that owns the given HMONITOR, or null if not found.</summary>
    internal static IDXGIAdapter1? FindAdapterForMonitor(IDXGIFactory2 factory, nint monitor)
    {
        for (uint a = 0; factory.EnumAdapters1(a, out var adapter).Success; a++)
        {
            for (uint o = 0; adapter.EnumOutputs(o, out var output).Success; o++)
            {
                var match = output.Description.Monitor == monitor;
                output.Dispose();
                if (match)
                {
                    return adapter;
                }
            }
            adapter.Dispose();
        }
        return null;
    }

    public void Dispose()
    {
        Composition.Dispose();
        DxgiDevice.Dispose();
        Context.Dispose();
        Device.Dispose();
        Factory.Dispose();
    }
}
