using System.Numerics;
using System.Text.Json;
using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>Weather profiles in a project: the tools that write them, what names them and what a build carries. Then the map of the cloud shadows.</summary>
public sealed class WeatherEditingTests : IDisposable
{
    private readonly string _path = Directory.CreateTempSubdirectory("vultured-weather-editing-").FullName;
    private readonly Workspace _project;
    private readonly ProjectAssets _assets;

    public WeatherEditingTests()
    {
        _project = new Workspace(_path);
        _project.Initialize("Weather", demo: false);
        _project.CreateScene("Level", demo: false);
        _assets = new ProjectAssets(_project.Assets);
        File.WriteAllBytes(Path.Combine(_project.Assets, "rain.wav"), Convert.FromBase64String("UklGRiYAAABXQVZFZm10IBAAAAABAAEAQB8AAIA+AAACABAAZGF0YQIAAAAAAA=="));
    }

    public void Dispose() => Directory.Delete(_path, recursive: true);

    private async Task<JsonElement> Call(string tool, object args) =>
        JsonSerializer.SerializeToElement(await new EditorTools(_project).Execute(tool, JsonSerializer.SerializeToElement(args), default), Workspace.Json);

    private Task<JsonElement> Drizzle() => Call("weather_profile_set", new
    {
        asset = "Sky/Drizzle.weather", from = "Rain",
        settings = new { rain = 0.25, clouds = "Layered", skyTint = new { x = 1, y = 0.9, z = 0.8 }, sounds = new[] { new { clip = "rain.wav", volume = 0.6 } } },
    });

    private async Task<string> Level()
    {
        await Drizzle();
        var id = (await Call("node_add", new { scene = "Level", name = "Valley" })).GetProperty("changed").GetProperty("id").GetString()!;
        await Call("component_set", new { scene = "Level", nodeId = id, component = "weatherRegion", settings = new { profile = "Sky/Drizzle.weather", radius = 30, shape = "Sphere" } });
        await Call("weather_set", new
        {
            scene = "Level", profile = "Sky/Drizzle.weather", seed = 5,
            schedule = new { mode = "Sequence", entries = new object[] { new { profile = "Clear", minSeconds = 20, maxSeconds = 20 }, new { profile = "Sky/Drizzle.weather", minSeconds = 30, maxSeconds = 30 } } },
        });
        return id;
    }

    [Fact]
    public async Task The_tools_make_a_profile_change_part_of_it_and_refuse_what_is_wrong()
    {
        await Drizzle();
        await Call("weather_profile_set", new { asset = "Sky/Drizzle.weather", settings = new { snow = 0.5 } });
        var profile = _assets.ReadWeatherProfile("Sky/Drizzle.weather");
        Assert.Equal((0.25f, 0.5f, WeatherClouds.Layered, WeatherProfile.From(WeatherPreset.Rain).Wetness), (profile.Rain, profile.Snow, profile.Clouds, profile.Wetness));
        Assert.Equal((new Vector3(1, 0.9f, 0.8f), "rain.wav", 0.6f, AudioMixer.SfxBus), (profile.SkyTint, Assert.Single(profile.Sounds).Clip, profile.Sounds[0].Volume, profile.Sounds[0].Bus));

        await Assert.ThrowsAnyAsync<Exception>(() => Call("weather_profile_set", new { asset = "Sky/Drizzle.weather", settings = new { rain = 2 } }));
        await Assert.ThrowsAnyAsync<Exception>(() => Call("weather_profile_set", new { asset = "Sky/Drizzle.weather", settings = new { sounds = new[] { new { clip = "nothing.wav" } } } }));
        await Assert.ThrowsAnyAsync<Exception>(() => Call("weather_set", new { scene = "Level", profile = "Nothing.weather" }));
        Assert.Equal(0.25f, _assets.ReadWeatherProfile("Sky/Drizzle.weather").Rain);
    }

    [Fact]
    public async Task A_scene_gets_its_weather_and_tells_its_forecast()
    {
        await Level();
        var info = await Call("weather_read", new { scene = "Level" });
        Assert.Equal(("Sky/Drizzle.weather", 5), (info.GetProperty("profile").GetString(), info.GetProperty("seed").GetInt32()));
        Assert.Equal("Valley", Assert.Single(info.GetProperty("regions").EnumerateArray()).GetProperty("name").GetString());

        var forecast = await Call("weather_forecast", new { scene = "Level", seconds = 60 });
        Assert.Equal([("Clear", 0), ("Sky/Drizzle.weather", 20), ("Clear", 50)],
            forecast.EnumerateArray().Select(change => (change.GetProperty("profile").GetString()!, (int)MathF.Round(change.GetProperty("startsIn").GetSingle()))));

        await Call("weather_set", new { scene = "Level", schedule = (object?)null, profile = "Snow" });
        var weather = _project.Load("Level").Scene.Weather!;
        Assert.Equal((WeatherPreset.Snow, 5, null), (weather.Preset, weather.Seed, weather.Schedule));
        await Call("weather_set", new { scene = "Level", enabled = false });
        Assert.Null(_project.Load("Level").Scene.Weather);
    }

    [Fact]
    public async Task What_names_a_profile_or_its_sounds_follows_them_when_they_move()
    {
        await Level();
        _assets.NewFolder("", "Audio");
        _assets.MoveAsset("Sky/Drizzle.weather", "Mist.weather");
        _assets.MoveAsset("rain.wav", "Audio/rain.wav");

        var scene = _project.Load("Level").Scene;
        Assert.Equal("Mist.weather", scene.Weather!.Profile);
        Assert.Equal(["Clear", "Mist.weather"], scene.Weather.Schedule!.Entries.Select(entry => entry.Profile));
        Assert.Equal("Mist.weather", scene.Root.Find("Valley")!.Components!.WeatherRegion!.Profile);
        Assert.Equal("Audio/rain.wav", Assert.Single(_assets.ReadWeatherProfile("Mist.weather").Sounds).Clip);
        Assert.Empty(_assets.MissingReferences()); // Clear is a preset, not a file.
    }

    [Fact]
    public async Task A_build_carries_the_profiles_with_their_sounds()
    {
        await Drizzle();
        var shipped = BuildExport.Requested(_project, _assets, [_project.Load("Level")], [], []).ToArray();
        foreach (var key in new[] { "Sky/Drizzle.weather", "rain.wav" }) Assert.Contains(shipped, asset => asset.Key == key);
    }

    [Fact]
    public async Task The_environment_tool_sets_the_cloud_shadows()
    {
        await Call("environment_set", new { scene = "Level", cloudShadowStrength = 0.7, cloudShadowSoftness = 12 });
        var lighting = _project.Load("Level").Scene.Lighting;
        Assert.Equal((0.7f, 12f), (lighting.CloudShadowStrength, lighting.CloudShadowSoftness));
    }

    private sealed class ShadeScript : Behaviour
    {
        public override void Start() => Scene.Lighting = Scene.Lighting with { CloudShadowStrength = 0.8f, CloudShadowSoftness = 4 };
    }

    [Fact]
    public void A_script_switches_the_cloud_shadows_on()
    {
        var scene = new Scene();
        var app = FluidTests.Services(scene);
        Assert.Equal(default, Map(new(0, 2, 0)));

        using var scripts = new ScriptSession(scene, null!, app, null);
        scripts.Add(scene.Root, new ShadeScript());
        var map = Map(new(10, 2, 20));
        Assert.Equal((0.8f, 4f), (map.Map.X, map.Sun.Z));
        // The centre lies on the cloud base where the ray from the camera to the sun crosses it.
        Assert.Equal(new Vector2(10 + (300 - 2) * 0.75f, 20), new Vector2(map.Map.Z, map.Map.W));
        // Without clouds, and with the sun below the horizon, there is nothing to draw.
        Assert.Equal(default, CloudShadowMap.Create(scene.Lighting, new(0, 1, 300, 200), 0, new(0.6f, 0.8f, 0), 1, default));
        Assert.Equal(default, CloudShadowMap.Create(scene.Lighting, new(0.5f, 1, 300, 200), 0, new(1, 0, 0), 1, default));

        CloudShadowMap Map(Vector3 camera) => CloudShadowMap.Create(scene.Lighting, new(0.5f, 1, 300, 200), 0, new(0.6f, 0.8f, 0), 1, camera);
    }
}
