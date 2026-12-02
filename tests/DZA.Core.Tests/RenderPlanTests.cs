using DZA.Core.Configuration;
using DZA.Core.Rendering;

namespace DZA.Core.Tests;

public class RenderPlanTests
{
    private static GlassConfig G(RenderingMode m, bool consent) => new() { Mode = m, DesktopSampling = consent };

    [Fact]
    public void Default_config_never_reads_desktop_pixels_and_is_visible_in_captures()
    {
        var plan = RenderPlan.Resolve(new GlassConfig(), softwareRendering: false);
        Assert.False(plan.SampleDesktop);
        Assert.False(plan.ExcludeFromCapture);
        Assert.Equal(RenderingMode.Compatibility, new GlassConfig().Mode);
    }

    [Fact]
    public void Maximum_fidelity_samples_only_with_consent()
    {
        var withConsent = RenderPlan.Resolve(G(RenderingMode.MaximumFidelity, true), false);
        Assert.True(withConsent.SampleDesktop);
        Assert.True(withConsent.ExcludeFromCapture);   // required to avoid the capture feedback loop
        Assert.Equal(BackdropKind.DesktopSample, withConsent.Backdrop);

        var noConsent = RenderPlan.Resolve(G(RenderingMode.MaximumFidelity, false), false);
        Assert.False(noConsent.SampleDesktop);
        Assert.False(noConsent.ExcludeFromCapture);
        Assert.Contains("permission", noConsent.Summary);
    }

    [Theory]
    [InlineData(RenderingMode.Compatibility)]
    [InlineData(RenderingMode.Performance)]
    public void Other_modes_never_sample_even_if_consent_flag_is_set(RenderingMode mode)
    {
        var plan = RenderPlan.Resolve(G(mode, true), false);
        Assert.False(plan.SampleDesktop);
        Assert.False(plan.ExcludeFromCapture);
        Assert.NotEqual(BackdropKind.DesktopSample, plan.Backdrop);
    }

    [Fact]
    public void Performance_is_cheapest_and_capped()
    {
        var plan = RenderPlan.Resolve(G(RenderingMode.Performance, false), false);
        Assert.Equal(ShaderTier.Performance, plan.Tier);
        Assert.Equal(RenderPlan.PerformanceFrameCap, plan.FrameRateCap);
    }

    [Theory]
    [InlineData(RenderingMode.MaximumFidelity)]
    [InlineData(RenderingMode.Compatibility)]
    [InlineData(RenderingMode.Performance)]
    public void Software_rendering_always_falls_back_to_tint_without_capture(RenderingMode mode)
    {
        var plan = RenderPlan.Resolve(G(mode, true), softwareRendering: true);
        Assert.Equal(BackdropKind.ReducedTint, plan.Backdrop);
        Assert.False(plan.SampleDesktop);
        Assert.False(plan.ExcludeFromCapture);
    }

    [Fact]
    public void Mode_round_trips_through_json_as_a_name()
    {
        var json = ConfigStore.Export(new AppConfig { Glass = new GlassConfig { Mode = RenderingMode.Performance } });
        Assert.Contains("\"Performance\"", json);
        Assert.True(ConfigStore.TryImport(json, out var back, out _));
        Assert.Equal(RenderingMode.Performance, back.Glass.Mode);
    }
}
