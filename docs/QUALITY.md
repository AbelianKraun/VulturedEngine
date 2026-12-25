# Quality tiers

A quality tier is a named set of limits on what scenes ask the renderer for: shadow maps, post effects, the size of the picture and so on. The player picks one in the [settings menu](PLAYER_SETTINGS.md), a script picks one with `App.Quality`, and an automatic mode can lower and raise the picture to hold a frame rate.

A tier never changes the scene. `Scene.Rendering` keeps what you authored, and a tier never turns on what a scene leaves off.

| Tier | What it does |
| --- | --- |
| **Low** | 75 % resolution, small and short shadow maps, no ray tracing, screen-space effects, depth of field, motion blur or light shafts, half the fog grid, coarser terrain |
| **Medium** | No ray tracing, fewer and shorter shadows, coarser terrain and mirrors |
| **High** | Draws scenes as authored. The default |
| **Ultra** | Sharper sun shadows and finer terrain and plants farther away |

## Choose a tier from script

```csharp
public sealed class Attract : Behaviour
{
    public override void Start()
    {
        App.Quality.Changed += change => Log.Info($"{change.Tier} at {change.ResolutionScale:P0}: {change.Reason}");
        App.Quality.Set("Medium");
    }
}
```

| `App.Quality` | Meaning |
| --- | --- |
| `Tiers` | The game's tiers, the cheapest first. A script can set others for the rest of the session |
| `Set(name)`, `Chosen` | The player's choice, the same as `App.Options.Quality`. It is saved with the [player's settings](SAVES.md#keep-the-players-settings) |
| `Active`, `ResolutionScale` | What is drawn now, which the automatic mode can put below the choice |
| `Automatic`, `TargetFrameRate` | The automatic mode, below |
| `Changed` | Reports every change with its reason |
| `Find(name)` | A tier by name, in any case, or null |

`QualityTier` is a record, so a variation is one line: `App.Quality.Tiers = [new("Pocket") { ResolutionScale = 0.5f, Bloom = false }, .. App.Quality.Tiers];`.

## Hold a frame rate

`App.Quality.Automatic = true`, or **Automatic quality** in the settings menu, holds `TargetFrameRate`, 60 by default. It is off until the player, a script or the project turns it on.

- When frames take longer than the target allows for a second, the resolution goes down by a tenth, up to three times. After that comes the next cheaper tier.
- When frames leave a tenth of the time free for two seconds, the picture goes back up the same way, never above the tier the player chose.
- A level that turned out too slow is tried again after 10 seconds, then after 20, 40 and so on, so the picture does not swing.
- If no simpler picture makes frames faster, the picture goes back to the player's choice, until the time of a frame changes by a quarter or another scene loads. This happens when a script is what takes long, or when the display is slower than the target.
- Frames do not count while a scene loads, nor for two seconds afterwards.
- It does not run in the editor's Play, whose panels share the frame with the game. Try it in the player or in an export.

Each step is logged, for example `Automatic quality: High at 90 % resolution (over the budget: 19.2 ms of 16.7 ms).`, and raises `Changed` with `Automatic` true. A deterministic run never adapts, so captures repeat.

## Define the project's tiers

Open **Quality** in the **Project** tab of the inspector. You can change the four tiers, add and remove tiers, and pick the tier that new players of the desktop and of the web export start with. Without a choice there, a platform starts with the quality of **Player options**. Play in the editor, `play`, the [tests](TESTING.md) and the captures use the tier of the desktop. Both follow a tier that you rename; when you remove the tier of the player options, they take the last one.

The CLI and MCP commands are `project_quality` and `project_quality_set`. The second changes one tier, or adds it when the name is new:

```powershell
& $editor call $project project_quality_set '{"tier":"Handheld","position":0,"resolutionScale":0.5,"fog":"half","web":"Medium","desktop":"High"}'
& $editor call $project project_options_set '{"autoQuality":true,"targetFrameRate":60}'
```

| Setting | Range | Limits |
| --- | --- | --- |
| `resolutionScale` | 0.25 to 2 | Side of the 3D picture as a share of the window's. The GUI and Canvas2D stay sharp |
| `shadowResolution` | 0.25 to 2 | Factor for the sun's shadow map. Below 1 the maps of other lights shrink too, in halves |
| `shadowDistance` | 0 to 4 | Factor for how far from the camera shadows reach |
| `pointShadows`, `spotShadows` | 0 to 4, 0 to 16 | The most point lights, and spot and area lights, with shadows at once |
| `softShadows`, `lights2D` | Low, Medium, High | Samples of soft shadows, in 3D and of [2D lights](LIGHTS2D.md) |
| `rayTracing`, `ambientOcclusion`, `screenReflections` | on, off | Ray tracing and the screen-space effects |
| `mirrorResolution` | 0.125 to 1 | Factor for planar mirrors |
| `reflectionProbeFaces` | 0 to 96 | The most faces of realtime [reflection probes](REFLECTIONS.md) drawn per frame |
| `bloom`, `lightShafts`, `depthOfField`, `motionBlur`, `fxaa` | on, off | Post effects. `lightShafts` covers god rays and the lens flare |
| `fog` | Half, Full | Width and height of the volumetric fog's grid. With Half, [light beams](LIGHT_BEAMS.md) take the samples of their Low quality at most |
| `lodBias` | 0.25 to 4 | Factor for the distances at which [meshes](MODELS.md#levels-of-detail), terrain, plants and grass get simpler and disappear, and for the update rates of [animators](ANIMATION.md#characters-that-are-far-away-or-not-seen) |
| `textureMemory` | 64 to 65536 | Megabytes the textures may take before [streaming](TEXTURE_STREAMING.md) drops detail. Low 512, Medium 1536, the others no limit |
| `animationPoses` | 1 to 10000 | The most characters of a scene that take a new pose in one frame; the others blend until their turn. Low 60, Medium 200, the others no limit |

A player whose saved tier is gone after an update gets the project's default.

## What a tier does not touch

- Pixel-perfect 2D cameras and views with a texture of their own keep their size.
- The editor's scene view and App view have the size of their panel. The other limits of the chosen tier apply in Play.

## In the browser

Tiers, the automatic mode and the menu work the same. The browser player does not draw ray tracing, shadows of point, spot and area lights, planar mirrors, depth of field, motion blur or plants, does not stream textures, and its terrain keeps the same detail in every tier, so those limits have no effect there. Its sun shadow map has 1024 texels before `shadowResolution`.

A browser does not tell how long the graphics card worked, only how often frames appear. On a 60 Hz display the automatic mode therefore finds out whether there is room by trying, with the waits above between the attempts.

## Example

Run `dotnet run --project samples/Sandbox -- --scene post`. **U** steps through the tiers, with one the script adds in front, and **I** turns on the automatic mode. The script is [PostScene.Quality.cs](../samples/Sandbox/Scenes/PostScene.Quality.cs). In the web sample, the comma key steps through the tiers.
