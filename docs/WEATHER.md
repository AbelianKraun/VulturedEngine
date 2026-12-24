# Weather

`Scene.Weather` is the weather of a scene: clouds, rain, snow, wet ground, fog, wind, light, lightning and sounds. Set it to null for none. Three things decide it:

- a **weather profile**: one weather with all its values. Clear, Rain, Snow and Storm are built in.
- a **schedule**: which profile comes when, with a forecast.
- **Weather regions**: places with a profile of their own, such as snow on a peak above a rainy valley.

## Weather profiles

A profile is a `.weather` file under `Assets/`, or a `WeatherProfile` that a script registers under a name.

| Value | Meaning |
| --- | --- |
| `CloudCoverage`, `CloudDarkness` | 0 to 1 |
| `Clouds` | `Scene` keeps the cloud type of `Scene.Lighting`; `Layered` and `Cumulus` choose one |
| `Rain`, `Snow` | How much falls, 0 to 1 |
| `Wetness`, `Puddles`, `SnowCover` | Wet ground, the share of puddles that level ground gets while wet, and lying snow, 0 to 1 |
| `Wind`, `Gustiness` | Metres per second along X and Z, and what it adds to the gusts of the scene's [wind](WIND.md) |
| `FogDensity` | Added to the scene's volumetric fog, which must be on |
| `SunIntensity`, `SkyTint` | Share of the sunlight that comes through, and a colour multiplied into the sky |
| `ExposureOffset` | Stops added to the exposure |
| `LightningRate` | Strikes per minute |
| `Sounds` | Clips that loop while the weather is there, each with a volume and a [mixer bus](AUDIO.md) |

```csharp
Scene.Weather = new WeatherSystem(WeatherPreset.Clear);
var weather = Scene.Weather;

weather.SetProfile("Sky/Drizzle.weather", 8);              // over 8 seconds
weather.SetPreset(WeatherPreset.Rain);                     // over weather.TransitionSeconds
weather.Queue("Storm", afterSeconds: 60);                  // once the rain has been there for a minute
weather.Queue("Clear", afterSeconds: 30, transitionSeconds: 20);

weather.Profiles.Register("Mist", WeatherProfile.From(WeatherPreset.Clear) with { FogDensity = 0.02f });
weather.SetProfile("Mist");

weather.Changing += change => Log.Info($"{change.From} turns into {change.To}");
weather.Changed += change => Log.Info($"{change.To} is here");
```

A change starts from what shows, so one can interrupt another. `SetProfile` drops what is queued. `weather.Current` is the weather of the scene now, in the middle of a change too. An unknown name throws an `ArgumentException`.

A scene file keeps the profile's key, the seed and the schedule. Scenes from before profiles load with the preset they had.

## Schedule and forecast

```csharp
weather.Schedule = new()
{
    Mode = WeatherScheduleMode.Random,
    Entries =
    [
        new() { Profile = "Clear", MinSeconds = 120, MaxSeconds = 300, Weight = 3 },
        new() { Profile = "Rain", MinSeconds = 60, MaxSeconds = 120, TransitionSeconds = 15 },
    ],
};

WeatherForecast later = weather.Forecast(10 * 60);         // the weather in ten minutes
foreach (var change in weather.Upcoming(3600))             // every change of the next hour
    Log.Info($"{change.Profile} in {change.StartsIn} s");
```

| Mode | What comes next |
| --- | --- |
| `Sequence` | The next entry, for a time between `MinSeconds` and `MaxSeconds`. With `Loop` it starts again at the end |
| `Random` | An entry by `Weight`, never the same twice in a row |
| `Day` | The entry whose `Hour` came last, by the scene's `TimeOfDay` |

`WeatherSystem.Seed` decides every random choice, so the same seed brings the same weather and the forecast is what happens. It moves with the game's time: slow motion slows it, and a pause stops it.

`SetProfile` and `SetPreset` override the schedule. It goes on counting behind them, and `ResumeSchedule()` returns to the weather it has by then. `Overridden` tells which of the two shows.

## Weather regions

Add a **Weather region** component to a node, or create one from a script. The scene needs a weather of its own around it.

```csharp
var valley = Scene.CreateWeatherRegion("Valley", new(-90, 20, -5),
    new() { Profile = "Rain", Size = new(110, 80, 110), BlendDistance = 25 });
var peak = Scene.CreateWeatherRegion("Peak", new(88, 60, -62),
    new() { Profile = "Snow", Shape = WeatherRegionShape.Sphere, Radius = 38, BlendDistance = 22, Priority = 1 });

App.GetWeatherRegion(peak)!.Settings = App.GetWeatherRegion(peak)!.Settings with { Profile = "Storm" };  // over TransitionSeconds
valley.Visible = false;                                    // off
peak.Components = null;                                    // gone

WeatherState there = weather.At(position);                 // the weather at any place
weather.RegionChanged += region => Log.Info(region?.Node.Name ?? "in the open");
```

| Follows the place it is in | Follows the main camera |
| --- | --- |
| Rain, snow and splashes, wet ground, puddles, lying snow, rings on water | Clouds, sunlight, sky, fog, wind, lightning, sounds and exposure |

`weather.View` is the weather at the camera, and `weather.Region` the region it is in. Regions blend in order of `Priority`, the highest last, over `BlendDistance` metres outside their shape. The picture shows the eight regions nearest the camera; `At` counts all of them.

## Cloud shadows

```csharp
Scene.Lighting = Scene.Lighting with { CloudShadowStrength = 0.8f, CloudShadowSoftness = 20 };
```

The clouds overhead darken the sunlight on terrain, meshes, vegetation, water and fog. Their shadows come from the clouds that the sky shows and move with the same wind. `CloudShadowStrength` goes from 0, which is off and the default, to 1. `CloudShadowSoftness` is the width of the edges in metres.

- The renderer draws one map of 512 × 512 texels a frame, whatever the scene holds. Its texels are finest around the camera, and it reaches to the horizon.
- The size of the shadows is the size of the clouds. A thin cloud layer (`CloudThickness` of 200 m or less) has small clouds, and needs a higher `CloudDensity` to be as dark.
- An overcast profile already dims the sun with `SunIntensity`. A shadow counts only where it is darker than that.
- The shadows fade as the sun comes near the horizon. There are none under an HDR skybox, which has no cloud layer.

## Tracks in the snow

Where `SnowCover` lies on the ground, feet, wheels and bodies leave [ground marks](GROUND_MARKS.md) as deep as the snow, and falling snow fills them in again.

## In the editor

- **Assets → New → Weather profile** makes a profile. Select it to edit it, and press **Save weather profile** to see it in the scene.
- **Scene → Weather and electricity** sets the profile the scene starts with, the transition, the seed and the schedule.
- **Object → Add component → Weather region** adds a region. The viewport draws its shape and, fainter, where its blend distance ends. The scene view shows the weather where its camera is.
- **Scene → Sky and clouds** has the strength and blur of the cloud shadows.

From the CLI and MCP: `weather_profile_read`, `weather_profile_set`, `weather_read`, `weather_set`, `weather_forecast`, `component_set` with `weatherRegion`, and `environment_set` for the cloud shadows. An export carries every weather profile of the project with its sounds.

## In the browser

Profiles, schedules, regions and cloud shadows work as on desktop, with the limits of the web player: every cloud type draws as the layered one, and a strike of lightning lights the scene without a visible bolt.

## Example

Key **6** in the Sandbox `weather` scene opens a land where it rains in the valley and snows on the peak, under clouds that draw their shadows. **7** swaps the two weathers, **8** starts a random schedule and logs its forecast, **0** overrides it with a storm and **9** switches the shadows. The script is `WeatherRegionsScript` in `samples/Sandbox/Scenes/WeatherScene.Regions.cs`.
