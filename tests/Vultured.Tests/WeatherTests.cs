using System.Numerics;
using Vultured.Audio;

namespace Vultured.Tests;

public class WeatherTests
{
    [Fact]
    public void Preset_blends_all_controls_and_retargets_from_current_state()
    {
        var weather = new WeatherSystem(WeatherPreset.Clear);
        var clear = weather.Current;
        var rain = WeatherState.For(WeatherPreset.Rain);
        weather.SetPreset(WeatherPreset.Rain, 4);
        weather.Update(1, Vector3.Zero);
        var current = weather.Current;
        const float eased = 0.15625f;
        Assert.Equal(float.Lerp(clear.CloudCoverage, rain.CloudCoverage, eased), current.CloudCoverage);
        Assert.Equal(float.Lerp(clear.CloudDarkness, rain.CloudDarkness, eased), current.CloudDarkness);
        Assert.Equal(Vector2.Lerp(clear.Wind, rain.Wind, eased), current.Wind);
        Assert.Equal(float.Lerp(clear.Rain, rain.Rain, eased), current.Rain);
        Assert.Equal(0, current.Snow);
        Assert.Equal(float.Lerp(clear.Wetness, rain.Wetness, eased), current.Wetness);
        Assert.Equal(0, current.SnowCover);
        Assert.Equal(float.Lerp(clear.FogDensity, rain.FogDensity, eased), current.FogDensity);
        Assert.Equal(float.Lerp(clear.SunIntensity, rain.SunIntensity, eased), current.SunIntensity);

        weather.SetPreset(WeatherPreset.Snow, 2);
        Assert.Equal(current, weather.Current);
        weather.Update(1, Vector3.Zero);
        Assert.True(weather.Current is { Rain: > 0, Snow: > 0, SnowCover: > 0 });
        weather.Update(5, Vector3.Zero);
        Assert.Equal(WeatherState.For(WeatherPreset.Snow), weather.Current);
        weather.SetPreset(WeatherPreset.Clear, 0);
        Assert.Equal(clear, weather.Current);
        var previousOffset = weather.WindOffset;
        weather.Update(0.5f, Vector3.Zero);
        Assert.Equal(previousOffset + clear.Wind * 0.5f, weather.WindOffset);
    }

    [Fact]
    public void Depth_map_projects_roofs_before_ground_with_vulkan_depth()
    {
        var camera = new Vector3(11.25f, 4, -8.5f);
        var projection = WeatherRendering.Projection(camera, vulkan: true, out var top);
        Vector3 Project(float x, float y, float z) => Vector3.Transform(new Vector3(x, y, z), projection);
        Assert.Equal(Vector3.Zero, Project(camera.X, top, camera.Z));
        Assert.Equal(1, Project(camera.X, top - WeatherRendering.DepthRange, camera.Z).Z, 5);
        Assert.Equal(1, Project(camera.X + WeatherRendering.DepthWidth / 2, top, camera.Z).X, 5);
        Assert.Equal(1, Project(camera.X, top, camera.Z + WeatherRendering.DepthWidth / 2).Y, 5);
        Assert.True(Project(12, 4, -8).Z < Project(12, 0, -8).Z);
        Assert.Equal(projection, WeatherRendering.Projection(camera + new Vector3(0.02f, 0.1f, -0.02f), vulkan: true, out _));
    }

    [Fact]
    public void Web_occlusion_map_keeps_webgpu_y_and_the_desktop_footprint()
    {
        var camera = new Vector3(11.25f, 4, -8.5f);
        var web = WeatherRendering.Projection(camera, vulkan: false, out var top);
        var desktop = WeatherRendering.Projection(camera, vulkan: true, out var desktopTop);
        Assert.Equal(desktopTop, top);
        var far = new Vector3(camera.X, top, camera.Z + WeatherRendering.DepthWidth / 2);
        // WebGPU NDC has Y up, so the same world point lands on the opposite edge of clip space and the same texel row.
        Assert.Equal(-1, Vector3.Transform(far, web).Y, 5);
        Assert.Equal(1, Vector3.Transform(far, desktop).Y, 5);
        var ground = new Vector3(12, 0, -8);
        Assert.Equal(Vector3.Transform(ground, desktop).Z, Vector3.Transform(ground, web).Z, 6);
    }

    [Fact]
    public void Rain_dims_the_sun_and_sky_and_thickens_the_clouds_on_every_backend()
    {
        var lighting = FrameLighting.From(Lighting.Default with { CloudDensity = 1.2f, CloudThickness = 750 },
            new DirectionalLight(-Vector3.UnitY, new Vector3(2)));
        var weather = new WeatherSystem(WeatherPreset.Rain);
        var rain = weather.Current;
        var lit = WeatherRendering.Apply(in lighting, rain);
        Assert.Equal(rain.CloudCoverage, lit.CloudCoverage);
        Assert.Equal(1.2f * float.Lerp(0.8f, 1.65f, rain.CloudDarkness), lit.CloudDensity, 5);
        Assert.Equal(new Vector3(2 * rain.SunIntensity), lit.SunColor);
        Assert.Equal(lighting.SkyZenith * (1 - 0.38f * rain.CloudDarkness), lit.SkyZenith);
        Assert.Equal(rain.Wind, lit.WindVelocity);
        Assert.Equal(new Vector4(0.82f, 0, 0.88f, 0), WeatherRendering.Intensities(rain));
        Assert.True(WeatherRendering.Reaches(rain));
        Assert.False(WeatherRendering.Reaches(WeatherState.For(WeatherPreset.Clear)));
        weather.Update(2, Vector3.Zero);
        Assert.Equal(new Vector4(rain.Wind * 2, 2, rain.CloudDarkness), WeatherRendering.Drift(weather, 750));
    }

    [Fact]
    public void Rain_draws_streaks_and_splash_rings_with_four_droplets_each()
    {
        Assert.Equal([7790, 0, 533, 2132], WeatherRendering.PrecipitationCounts(WeatherState.For(WeatherPreset.Rain)));
        Assert.Equal([0, 0, 0, 0], WeatherRendering.PrecipitationCounts(WeatherState.For(WeatherPreset.Clear)));
        var snow = WeatherRendering.PrecipitationCounts(WeatherState.For(WeatherPreset.Snow));
        Assert.True(snow[1] > 0 && snow[0] == 0 && snow[2] == 0);
    }

    [Fact]
    public void Lightning_branches_from_its_trunk_and_queues_delayed_thunder()
    {
        var start = new Vector3(9, 80, 3);
        var end = new Vector3(5, 0, -4);
        var weather = new WeatherSystem();
        weather.Strike(start, end);

        Assert.Equal(start, weather.Bolt[0].Start);
        Assert.Equal(end, weather.Bolt[31].End);
        Assert.Equal(72, weather.Bolt.Count);
        for (var i = 32; i < 72; i += 8)
            Assert.Contains(weather.Bolt.Take(32), segment => segment.End == weather.Bolt[i].Start);
        Assert.Equal(end, Assert.Single(weather.PendingThunder));
        Assert.Equal(2, WeatherSystem.ThunderDelay(end, end + Vector3.UnitZ * 686));
        Assert.True(weather.Flash > 0);
        weather.Update(0.4f, Vector3.Zero);
        Assert.Equal(0, weather.Flash);
    }

    [Fact]
    public void Weather_round_trips_scene_settings()
    {
        var scene = new Scene { Weather = new WeatherSystem(WeatherPreset.Storm, 42) { TransitionSeconds = 5 } };
        var copy = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);
        var weather = Assert.IsType<WeatherSystem>(copy.Weather);
        Assert.Equal(WeatherPreset.Storm, weather.Preset);
        Assert.Equal(42, weather.Seed);
        Assert.Equal(5, weather.TransitionSeconds);
    }

    [Fact]
    public void Synthesized_thunder_is_pop_free_and_has_a_decay()
    {
        var thunder = WeatherThunder.Synthesize();
        Assert.Equal(1, thunder.Channels);
        Assert.Equal(4, thunder.Duration);
        Assert.Equal(0, thunder.Samples[0]);
        Assert.True(thunder.Samples.Max() > 2000);
        Assert.True(thunder.Samples.Take(thunder.SampleRate / 2).Sum(x => Math.Abs((long)x)) >
            thunder.Samples.TakeLast(thunder.SampleRate / 2).Sum(x => Math.Abs((long)x)) * 10);
        Assert.Equal(0, thunder.Samples[^1]);
    }
}
