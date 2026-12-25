# Sprites

A **Sprite** component draws a flat image on a node, on desktop and in the browser. Sprites come from an image or from named regions of an atlas, sort by layer, and draw in batches. They work with any camera; for a 2D game use an orthographic one. For grids of tiles see [Tilemaps](TILEMAPS.md).

## Add a sprite

In the editor choose **+ Add → Sprite**, or **Object → Add component → Sprite** on an existing node. Dragging an image from **Assets** into the scene view makes a sprite of it, and dragging several makes an [animated one](#animate-a-sprite). From a script:

```csharp
var hero = Scene.CreateSprite("Hero", new(0, 1, 0), new()
{
    Texture = "Units.atlas", Region = "hero/idle", PixelsPerUnit = 16, SortingLayer = "Characters",
});

var sprite = App.GetSprite(hero)!;
sprite.Region = "hero/run";                                   // another region of the same texture
sprite.Settings = sprite.Settings with { FlipX = true };      // any other setting
Scene.Root.Remove(hero);
```

`node.Components = node.Components with { Sprite = ... }` adds, changes or, with null, removes the component on any node. `sprite.Texture` and `sprite.NormalMap` take a `Texture` the script owns, such as a `DynamicTexture`, in place of the asset. `sprite.Size` is the size on screen in world units.

| Setting | Effect |
| --- | --- |
| `Texture`, `Region` | An image or `.atlas` in `Assets/`, and one of its named regions. Without a region the whole image shows; without a texture the sprite is a tinted square of one unit |
| `Tint` | Multiplies the colour and the alpha. A sprite has no material: `Tint` and `Emission` are its own values, and sprites that differ in them still draw in one batch |
| `FlipX`, `FlipY` | Mirror the image about the pivot |
| `Pivot` | The point that sits on the node, from (0, 0) at the bottom left to (1, 1). Null uses the region's pivot |
| `PixelsPerUnit` | Texture pixels in one world unit, 100 by default. The size uses the imported image, so a smaller web texture keeps it |
| `SortingLayer`, `OrderInLayer` | See [Sorting](#sorting) |
| `Lit` | Takes the scene's lights and the [2D lights](LIGHTS2D.md) of its sorting layer, with their shadows. An unlit sprite shows its own colours |
| `Emission`, `EmissionMap` | Light the sprite gives off in the dark too. See [Sprites that glow](LIGHTS2D.md#sprites-that-glow) |
| `Blend` | `Alpha` covers what is behind. `Additive` adds to it, for flames and halos |
| `NormalMap`, `NormalStrength` | Relief for a lit sprite. The map has the same layout as the texture |
| `Parallax` | Share of the camera's movement the sprite takes part in, on each axis. See [Parallax](#parallax) |
| `Mode`, `Size`, `Borders` | `Simple` draws the region at its own size. `Sliced` stretches the edges and the centre to `Size` and keeps the corners. `Tiled` repeats them. `Borders` are pixels: left, top, right, bottom |

For pixel art import the image with the settings in [Pixel art and web size](EDITOR.md#pixel-art-and-web-size). Unlit colours still go through exposure and tone mapping: set exposure 1, bloom 0 and **Neutral** tone mapping to show them as authored.

## Cut an image into regions

Select the image and choose **Inspector → Asset → Open Sprite slicer**.

- **Automatic** puts a region around each island of opaque pixels. **Join closer than** keeps the parts of one sprite together. **Grid** cuts cells with an offset and spacing, and skips the empty ones. **Slice** replaces the regions and numbers them from the top left.
- Drag on the image to draw a region. Drag a region, its sides or its corners to change it, and the round handle to set its pivot, which lands on half pixels unless you hold **Ctrl**.
- The panel holds the name, the rectangle, the pivot and the nine-slice **Borders**, for one region or for all selected ones. **Ctrl** and **Shift** in the list select several. **Delete** removes them.
- The wheel zooms and the middle or right button pans. The window has its own undo, which starts over when you apply.
- **Apply** writes the import settings and imports the image again. Clips follow a region you rename. **Revert** goes back to what is saved. Regions you did not apply follow an image that is moved or renamed in the project.

Drag a region from the list into the scene view for a sprite, or several for an animation. On an atlas the slicer sets the pivots and borders of its images.

The slicing settings of the image's inspector hold the same data, as a grid or as explicit regions in JSON:

```json
[{ "name": "door", "x": 0, "y": 16, "width": 16, "height": 32, "pivot": { "x": 0.5, "y": 0 } }]
```

**Extrude** repeats each region's edge pixels around it and **Padding** leaves clear pixels between regions. Use them when a sheet has no space between cells and is drawn with linear filtering or mipmaps. The importer then lays the regions out again in a new texture.

In a script, `App.LoadTexture("Units.atlas").Sprites` is the `SpriteSheet` with its `Regions` and `Find(name)`. `new SpriteSheet(...)` and `SpriteSheet.Grid(...)` cut a texture the script made; assign the result to `Texture.Sprites`.

### Aseprite sheets

Export the sheet from Aseprite with **JSON Data**, as a hash or an array, and put the image and the `.json` in the same folder. Set slicing to **Aseprite** and name the file. Each frame becomes a region and each tag a [clip](#animate-a-sprite), with the frame durations, the tag's direction and its repeat count. A sheet without tags gives one clip, `Default`, of all its frames.

- `Pivot` is the pivot of the canvas, so trimmed frames stay in place. The user data of a cel becomes the event of its frame.
- Exporting again imports again, and moving the image with `asset_move` or the **Assets** panel takes the `.json` along.
- Turn off **Allow Rotation** in tools that repack the sheet: a rotated frame is refused.

## Pack a folder into an atlas

**New asset → Sprite atlas** creates an `.atlas` file. It names a folder relative to itself, and the import packs every image of that folder into one texture. Each image becomes a region named by its path in the folder without the extension, such as `enemies/slime`. Adding or changing an image imports the atlas again. `Sprites` in the file gives single images their pivot and borders. With `Images`, a list of region names, the atlas packs only those images; the editor writes it when you drag several images into the scene. **Pack the whole folder** in the atlas's inspector removes the list.

An atlas reads its own folder or one inside it. Moving the `.atlas` in the **Assets** panel or with `asset_move` keeps it on the same images, and is refused where it could not reach them. Moving or renaming a packed image changes its region's name: the editor logs which atlas is affected, and `asset_references` lists it.

An image or atlas that does not import leaves its sprites empty with a warning, and appears in [Problems](EDITOR.md#find-and-fix-problems). The game keeps running.

## Sorting

Sprites draw in this order:

1. The sorting layer. **Project → Layers, tags, collision matrix and sprite sorting** holds the project's list from back to front. `App.SortingLayers` reads and changes it while the game runs: `Add`, `Move`, `Remove`, `Set`. A sprite that names an unknown layer sorts with `Default`.
2. `OrderInLayer`: higher values are in front.
3. **Scene → Sprites → Sort by**, or `Scene.Rendering.SpriteSort`. `Depth` draws the farthest first. `Y` draws the highest first, so in a top-down game the character lower on the screen stands in front. The node's position counts, so put the pivot at the feet.

In the editor, the [2D mode](EDITOR.md#work-in-2d) shows each sprite's order in the hierarchy, has commands to bring sprites forward and send them back, and hides or locks whole layers.

Sprites that are still equal draw in the order of the scene tree. With scenes loaded additively, the active scene's `SpriteSort` applies to all of them.

Meshes in front of a sprite hide it, because sprites test the depth buffer. They do not write it, cast no shadows, and do not appear in ambient occlusion or screen-space reflections.

## Animate a sprite

A **Sprite animator** on the node of a Sprite plays flipbook clips: regions of the sprite's texture shown one after another, each for its own time. From a script:

```csharp
hero.Components = hero.Components! with
{
    SpriteAnimator = new()
    {
        Clips =
        [
            SpriteClip.FromStrip("Run", "hero/run_", first: 0, count: 6, framesPerSecond: 12),
            new()
            {
                Name = "Strike", Loop = SpriteLoop.Once,
                Frames = [new() { Region = "hero/strike_0", Duration = 0.15f }, new() { Region = "hero/strike_1", Duration = 0.25f, Event = "hit" }],
            },
        ],
    },
};

public override void Update(Time time)
{
    var animator = App.GetSpriteAnimator(Node)!;
    if (animator is { Clip: "Strike", Finished: false }) return;
    animator.Play(_speed != 0 ? "Run" : "Idle");     // calling it every frame does not restart the clip
    animator.FlipX = _speed < 0;
}

public override void OnAnimationEvent(AnimationEvent marker)
{
    if (marker.Name == "hit") Strike();
}
```

| Member | Effect |
| --- | --- |
| `Play(name, restart)` | Switches to the first frame of a clip at once. Sprites do not blend. An unknown name logs a warning and changes nothing |
| `Stop()`, `Resume()` | Hold the frame shown and go on from it |
| `Speed`, `FlipX`, `FlipY` | Playback rate, and mirroring of the sprite about its pivot |
| `Frame` | Reads or shows one frame. Setting it raises no event |
| `Clip`, `Playing`, `Finished` | What plays. `Finished` is true once a `Once` clip has shown its last frame to the end |
| `Settings` | The component: `Clips`, the start `Clip`, `Play` on start and `Speed` |

`SpriteLoop.Loop` starts again, `Once` holds the last frame and `PingPong` plays back and forth. The clip runs on game time, so a pause and `Time.Scale` apply. Behaviours on the node receive the events in `OnAnimationEvent`, like those of a [model's clips](ANIMATION.md), before their `Update`.

Clips live in two places. Those of the component belong to one node. Those of an image, in its import settings or from an Aseprite sheet, are there for every animator that shows the image; `Texture.Sprites.Clips` lists them. A clip of the component wins over one of the same name.

In the editor, the component's **Clips** section adds a clip frame by frame or **from a strip** of numbered regions, and sets the order, durations and events. **Preview** plays the clip in the inspector without changing the scene. Its timeline shows every frame as wide as it lasts: drag over it to scrub, and drag a frame's right edge to change its duration. The selected frame's duration and event are below. The image's **Clips** section, under its slicing, edits the clips every node shares.

To make an animated sprite from separate files, select the images in **Assets** with **Ctrl** or **Shift** and drag them into the scene view. The editor packs them into an atlas beside them and plays them in the order of their numbers, so `run_2` comes before `run_10`.

For a character of several images on bones, with meshes that bend, clips and inverse kinematics, see [Sprite rigs](SPRITE_RIGS.md). There is no importer for the files of other 2D animation tools; the rig format is JSON that a script can write.

## 2D camera

Add a **Camera 2D** to the node of an orthographic Camera that looks along -Z. It moves the node after every script's `LateUpdate`.

```csharp
var camera = App.GetCamera2D(cameraNode)!;
camera.Target = hero;                       // moves over smoothly; Cut() jumps
camera.Settings = camera.Settings with { Confine = true, BoundsMin = new(0, 0), BoundsMax = new(120, 20) };
camera.Shake(amplitude: 0.3f, seconds: 0.4f);
```

| Setting | Effect |
| --- | --- |
| `TargetNode`, `Offset` | The node to follow, and the point beside it that stays in the centre. Without a target a script moves the camera's node, and the rest still applies |
| `DeadZone` | Width and height of the box in which the target moves without the camera |
| `LookAhead`, `LookAheadLimit`, `LookAheadSmoothing` | Seconds of the target's motion to look ahead, the farthest distance, and how slowly it swings round |
| `Smoothing` | About the seconds the camera takes to arrive. Zero follows at once. The frame rate does not change it |
| `Confine`, `BoundsMin`, `BoundsMax` | Keep the view inside the level. A view larger than the level is centred on it. The Scene View draws the bounds and the dead zone of the selected camera |
| `PixelPerfect`, `ReferenceWidth`, `ReferenceHeight`, `PixelsPerUnit`, `Upscale` | See below |

`Shake` fades out, and a new one replaces a shake that has less left. For another motion, set `ShakeOffset` every frame. Neither moves the node, so following and confinement do not notice, and a shake can show past the bounds. `App.Shake` shakes any camera, and also turns the picture, which breaks up pixel art.

A **Virtual camera** takes over the main camera, as [Virtual cameras](CAMERAS.md#blend-between-two-cameras) explains. While one is live the Camera 2D does not follow or confine, but it still keeps the picture on the pixel grid. Afterwards it moves back to its target with its own `Smoothing`.

### Pixel-perfect view

With `PixelPerfect` every pixel of the art covers the same whole number of screen pixels: the largest number at which the reference resolution fits. The camera then sets its own orthographic size. A window that is not a multiple of the reference shows more of the world, without bars. `Camera2D.PixelScale` is the number in use.

The view and every upright sprite snap to the grid of art pixels, so neighbours never shimmer against each other. Give the camera the `PixelsPerUnit` of the sprites, and import the images with the **Point** filter.

`Upscale` draws the scene at one pixel per art pixel and enlarges the result. Rotated and scaled sprites, particles and lights then keep the size of the art's pixels. Without it their edges show at the screen's resolution. The game UI is always drawn at the screen's resolution. With `Upscale` there is no FXAA, and volumetric clouds are not drawn on desktop.

### Parallax

`Sprite.Parallax` moves a sprite by a share of the camera's movement: 1, the default, is the world, 0 stays on the screen like a sky, 0.5 is a background at half the speed, and 2 passes by faster, in front. The two axes are separate. The node keeps its place; only the drawing shifts.

A sprite is drawn where its node stands while the camera is at the origin. To have a layer cover the point `p` when the camera is at `p`, put its node at `p * parallax`. The Scene View shows the nodes' own places. Tilemap layers have no parallax of their own.

## Batching and cost

Consecutive sprites that share the texture, the normal map, the emission map, `Blend` and `Lit` draw in one instanced call. `RenderStats.Sprites` and `RenderStats.SpriteDraws` report the sprites and the calls, and `DrawCalls` includes them. Images that alternate in the sorting order break the batches: pack them into one atlas.

10,000 sprites in the Sandbox `2d` scene draw in three calls. On an Intel Core i5-13600KF with an RTX 3060, in a Release build at 1280 x 720 without VSync, the median frame of three runs took 3.8, 3.7 and 5.4 ms, against 0.42 ms with 17 sprites. The GPU spent 0.5 to 0.7 ms on them. The CPU sets the limit: every frame it walks the 10,000 nodes, culls and sorts.

For bodies, joints and a platformer character, see [2D physics](PHYSICS_2D.md).

## In the browser

The component, the regions, the layers and the script API are the same, and `SpriteBatcher` builds the same batches. A [view with a target](WEB.md) does not draw sprites in the browser, as with particles.

The Sprite animator and the Camera 2D run the same code there, including `Upscale`. Aseprite sheets are read when the project imports them, so the export carries only regions and clips.

## Tools

| CLI and MCP | Use |
| --- | --- |
| `component_set` with `sprite`, `spriteAnimator`, `camera2D` | Add or change a component |
| `sprite_clip_strip` | Give a node's Sprite animator a clip of numbered regions |
| `asset_import_configure` with `sprites` | Cut an image into regions, name its Aseprite sheet and set its clips |
| `sprite_slice`, `sprite_region_set` | Cut an image by a grid, by its opaque islands or by given regions; add, change, rename or remove one region |
| `sprite_create` | Add a sprite from an image or region, or an animated one from several |
| `sprite_clip_edit`, `sprite_clip_sample` | Set, insert, remove or move a frame of a clip; tell what a clip shows at a time |
| `sprite_pick`, `sprite_order_list`, `sprite_order` | List the sprites at a point or in a rectangle, list the drawing order, and change it |
| `sprite_rect` | Move, resize, rotate or re-pivot a sprite as the Rect tool does |
| `sprite_atlas_set`, `sprite_regions` | Create or change an atlas, list the regions and clips of an image or atlas |
| `project_layers_set` with `sortingLayers` | Set the sorting layers. Left out, they stay as they are |
| `presentation_set` with `spriteSort` | `Depth` or `Y` |

In the scene view a click selects the sprite drawn on top under the mouse, by its rectangle: transparent pixels count. In the 2D mode another click selects the one below.

The Sandbox `2d` scene (`samples/Sandbox/Scenes/SpritesScene.cs`) uses all of this. **O** changes the sort, **L** the lighting, **X** flips, **P** resizes the panel and **B** adds 10,000 sprites. **W** opens a side-scrolling level (`SpritesScene.Level.cs`) with an animated knight, a 2D camera that follows it and three parallax layers: **U** switches `Upscale`, **C** the confinement, **H** strikes and **Q** shakes.
