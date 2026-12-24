using System.Text.Json;

namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private Operation[] WeatherTools() =>
    [
        Sync("weather_profile_read", "Read a .weather file, or a preset by name (Clear, Rain, Snow, Storm).", true, a =>
        {
            var name = a.Text("asset");
            return new { asset = name, profile = Enum.TryParse<WeatherPreset>(name, out var preset) ? WeatherProfile.From(preset) : Assets.ReadWeatherProfile(name) };
        }, [AssetPath()]),
        Sync("weather_profile_set", "Create or change a .weather file. Scenes, schedules and Weather regions name it.", false, a =>
        {
            using var locked = project.Lock();
            var key = a.Text("asset");
            var exists = File.Exists(Assets.TextureFile(key));
            var profile = exists ? Assets.ReadWeatherProfile(key) : WeatherProfile.From(a.TextOrNull("from") is { } from ? Enum.Parse<WeatherPreset>(from) : WeatherPreset.Clear);
            profile = Merge(profile, a.TryGetProperty("settings", out var settings) ? settings : null);
            Assets.WriteWeatherProfile(key, profile, overwrite: exists);
            return new { asset = key, profile };
        }, [Value("asset", $"Path relative to Assets, ending in {WeatherProfile.Extension}."),
            Value("from", "Preset a new profile starts from: Clear (default), Rain, Snow or Storm.", false),
            new Parameter("settings", "object", "cloudCoverage, cloudDarkness, clouds (Scene, Layered, Cumulus), wind {x, y}, gustiness, rain, snow, wetness, puddles, snowCover, fogDensity, "
                + "sunIntensity, skyTint {x, y, z}, exposureOffset in stops, lightningRate per minute, and sounds [{clip, volume, bus}], which replace the whole list.", false)]),
        Sync("weather_read", "Read the weather of a scene: its profile, seed, schedule and Weather regions.", true, a => WeatherInfo(project.Load(a.Text("scene")).Scene), [Scene()]),
        Change("weather_set", "Set the weather a scene starts with and what it does over time.", (scene, a) =>
        {
            if (a.Flag("enabled") == false) scene.Weather = null;
            else
            {
                var now = scene.Weather;
                var profile = a.TextOrNull("profile") ?? (now?.Profile is { Length: > 0 } key ? key : nameof(WeatherPreset.Clear));
                WeatherEditing.CheckProfile(profile, Assets);
                var schedule = !a.TryGetProperty("schedule", out var changes) ? now?.Schedule
                    : changes.ValueKind == JsonValueKind.Null ? null : Merge(now?.Schedule ?? new(), changes);
                schedule?.Validate();
                foreach (var entry in schedule?.Entries ?? []) WeatherEditing.CheckProfile(entry.Profile, Assets);
                var transition = a.Number("transitionSeconds") ?? now?.TransitionSeconds ?? 3;
                if (!(transition >= 0)) throw new ArgumentException("The transition cannot be negative.");
                scene.Weather = WeatherEditing.Create(profile, (int)(a.Number("seed") ?? now?.Seed ?? 127), transition, schedule);
            }
            return WeatherInfo(scene);
        }, [Flag("enabled", "False removes the weather.", false), Value("profile", "A preset, a .weather asset or a name that a script registers.", false),
            Number("transitionSeconds", "Seconds a change takes when nothing else says so."), Number("seed", "Decides lightning and what a random schedule picks."),
            new Parameter("schedule", "object", "mode (Sequence, Random, Day), loop, and entries [{profile, minSeconds, maxSeconds, weight, hour, transitionSeconds}], which replace the whole list. Null for none.", false)]),
        Sync("weather_forecast", "Read ahead what the schedule of a scene brings after it starts.", true, a =>
        {
            var scene = project.Load(a.Text("scene")).Scene;
            var weather = scene.Weather ?? throw new ArgumentException("The scene has no weather.");
            scene.ResolveWeatherProfile = Assets.ReadWeatherProfile;
            weather.Profiles.Reload();
            return weather.Upcoming(a.Number("seconds") ?? 600).Select(change => new { change.Profile, change.StartsIn, change.TransitionSeconds }).ToArray();
        }, [Scene(), Number("seconds", "How far to look; 600 by default.")]),
    ];

    private static object WeatherInfo(Scene scene) => scene.Weather is not { } weather ? new { enabled = false } : new
    {
        enabled = true, weather.Profile, weather.TransitionSeconds, weather.Seed, weather.Schedule,
        regions = SceneEditing.Traverse(scene.Root).Where(node => node.Components?.WeatherRegion is not null)
            .Select(node => new { node.Id, node.Name, settings = node.Components!.WeatherRegion }).ToArray(),
    };
}
