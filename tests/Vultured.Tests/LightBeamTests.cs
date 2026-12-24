using System.Numerics;

namespace Vultured.Tests;

public class LightBeamTests
{
    [Fact]
    public void A_script_sets_what_the_fog_scatters_of_a_light_and_how_finely_it_is_shadowed()
    {
        using var stage = new ForceStage();
        var spot = stage.Add("Spot", new() { SpotLight = new() { CastShadows = true } });
        var point = stage.Add("Point", new() { PointLight = new() { CastShadows = true } });
        var area = stage.Add("Area", new() { AreaLight = new() });
        stage.Scene.Rendering.Fog.Enabled = true;
        var script = stage.App.AddBehaviour<Beams>(spot);
        Assert.Equal((1f, 1f, 4f), Frame());

        script.Set(spot, 2.5f, FogBeamQuality.High);
        script.Set(point, 0, FogBeamQuality.High);
        Assert.Equal((2.5f, 0f, 8f), Frame());

        // The GPU never sees a value that would spoil the fog's history.
        script.Set(spot, float.NaN, FogBeamQuality.Off);
        script.Set(point, -3, FogBeamQuality.Off);
        Assert.Equal((0f, 0f, 0f), Frame());

        script.Set(area, 5, FogBeamQuality.Low);
        Assert.Equal(0, stage.App.GetLight(area)!.FogScattering);
        Assert.Equal(2, Frame().Samples);

        (float Spot, float Point, float Samples) Frame()
        {
            var gathered = new LightGather();
            gathered.Add(stage.Scene, sun: true);
            new FogHistory().Prepare(stage.Scene.Rendering.Fog, Matrix4x4.Identity, 0.1f, 100, 0, null, out var uniforms);
            return (LightPacking.Spot(gathered.Spots[0], -1).AxisA.W, LightPacking.Point(gathered.Points[0], -1).AxisA.W, uniforms.Jitter.W);
        }
    }

    private sealed class Beams : Behaviour
    {
        public void Set(Node light, float scattering, FogBeamQuality quality)
        {
            App.GetLight(light)!.FogScattering = scattering;
            Scene.Rendering.Fog.BeamQuality = quality;
        }
    }

    [Theory]
    [InlineData(FogBeamQuality.Off, 0)]
    [InlineData(FogBeamQuality.Low, 2)]
    [InlineData(FogBeamQuality.Medium, 2)]
    [InlineData(FogBeamQuality.High, 2)]
    public void A_quality_tier_with_half_the_fog_grid_takes_the_fewest_samples(FogBeamQuality quality, int samples) =>
        Assert.Equal(samples, FogMath.BeamSamples(quality, FogDetail.Half));
}
