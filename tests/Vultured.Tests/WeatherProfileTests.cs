using System.Numerics;
using Xunit;

namespace Vultured.Tests;

public class WeatherProfileTests
{
    private const float Frame = 1 / 60f;

    private static readonly WeatherProfile Mist = new() { CloudCoverage = 0.6f, FogDensity = 0.05f, Wetness = 0.3f, Puddles = 0.2f, SkyTint = new(0.8f, 0.9f, 1) };

    [Fact]
    public void A_profile_keeps_every_value_in_its_file()
    {
        var profile = new WeatherProfile
        {
            CloudCoverage = 0.7f, CloudDarkness = 0.6f, Clouds = WeatherClouds.Cumulus, Wind = new(4, -2), Gustiness = 0.4f, Rain = 0.5f, Snow = 0.1f,
            Wetness = 0.9f, Puddles = 0.6f, SnowCover = 0.2f, FogDensity = 0.03f, SunIntensity = 0.4f, SkyTint = new(0.9f, 0.7f, 0.5f), ExposureOffset = -0.5f,
            LightningRate = 6, Sounds = [new() { Clip = "Audio/rain.ogg", Volume = 0.8f, Bus = "Ambience" }],
        };
        var copy = WeatherProfile.Parse(profile.ToJson());
        Assert.Equal(profile.State, copy.State);
        Assert.Equal(profile.Sounds, copy.Sounds);
        Assert.Equal(profile.State, WeatherProfile.From(profile.State).State);
    }

    [Theory]
    [InlineData("""{ "rain": 2 }""")]
    [InlineData("""{ "fogDensity": -1 }""")]
    [InlineData("""{ "sounds": [ { "volume": 1 } ] }""")]
    [InlineData("not json")]
    public void A_broken_profile_is_refused(string json) => Assert.Throws<InvalidDataException>(() => WeatherProfile.Parse(json));

    [Theory]
    [InlineData(WeatherPreset.Clear)]
    [InlineData(WeatherPreset.Storm)]
    public void A_preset_is_a_profile_with_the_same_weather(WeatherPreset preset)
    {
        var weather = new WeatherSystem();
        weather.SetProfile(preset.ToString(), 0);
        Assert.Equal(WeatherState.For(preset), weather.Current);
        Assert.Equal(preset, weather.Preset);
        Assert.Equal(preset.ToString(), weather.Profile);
    }

    [Fact]
    public void A_script_blends_to_its_own_profile_and_hears_of_it()
    {
        var weather = new WeatherSystem();
        var heard = new List<string>();
        weather.Changing += change => heard.Add($"{change.From}>{change.To} {change.TransitionSeconds} {weather.Transitioning}");
        weather.Changed += change => heard.Add($"{change.To} is there");
        weather.Profiles.Register("Mist", Mist);
        weather.SetProfile("Mist", 2);
        weather.Update(1, Vector3.Zero);
        Assert.Equal(WeatherState.Blend(WeatherState.For(WeatherPreset.Clear), Mist.State, 0.5f), weather.Current);
        Assert.Equal(["Clear>Mist 2 True"], heard);
        weather.Update(1, Vector3.Zero);
        Assert.Equal(Mist.State, weather.Current);
        Assert.Equal(["Clear>Mist 2 True", "Mist is there"], heard);
        Assert.Throws<ArgumentException>(() => weather.SetProfile("Fog"));
    }

    [Fact]
    public void An_edited_profile_shows_at_once()
    {
        var weather = new WeatherSystem();
        weather.Profiles.Register("Mist", Mist);
        weather.SetProfile("Mist", 0);
        weather.Profiles.Register("Mist", Mist with { FogDensity = 0.2f });
        weather.Update(Frame, Vector3.Zero);
        Assert.Equal(0.2f, weather.Current.FogDensity);
    }

    [Fact]
    public void Queued_weather_follows_in_order()
    {
        var weather = new WeatherSystem { TransitionSeconds = 1 };
        weather.SetPreset(WeatherPreset.Rain);
        weather.Queue("Storm", afterSeconds: 2);
        weather.Queue("Clear", afterSeconds: 3, transitionSeconds: 0);
        Assert.Equal(["Storm", "Clear"], weather.Queued);
        Run(weather, 3.5f);
        Assert.Equal((WeatherPreset.Storm, true), (weather.Preset, weather.Transitioning));
        Run(weather, 3.4f);
        Assert.Equal((WeatherPreset.Storm, false), (weather.Preset, weather.Transitioning));
        Run(weather, 0.2f);
        Assert.Equal(WeatherState.For(WeatherPreset.Clear), weather.Current);
        weather.Queue("Rain", 1);
        weather.SetPreset(WeatherPreset.Snow, 0);
        Assert.Empty(weather.Queued);
    }

    [Fact]
    public void A_sequence_runs_through_its_weather_and_starts_again()
    {
        var weather = new WeatherSystem(WeatherPreset.Snow)
        {
            Schedule = new() { Entries = [Entry("Clear", 10, 2), Entry("Rain", 20, 4)] },
        };
        weather.Update(Frame, Vector3.Zero);
        // The scene starts with the first weather of the schedule.
        Assert.Equal(WeatherState.For(WeatherPreset.Clear), weather.Current);
        Run(weather, 12);
        Assert.Equal((WeatherPreset.Rain, true), (weather.Preset, weather.Transitioning));
        Run(weather, 17);
        Assert.Equal(WeatherState.For(WeatherPreset.Rain), weather.Current);
        Run(weather, 3);
        Assert.Equal(WeatherPreset.Clear, weather.Preset);
    }

    [Fact]
    public void The_forecast_tells_what_happens()
    {
        var schedule = new WeatherSchedule
        {
            Mode = WeatherScheduleMode.Random,
            Entries = [Entry("Clear", 20, 5, 40), Entry("Rain", 10, 5, 30), Entry("Snow", 15, 3, 25), Entry("Storm", 5, 1, 9) with { Weight = 0.2f }],
        };
        var weather = new WeatherSystem(seed: 9) { Schedule = schedule };
        weather.Update(Frame, Vector3.Zero);
        var ahead = weather.Upcoming(600);
        var states = Enumerable.Range(1, 60).Select(step => weather.Forecast(step * 10)).ToArray();
        Assert.True(ahead.Count > 15);
        Assert.Equal(4, ahead.Select(change => change.Profile).Distinct().Count());

        var happened = new List<(string, double)>();
        var time = 0.0;
        weather.Changing += change => happened.Add((change.To, time));
        for (var frame = 1; frame <= 600 * 60; frame++)
        {
            weather.Update(Frame, Vector3.Zero);
            time += Frame;
            if (frame % 600 != 0) continue;
            var told = states[frame / 600 - 1];
            Assert.Equal(told.Profile, weather.Profile);
            Assert.Equal(told.State.Rain, weather.Current.Rain, 0.01f);
            Assert.Equal(told.State.SnowCover, weather.Current.SnowCover, 0.01f);
        }
        Assert.Equal(ahead.Select(change => change.Profile), happened.Select(change => change.Item1));
        foreach (var (told, was) in ahead.Zip(happened)) Assert.Equal(told.StartsIn, was.Item2, 0.05);
        Assert.All(ahead.Zip(ahead.Skip(1)), pair => Assert.NotEqual(pair.First.Profile, pair.Second.Profile));

        var other = new WeatherSystem(seed: 10) { Schedule = schedule };
        Assert.NotEqual(ahead.Select(change => change.StartsIn), other.Upcoming(600).Select(change => change.StartsIn));
    }

    [Fact]
    public void The_day_decides_the_weather_of_a_day_schedule()
    {
        var scene = new Scene();
        scene.Rendering.TimeOfDay = new() { Hour = 5, Speed = 0.5 };
        var weather = scene.Weather = new WeatherSystem
        {
            Schedule = new() { Mode = WeatherScheduleMode.Day, Entries = [Entry("Clear", hour: 9), Entry("Snow", hour: 22), Entry("Rain", hour: 6)] },
        };
        weather.Update(Frame, Vector3.Zero);
        Assert.Equal(WeatherPreset.Snow, weather.Preset);
        Assert.Equal([("Rain", 2f), ("Clear", 8f), ("Snow", 34f)], weather.Upcoming(40).Select(change => (change.Profile, change.StartsIn)));

        scene.Rendering.TimeOfDay.Hour = 6;
        weather.Update(Frame, Vector3.Zero);
        Assert.Equal((WeatherPreset.Rain, true), (weather.Preset, weather.Transitioning));
        scene.Rendering.TimeOfDay.Speed = 0;
        Assert.Empty(weather.Upcoming(1000));
    }

    [Fact]
    public void A_script_overrides_the_schedule_until_it_lets_go()
    {
        var weather = new WeatherSystem { Schedule = new() { Entries = [Entry("Clear", 5, 1), Entry("Rain", 100, 1)] } };
        weather.Update(Frame, Vector3.Zero);
        weather.SetPreset(WeatherPreset.Storm, 0);
        Assert.True(weather.Overridden);
        Assert.Empty(weather.Upcoming(50));
        Run(weather, 10);
        Assert.Equal(WeatherPreset.Storm, weather.Preset);
        weather.ResumeSchedule(0);
        Assert.Equal(WeatherState.For(WeatherPreset.Rain), weather.Current);
        Assert.False(weather.Overridden);
        weather.Schedule = null;
        Assert.Equal(WeatherPreset.Rain, weather.Preset);
    }

    [Fact]
    public void A_wrong_schedule_is_refused()
    {
        var weather = new WeatherSystem();
        Assert.Throws<ArgumentException>(() => weather.Schedule = new());
        Assert.Throws<ArgumentException>(() => weather.Schedule = new() { Entries = [new() { MinSeconds = 0 }] });
        Assert.Throws<ArgumentException>(() => weather.Schedule = new() { Mode = WeatherScheduleMode.Random, Entries = [new() { Weight = 0 }] });
        Assert.Throws<ArgumentException>(() => weather.Schedule = new() { Mode = WeatherScheduleMode.Day, Entries = [new() { Hour = 24 }] });
    }

    [Fact]
    public void A_region_has_its_own_weather()
    {
        var scene = new Scene();
        var weather = scene.Weather = new WeatherSystem();
        var app = FluidTests.Services(scene);
        var valley = scene.CreateWeatherRegion("Valley", new(100, 0, 0), new() { Profile = "Rain", Size = new(40), BlendDistance = 10, TransitionSeconds = 4 });
        var peak = scene.CreateWeatherRegion("Peak", new(100, 10, 0), new() { Profile = "Snow", Shape = WeatherRegionShape.Sphere, Radius = 5, BlendDistance = 0, Priority = 1 });
        weather.Update(Frame, Vector3.Zero);

        Assert.Equal(WeatherState.For(WeatherPreset.Clear), weather.View);
        Assert.Equal(WeatherState.For(WeatherPreset.Rain), weather.At(new(100, -5, 0)));
        Assert.Equal(WeatherState.For(WeatherPreset.Snow), weather.At(new(100, 10, 0)));
        Assert.Equal(WeatherState.For(WeatherPreset.Rain).Rain / 2, weather.At(new(75, 0, 0)).Rain, 1e-4f);
        Assert.Null(weather.Region);

        var entered = new List<string?>();
        weather.RegionChanged += region => entered.Add(region?.Node.Name);
        weather.Update(Frame, new(100, -5, 0));
        Assert.Equal(WeatherState.For(WeatherPreset.Rain), weather.View);
        Assert.Equal(WeatherState.For(WeatherPreset.Clear), weather.Current);
        weather.Update(Frame, new(100, 10, 0));
        peak.Visible = false;
        weather.Update(Frame, new(100, 10, 0));
        Assert.Equal(["Valley", "Peak", "Valley"], entered);

        var region = app.GetWeatherRegion(valley)!;
        region.Settings = region.Settings with { Profile = "Storm" };
        weather.Update(2, new(100, 10, 0));
        Assert.Equal(WeatherState.Blend(WeatherState.For(WeatherPreset.Rain), WeatherState.For(WeatherPreset.Storm), 0.5f), region.Current);
        valley.Components = null;
        weather.Update(Frame, new(100, 10, 0));
        Assert.Equal(WeatherState.For(WeatherPreset.Clear), weather.View);
        Assert.Null(app.GetWeatherRegion(valley));
        Assert.Throws<ArgumentException>(() => scene.CreateWeatherRegion("Bad", default, new() { Radius = 0 }));
    }

    [Fact]
    public void The_shader_counts_a_region_as_the_script_does()
    {
        var scene = new Scene();
        var weather = scene.Weather = new WeatherSystem();
        var node = scene.CreateWeatherRegion("Box", new(3, 1, 2), new() { Size = new(8, 4, 6), BlendDistance = 5, Weight = 0.8f });
        node.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(0.7f, 0.2f, 0.1f);
        node.Transform.Scale = new(2, 1, 1.5f);
        foreach (var shape in Enum.GetValues<WeatherRegionShape>())
        {
            var region = node.Runtime.WeatherRegion!;
            region.Settings = region.Settings with { Shape = shape, Radius = 4 };
            weather.Update(Frame, Vector3.Zero);
            var regions = new GpuWeatherRegion[WeatherRendering.MaxRegions];
            Assert.Equal(1, WeatherRendering.Regions(weather, Vector3.Zero, regions));
            var gpu = regions[0];
            var random = new Random(3);
            for (var i = 0; i < 200; i++)
            {
                var at = new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle()) * 30 - new Vector3(12);
                Assert.Equal(region.WeightAt(at), gpu.WeightAt(at), 1e-4f);
            }
        }
    }

    [Fact]
    public void The_weather_moves_the_wind_and_the_exposure_where_the_camera_is()
    {
        var scene = new Scene();
        var weather = scene.Weather = new WeatherSystem();
        weather.Profiles.Register("Gale", new() { Wind = new(12, 0), Gustiness = 0.5f, ExposureOffset = 1 });
        scene.CreateWeatherRegion("Gale", new(50, 0, 0), new() { Profile = "Gale", Size = new(20), BlendDistance = 0 });
        weather.Update(Frame, new(50, 0, 0));
        Assert.Equal(new Vector3(12, 0, 0), scene.Wind.Mean);
        Assert.Equal(0.5f, scene.Wind.Gusts.X);
        var app = FluidTests.Services(scene);
        Assert.Equal(scene.Rendering.Exposure * 2, app.GetBlendedPost(new(50, 0, 0)).Exposure, 1e-4f);
        Assert.Equal(scene.Rendering.Exposure, app.GetBlendedPost(Vector3.Zero).Exposure);
    }

    [Fact]
    public void Lightning_strikes_at_the_rate_of_the_profile()
    {
        var weather = new WeatherSystem(new WeatherProfile { LightningRate = 60 });
        var strikes = 0;
        for (var frame = 0; frame < 60 * 60; frame++)
        {
            weather.Update(Frame, Vector3.Zero);
            strikes += weather.PendingThunder.Count;
            weather.PendingThunder.Clear();
        }
        Assert.InRange(strikes, 45, 75);
    }

    [Fact]
    public void The_sounds_fade_with_the_weather()
    {
        var scene = new Scene();
        var weather = scene.Weather = new WeatherSystem();
        weather.Profiles.Register("Wet", new() { Sounds = [new() { Clip = "rain.wav", Volume = 0.5f }] });
        weather.Profiles.Register("Windy", new() { Sounds = [new() { Clip = "wind.wav" }] });
        weather.SetProfile("Wet", 2);
        weather.Update(1, Vector3.Zero);
        Assert.Equal(("rain.wav", 0.5f), Sound(Assert.Single(Playing(weather))));
        weather.Update(1, Vector3.Zero);
        scene.CreateWeatherRegion("Ridge", Vector3.Zero, new() { Profile = "Windy", Size = new(10), BlendDistance = 10 });
        weather.Update(Frame, new(7.5f, 0, 0));
        Assert.Equal([("rain.wav", 0.25f), ("wind.wav", 0.75f)], Playing(weather).Select(Sound).Order());

        static List<(WeatherSound, float)> Playing(WeatherSystem weather)
        {
            var found = new List<(WeatherSound, float)>();
            weather.Sounds(found);
            return found;
        }

        static (string, float) Sound((WeatherSound Sound, float Share) playing) => (playing.Sound.Clip, MathF.Round(playing.Share, 4));
    }

    [Fact]
    public void A_scene_keeps_its_profile_schedule_regions_and_cloud_shadows()
    {
        var scene = new Scene { ResolveWeatherProfile = _ => Mist };
        scene.Lighting = scene.Lighting with { CloudShadowStrength = 0.7f, CloudShadowSoftness = 40 };
        scene.Weather = new WeatherSystem(seed: 5) { TransitionSeconds = 8, Schedule = new() { Loop = false, Entries = [Entry("Clear", 5, 1)] } };
        scene.Weather.SetProfile("Weather/Mist.weather", 0);
        var settings = new WeatherRegionSettings { Profile = "Snow", Shape = WeatherRegionShape.Sphere, Radius = 12, Priority = 2 };
        scene.CreateWeatherRegion("Peak", new(1, 2, 3), settings);

        var copy = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);
        Assert.Equal(("Weather/Mist.weather", 5, 8f), (copy.Weather!.Profile, copy.Weather.Seed, copy.Weather.TransitionSeconds));
        Assert.Equal(scene.Weather.Schedule, copy.Weather.Schedule);
        Assert.Equal(settings, Assert.Single(copy.Root.Children).Components!.WeatherRegion);
        Assert.Equal((0.7f, 40f), (copy.Lighting.CloudShadowStrength, copy.Lighting.CloudShadowSoftness));
        // A scene drawn before anyone can read assets waits for them.
        copy.Weather.Schedule = null;
        copy.Weather.Refresh(Vector3.Zero);
        Assert.Equal(WeatherState.For(WeatherPreset.Clear), copy.Weather.Current);
        copy.ResolveWeatherProfile = _ => Mist;
        copy.Weather.Refresh(Vector3.Zero);
        Assert.Equal(Mist.State, copy.Weather.Current);
    }

    [Fact]
    public void A_scene_saved_before_profiles_keeps_its_weather()
    {
        var scene = new Scene { Weather = new WeatherSystem(WeatherPreset.Rain, 42) };
        var json = SceneSerializer.Save(scene);
        // Nothing new is written for a scene that uses none of it.
        Assert.DoesNotContain("schedule", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("cloudShadow", json, StringComparison.OrdinalIgnoreCase);
        var copy = SceneSerializer.Load(json, _ => null, _ => null);
        Assert.Equal(WeatherState.For(WeatherPreset.Rain), copy.Weather!.Current);
        Assert.Equal(0, copy.Lighting.CloudShadowStrength);
    }

    private static WeatherScheduleEntry Entry(string profile, float seconds = 60, float transition = 2, float? longest = null, float hour = 0) =>
        new() { Profile = profile, MinSeconds = seconds, MaxSeconds = longest ?? seconds, TransitionSeconds = transition, Hour = hour };

    private static void Run(WeatherSystem weather, float seconds)
    {
        for (var frame = 0; frame < MathF.Round(seconds * 60); frame++) weather.Update(Frame, Vector3.Zero);
    }

    [Fact]
    public void A_profile_that_is_missing_stays_the_one_the_scene_names()
    {
        var scene = new Scene { Weather = new WeatherSystem("Weather/Mist.weather", 5) };
        scene.ResolveWeatherProfile = _ => throw new FileNotFoundException("gone");
        // The editor draws it, and saves it.
        scene.Weather.Refresh(Vector3.Zero);
        scene.Weather.Update(Frame, Vector3.Zero);
        var copy = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);
        Assert.Equal("Weather/Mist.weather", copy.Weather!.Profile);

        // Once the asset is back, or a script gives the name a meaning, it shows.
        scene.ResolveWeatherProfile = _ => Mist;
        scene.Weather.Profiles.Reload();
        scene.Weather.Refresh(Vector3.Zero);
        Assert.Equal(Mist.State, scene.Weather.Current);
        copy.ResolveWeatherProfile = _ => null;
        copy.Weather.Update(Frame, Vector3.Zero);
        copy.Weather.Profiles.Register("Weather/Mist.weather", Mist);
        copy.Weather.Update(Frame, Vector3.Zero);
        Assert.Equal(Mist.State, copy.Weather.Current);
    }

    [Fact]
    public void Weather_that_leaves_as_it_arrives_was_there_too()
    {
        var weather = new WeatherSystem();
        var heard = new List<string>();
        weather.Changing += change => heard.Add($"to {change.To}");
        weather.Changed += change => heard.Add($"at {change.To}");
        weather.SetProfile("Rain", 1);
        weather.Queue("Snow", 0, 1);
        for (var step = 0; step < 6; step++) weather.Update(0.5f, Vector3.Zero);
        Assert.Equal(["to Rain", "at Rain", "to Snow", "at Snow"], heard);
    }

    [Fact]
    public void A_script_may_set_the_weather_in_every_frame()
    {
        var weather = new WeatherSystem();
        var sounds = new List<(WeatherSound, float)>();
        for (var frame = 0; frame < 2000; frame++)
        {
            weather.SetPreset(frame % 2 == 0 ? WeatherPreset.Rain : WeatherPreset.Storm, 1);
            weather.Update(Frame, Vector3.Zero);
        }
        // A collection of another test in the middle of a call adds up to 8 KB to it, so the call that took least counts.
        var least = long.MaxValue;
        for (var call = 0; call < 20; call++)
        {
            var before = Garbage.Mark();
            weather.SetPreset(WeatherPreset.Rain, 1);
            least = Math.Min(least, Garbage.Since(before));
        }
        Assert.InRange(least, 0, 8_000);
        weather.Sounds(sounds);
        Assert.InRange(sounds.Count, 0, 16);
        weather.Update(1, Vector3.Zero);
        Assert.Equal(WeatherState.For(WeatherPreset.Rain), weather.Current);
    }

    [Fact]
    public void Weather_with_regions_makes_no_garbage()
    {
        var scene = new Scene();
        var weather = scene.Weather = new WeatherSystem(WeatherPreset.Rain);
        for (var index = 0; index < 4; index++) scene.CreateWeatherRegion("Peak", new(index * 10, 0, 0), new() { Profile = "Snow", Size = new(8) });
        var regions = new GpuWeatherRegion[WeatherRendering.MaxRegions];
        var sounds = new List<(WeatherSound, float)>();
        for (var frame = 0; frame < 30; frame++) Step();
        var before = Garbage.Mark();
        for (var frame = 0; frame < 100; frame++) Step();
        Assert.Equal(0, Garbage.Since(before));

        void Step()
        {
            weather.Advance(Frame, Vector3.Zero);
            WeatherRendering.Regions(weather, Vector3.Zero, regions);
            WeatherRendering.Peak(weather);
            weather.Sounds(sounds);
        }
    }
}
