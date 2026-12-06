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
        var projection = Renderer.WeatherProjection(camera, out var top);
        Vector3 Project(float x, float y, float z) => Vector3.Transform(new Vector3(x, y, z), projection);
        Assert.Equal(Vector3.Zero, Project(camera.X, top, camera.Z));
        Assert.Equal(1, Project(camera.X, top - Renderer.WeatherDepthRange, camera.Z).Z, 5);
        Assert.Equal(1, Project(camera.X + Renderer.WeatherDepthWidth / 2, top, camera.Z).X, 5);
        Assert.Equal(1, Project(camera.X, top, camera.Z + Renderer.WeatherDepthWidth / 2).Y, 5);
        Assert.True(Project(12, 4, -8).Z < Project(12, 0, -8).Z);
        Assert.Equal(projection, Renderer.WeatherProjection(camera + new Vector3(0.02f, 0.1f, -0.02f), out _));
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
