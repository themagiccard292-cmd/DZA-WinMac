using DZA.Core.Logging;
using Vortice.D3DCompiler;
using Vortice.Direct3D11;

namespace DZA.Glass;

/// <summary>Compiles the embedded HLSL at runtime and owns the pipeline objects shared by all surfaces.</summary>
public sealed class GlassPipeline : IDisposable
{
    private GlassPipeline(ID3D11VertexShader vs, ID3D11PixelShader ps, ID3D11SamplerState sampler, ID3D11Buffer constants)
    {
        VertexShader = vs;
        PixelShader = ps;
        Sampler = sampler;
        Constants = constants;
    }

    public ID3D11VertexShader VertexShader { get; }
    public ID3D11PixelShader PixelShader { get; }
    public ID3D11SamplerState Sampler { get; }
    public ID3D11Buffer Constants { get; }

    public static string LoadShaderSource()
    {
        var asm = typeof(GlassPipeline).Assembly;
        using var stream = asm.GetManifestResourceStream("Shaders.Glass.hlsl")
            ?? throw new InvalidOperationException("Embedded shader resource 'Shaders.Glass.hlsl' is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static GlassPipeline Create(GlassDevice device, IDiagnosticLog log)
    {
        var source = LoadShaderSource();
        var vsCode = Compile(source, "VSMain", "vs_5_0", log);
        var psCode = Compile(source, "PSMain", "ps_5_0", log);

        var vs = device.Device.CreateVertexShader(vsCode.Span);
        var ps = device.Device.CreatePixelShader(psCode.Span);
        var sampler = device.Device.CreateSamplerState(new SamplerDescription
        {
            Filter = Filter.MinMagMipLinear,
            AddressU = TextureAddressMode.Clamp,
            AddressV = TextureAddressMode.Clamp,
            AddressW = TextureAddressMode.Clamp,
            MaxLOD = float.MaxValue,
        });
        var cb = device.Device.CreateBuffer(new BufferDescription(
            GlassConstants.SizeInBytes, BindFlags.ConstantBuffer, ResourceUsage.Default));
        log.Info("glass", "Glass shaders compiled.");
        return new GlassPipeline(vs, ps, sampler, cb);
    }

    /// <summary>Compiles one entry point; throws with the full compiler message (line numbers) on failure.</summary>
    public static ReadOnlyMemory<byte> Compile(string source, string entry, string profile, IDiagnosticLog log)
    {
        try
        {
            return Compiler.Compile(source, entry, "Glass.hlsl", profile, ShaderFlags.OptimizationLevel3, EffectFlags.None);
        }
        catch (Exception ex)
        {
            log.Error("glass", $"HLSL compile of {entry} ({profile}) failed.", ex);
            throw new InvalidOperationException($"HLSL compile of {entry} failed: {ex.Message}", ex);
        }
    }

    public void Dispose()
    {
        Constants.Dispose();
        Sampler.Dispose();
        PixelShader.Dispose();
        VertexShader.Dispose();
    }
}
