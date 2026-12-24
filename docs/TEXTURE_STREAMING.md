# Texture streaming

Large textures take most of the memory of a graphics card, and a scene shows few of them at full size. The desktop player loads the small mip levels of a texture with its scene. The larger ones follow on another thread when a camera sees them at that size, and leave again when the memory budget runs out.

It is on by default and needs no set-up. While every texture fits the budget, every texture is loaded whole, so a small game looks and works as it did without streaming.

## Which textures stream

A texture streams when a material shows it and all of these hold:

- It comes from an imported image or a model, and it has mip levels.
- One side is over 512 texels.
- It has no sprite regions and no point filter.

Everything else stays whole: the GUI, sprites, terrain layers, particles, trails, world text, height maps, toon ramps, the parameters of shader assets, lookup tables, dynamic textures and textures made by a script. When something other than a material starts to use a texture that streams, the rest of it is loaded at once and stays.

The levels of up to 64 texels never leave memory, so nothing is ever drawn without a texture.

## Set up one texture

Select an image in the **Assets** panel. The settings are below **Mipmaps**. The CLI and MCP command is `asset_import_configure`.

| Setting | CLI | Meaning |
| --- | --- | --- |
| **Streaming** | `streaming` | **Automatic** follows the rules above. **Streamed** also streams small and point-filtered images. **Resident** keeps the texture whole: use it for lookup tables and for images that must never blur |
| **Streaming priority** | `streamingPriority` | How many mip levels sharper than other textures it stays when the budget runs out, from -8 to 8 |
| **Minimum mip** | `minimumMip` | The level that never leaves memory, from 0 to 14: 1 is half of each side, 2 a quarter. Automatic (`-1`) keeps 64 texels |

An image set to **Streamed** that cannot stream, for example because **Mipmaps** is off, is in the [Problems list](EDITOR.md#find-and-fix-problems) with the reason. The images inside a model follow the automatic rules.

Projects and packages made before streaming work as they are: their files already store the small levels first.

## The budget

The `textureMemory` of the [quality tier](QUALITY.md) is the budget in megabytes: 512 for Low, 1536 for Medium and no limit for High and Ultra. It is never more than half the memory of the graphics card.

The budget counts the textures that stay whole too, but only streamed ones can shrink. When they do not fit, levels go in this order:

1. Detail that no camera sees at its size.
2. Detail of what is out of view, where the camera could turn to it.
3. Detail in view, one level at a time from the texture that is blurred least, so all blur alike. **Streaming priority** moves a texture in this order.

The size on screen comes from what the frame draws: the distance and scale of each object, the texture coordinates of its mesh, the tiling of its material and the resolution of every camera and view. A material with a shader or surface graph of its own counts as seen at full size, because its texture coordinates are not known.

## Use it from script

`App.Textures` reads and steers the memory:

```csharp
public sealed class Cutscene : Behaviour
{
    public async Task CutTo(Vector3 position, Vector3 direction)
    {
        App.Textures.Prefetch(position, direction);
        // True when it is sharp, false when a second passed first.
        await App.Textures.WaitUntilSharp(seconds: 1);
        Scene.MainCamera.Position = position;
        Scene.MainCamera.LookAt(position + direction);
    }

    public async Task Inspect(Texture painting)
    {
        using var request = App.Textures.Request(painting);
        await request.Ready;
        // All of it is in memory until the request is disposed.
    }
}
```

| `App.Textures` | Meaning |
| --- | --- |
| `Budget`, `HasOwnBudget`, `ResetBudget()` | Bytes the textures may take. A script's budget wins over the quality tier until `ResetBudget` or the end of the game |
| `Used`, `Streamed`, `Wanted` | Bytes taken in the last frame, the part of them that streams, and what everything in view would need to be sharp |
| `StreamedCount`, `ResidentCount`, `Loading` | Textures that stream, that stay whole, and that have levels on their way |
| `IsSharp`, `WaitUntilSharp(seconds)` | Whether what the cameras see is as sharp as the budget allows |
| `Request(texture)` | Loads all of a texture and keeps it until you dispose the request. It can take the memory over the budget |
| `Prefetch(position, direction, seconds)` | Loads what the main camera would see from another place, for three seconds unless set. The nodes there have to be in the scene and visible |
| `List()` | Every texture with its loaded, wanted and target level, its bytes, and why it stays whole |
| `UploadBytesPerFrame` | The most bytes copied to the graphics card in one frame, 8 MiB unless set |
| `Milliseconds`, `PeakMilliseconds`, `Uploaded` | What the last frame spent, the slowest frame since `ResetPeak()`, and the bytes it copied |
| `Enabled` | False loads every texture whole |
| `Synchronous` | Loads before the frame that needs the levels, however long that takes. On in a deterministic run, so captures and render tests repeat |
| `Available` | False in the browser and without a window |

A game that opens textures itself, through `SceneRuntimeResources.OpenTextureAsset`, has to return seekable streams and expect calls from other threads.

## Scene starts

When a scene has been loaded, the loading screen stays until the textures its cameras see are sharp. The `Start` of the scripts has run by then; their updates, physics and the clock of the game wait. **Scene → Wait for textures (s)** is the time limit: 5 seconds unless set, and 0 starts the scene at once. From a script it is `Scene.Rendering.TextureWaitSeconds`, and `textureWaitSeconds` of `presentation_set` from the CLI. The player logs a line when the limit ends the wait. Scenes added to a running one do not wait.

## Pictures

A picture taken in the [photo mode](PHOTO_MODE.md) waits up to five seconds for the textures it shows, at the size of the picture and not of the window. `App.Captures.TakePicture` takes the next frame as it is, because the game goes on meanwhile: await `App.Textures.WaitUntilSharp()` first when it matters. A run that has to repeat itself exactly, such as `render_capture` or a game test with `--deterministic`, loads what each frame needs before it draws it.

## See what happens

- The debug view `TextureStreaming` colours each surface by the loaded level against the one it needs: green when they match, yellow to red the more levels are missing, cyan to blue where finer levels are loaded than the pixel shows. Grey surfaces have a texture that stays whole. See [Debug views](DEBUG_VIEWS.md).
- The editor's **Profiler** panel and the player's statistics window show the budget, the memory in use and the milliseconds of the frame.
- A file that cannot be read keeps the levels it has. The game goes on, and the error is in the log and in the Problems list. The player tries three times.

## What it costs

A thread of the pool reads the package into memory that the graphics card copies from. The frame records at most `UploadBytesPerFrame` of those copies, and a larger level arrives over several frames. Every eighth frame looks at what is drawn and decides; the others only move loads on. The timing **Texture streaming (CPU)** is that work.

Measured on an exported player with vsync on an RTX 3060: a camera cuts between eight walls with uncompressed 2048 × 2048 textures of 21 MiB each, under a budget of 64 MiB. After `Prefetch` a wall is sharp in about 40 ms, 230 ms for the first one, and streaming took at most 3 ms of a frame on the CPU.

While a texture changes its levels, both copies of it are in memory for a few frames, so the graphics card can briefly hold more than the budget.

## In the browser

The browser player does not stream. It downloads and loads every texture whole, at the size the export reduced it to: **Web size** is the setting that saves memory there. `App.Textures` has the same members. `Available` is false, the numbers are 0, `Request` and `WaitUntilSharp` complete at once, and the other settings do nothing.

## Example

Run `dotnet run --project samples/Sandbox -- --scene surfaces` and press **G** for the texture hall: twelve pictures of 1024 texels share 20 MiB, and the label above each says which level it has. **B** changes the budget, **O** requests all of the last picture, **J** prefetches the far end and jumps there, and **V** turns on the debug view. The script is `TextureHall` in [SurfacesScene.Textures.cs](../samples/Sandbox/Scenes/SurfacesScene.Textures.cs).
