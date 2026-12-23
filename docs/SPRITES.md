# Sprites

A **Sprite** component draws a flat image on a node, on desktop and in the browser. Sprites come from an image or from named regions of an atlas, sort by layer, and draw in batches. They work with any camera; for a 2D game use an orthographic one.

## Add a sprite

In the editor choose **+ Add → Sprite**, or **Object → Add component → Sprite** on an existing node. From a script:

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
| `Tint` | Multiplies the colour and the alpha |
| `FlipX`, `FlipY` | Mirror the image about the pivot |
| `Pivot` | The point that sits on the node, from (0, 0) at the bottom left to (1, 1). Null uses the region's pivot |
| `PixelsPerUnit` | Texture pixels in one world unit, 100 by default. The size uses the imported image, so a smaller web texture keeps it |
| `SortingLayer`, `OrderInLayer` | See [Sorting](#sorting) |
| `Lit` | Takes the scene's lights and their shadows. An unlit sprite shows its own colours |
| `NormalMap`, `NormalStrength` | Relief for a lit sprite. The map has the same layout as the texture |
| `Mode`, `Size`, `Borders` | `Simple` draws the region at its own size. `Sliced` stretches the edges and the centre to `Size` and keeps the corners. `Tiled` repeats them. `Borders` are pixels: left, top, right, bottom |

For pixel art import the image with the settings in [Pixel art and web size](EDITOR.md#pixel-art-and-web-size). Unlit colours still go through exposure and tone mapping: set exposure 1, bloom 0 and **Neutral** tone mapping to show them as authored.

## Cut an image into regions

Select the image and turn on slicing under **Inspector → Asset**. Choose a grid (cell size, offset and spacing) or explicit regions in JSON, then **Save import settings**. Grid regions are named by `Prefix` plus the cell's number, counted from the top left; empty cells are skipped.

```json
[{ "name": "door", "x": 0, "y": 16, "width": 16, "height": 32, "pivot": { "x": 0.5, "y": 0 } }]
```

**Extrude** repeats each region's edge pixels around it and **Padding** leaves clear pixels between regions. Use them when a sheet has no space between cells and is drawn with linear filtering or mipmaps. The importer then lays the regions out again in a new texture.

In a script, `App.LoadTexture("Units.atlas").Sprites` is the `SpriteSheet` with its `Regions` and `Find(name)`. `new SpriteSheet(...)` and `SpriteSheet.Grid(...)` cut a texture the script made; assign the result to `Texture.Sprites`.

## Pack a folder into an atlas

**New asset → Sprite atlas** creates an `.atlas` file. It names a folder relative to itself, and the import packs every image of that folder into one texture. Each image becomes a region named by its path in the folder without the extension, such as `enemies/slime`. Adding or changing an image imports the atlas again. `Sprites` in the file gives single images their pivot and borders.

An atlas reads its own folder or one inside it. Moving the `.atlas` in the **Assets** panel or with `asset_move` keeps it on the same images, and is refused where it could not reach them. Moving or renaming a packed image changes its region's name: the editor logs which atlas is affected, and `asset_references` lists it.

An image or atlas that does not import leaves its sprites empty with a warning, and appears in [Problems](EDITOR.md#find-and-fix-problems). The game keeps running.

## Sorting

Sprites draw in this order:

1. The sorting layer. **Project → Layers, tags, collision matrix and sprite sorting** holds the project's list from back to front. `App.SortingLayers` reads and changes it while the game runs: `Add`, `Move`, `Remove`, `Set`. A sprite that names an unknown layer sorts with `Default`.
2. `OrderInLayer`: higher values are in front.
3. **Scene → Sprites → Sort by**, or `Scene.Rendering.SpriteSort`. `Depth` draws the farthest first. `Y` draws the highest first, so in a top-down game the character lower on the screen stands in front. The node's position counts, so put the pivot at the feet.

Sprites that are still equal draw in the order of the scene tree. With scenes loaded additively, the active scene's `SpriteSort` applies to all of them.

Meshes in front of a sprite hide it, because sprites test the depth buffer. They do not write it, cast no shadows, and do not appear in ambient occlusion or screen-space reflections.

## Batching and cost

Consecutive sprites that share the texture, the normal map and `Lit` draw in one instanced call. `RenderStats.Sprites` and `RenderStats.SpriteDraws` report the sprites and the calls, and `DrawCalls` includes them. Images that alternate in the sorting order break the batches: pack them into one atlas.

10,000 sprites in the Sandbox `2d` scene draw in three calls. On an Intel Core i5-13600KF with an RTX 3060, in a Release build at 1280 x 720 without VSync, the median frame of three runs took 3.8, 3.7 and 5.4 ms, against 0.42 ms with 17 sprites. The GPU spent 0.5 to 0.7 ms on them. The CPU sets the limit: every frame it walks the 10,000 nodes, culls and sorts.

## In the browser

The component, the regions, the layers and the script API are the same, and `SpriteBatcher` builds the same batches. A [view with a target](WEB.md) does not draw sprites in the browser, as with particles.

## Tools

| CLI and MCP | Use |
| --- | --- |
| `component_set` with `sprite` | Add or change the component |
| `asset_import_configure` with `sprites` | Cut an image into regions |
| `sprite_atlas_set`, `sprite_regions` | Create or change an atlas, list the regions of an image or atlas |
| `project_layers_set` with `sortingLayers` | Set the sorting layers. Left out, they stay as they are |
| `presentation_set` with `spriteSort` | `Depth` or `Y` |

In the scene view a click selects the sprite drawn on top under the mouse, by its rectangle: transparent pixels count.

The Sandbox `2d` scene (`samples/Sandbox/Scenes/SpritesScene.cs`) uses all of this. **O** changes the sort, **L** the lighting, **X** flips, **P** resizes the panel and **B** adds 10,000 sprites.
