# Tilemaps

A **Tilemap** component draws a grid of tiles on a node, on desktop and in the browser. The tiles come from a **tileset**, a `.tileset` asset that cuts one image into tiles and says how each one looks, collides and behaves. A map holds up to 32 layers that sort among the [sprites](SPRITES.md), and is stored in chunks of 32 x 32 tiles, so a large map costs only what is in view.

## Make a tileset

1. Import an image and cut it into regions, as in [Sprites](SPRITES.md#cut-an-image-into-regions). For linear filtering or mipmaps use **Extrude**, or neighbours show at the edges.
2. **New asset → Tileset** creates the file. Under **Inspector → Asset** choose the **Texture**, then **Add tiles from the texture**: each region that no tile shows yet becomes a tile.
3. Open a tile to set the rest, then **Save tileset**.

| Setting of a tile | Effect |
| --- | --- |
| `ID`, `Name` | The map stores the ID, from 1 to 65535. Keep it when you change the tileset. 0 is an empty cell |
| `Region`, `Weight`, `Variants` | The image, and others that take its place at random by weight. A cell keeps the one it got until the map's `Seed` changes |
| `Frames`, `FrameRate` | Regions shown in a loop. They follow game time, so a pause stops them. An animated tile has no variants and no rule |
| `Rule` | Picks the image from the neighbours. See [Auto-tiling](#auto-tiling) |
| `Collision`, `Polygon`, `OneWay` | Nothing, the whole cell, or a convex shape of 3 to 16 corners from (0, 0) to (1, 1). See [Collision](#collision) |
| `Properties` | Names and values for scripts, such as `damage = 10` |

`NormalMap` gives relief to the lit layers and has the same layout as the texture.

## Paint a map

Choose **+ Add → Tilemap**, pick the tileset, and open the palette with **Open tile palette** or **View → Tile palette**. Select the layer to paint, then a tile. The eye next to a layer hides it. A warning sign in the palette marks a tile whose region the image no longer has; its tooltip names the region.

| Tool | Use |
| --- | --- |
| Brush | Click or drag. Ctrl erases |
| Rectangle | Drag from corner to corner. Ctrl erases |
| Fill | Changes the connected cells that hold the same tile, inside the rectangle around the tiles of all layers |
| Eraser | Click or drag |
| Picker | Takes the tile under the pointer and its layer, and goes back to the brush |

A drag is one undo step. The arrow at the left of the tools goes back to selecting objects.

## Layers

Each layer has its `SortingLayer` and `OrderInLayer`, compared with those of the sprites. With equal values the tiles are behind the sprites. `Tint` colours the layer, `Lit` gives it the scene's lights and the [2D lights](LIGHTS2D.md), and `Collision` decides whether its solid tiles stop things. Hiding a layer does not remove its colliders.

When you edit several maps together, or apply a preset, the layer settings are shared and each map keeps the tiles you painted. Two layers of a map cannot take the same name in the editor.

## Auto-tiling

A tile with a rule changes its image where it meets something else, so a painted area gets its borders. It joins cells with the same tile and with the tiles in `ConnectsTo`.

| Rule | Images | Looks at |
| --- | --- | --- |
| `Blob47` | 47 | The four sides, and each diagonal between two connected sides. For ground and walls with inner corners |
| `Edge16` | 16 | The four sides: 1 up, 2 right, 4 down, 8 left, added together. For paths, fences and pipes |
| `Corner16` | 16 | The four corners: 1 upper right, 2 lower right, 4 lower left, 8 upper left. For two kinds of ground that meet |

**Fill from region** takes consecutive regions of the texture in the order of the slots. For `Edge16` and `Corner16` the slot is the sum above. For `Blob47` the slots are the 47 valid sums of 1 up, 2 upper right, 4 right, 8 lower right, 16 down, 32 lower left, 64 left and 128 upper left, from the smallest to the largest; `TileRules.SlotMask` gives the sum of a slot. A sheet in another order needs its images chosen one by one under **Images**. **Slot variants** adds images to a slot, with weights.

## Collision

Tiles with a collision shape get static bodies when the scene runs. Whole cells join into rectangles, platforms and half blocks join along their row, and other shapes stay single. Nothing joins across chunks. Bodies, character controllers, raycasts and the other queries meet them, and `hit.Body.Tag` is the map's node. Changing a tile builds only its chunk again.

A character lands on a tile with `OneWay` from above and passes through it from below and from the sides. Rigid bodies and queries meet it as solid.

`CollisionLayer`, `CollisionDepth` (the thickness along Z), `Friction` and `Restitution` belong to the map. A map that moves takes its colliders along. While its scale is 0 or its transform is sheared it has none. A map added to a running scene gets them only through `App.Spawn`: with `Scene.CreateTilemap`, or on a node that is already running, it is drawn without them.

[2D physics](PHYSICS_2D.md#tilemaps) meets the same tiles in its own world, through the outline around them. There a tile with `OneWay` also lets rigid bodies through from below, and a map made with `Scene.CreateTilemap` is solid too.

## From a script

```csharp
var node = new Node("Level") { Components = new() { Tilemap = new() { Tileset = "World.tileset", CellSize = new(0.5f) } } };
App.Spawn(node);

var map = App.GetTilemap(node)!;
map.Fill(0, new(0, 0), new(31, 3), map.Tileset!.Find("Earth")!.Id);
map.SetTile(0, 5, 4, 7);

// Dig the tile a ray hits.
if (App.Physics.Raycast(ray, 20, out var hit) && hit.Body.Tag == node)
{
    var cell = map.WorldToCell(hit.Point - hit.Normal * 0.1f);
    if (map.GetProperty(0, cell, "sound") == "earth") map.SetTile(0, cell, 0);
}
```

| Member | Use |
| --- | --- |
| `GetTile`, `SetTile`, `SetTiles`, `Fill`, `FloodFill`, `Clear` | Read and change tiles by layer and cell. X grows to the right and Y up, and both can be negative |
| `GetDefinition`, `GetProperty` | What the tile at a cell is |
| `WorldToCell`, `CellToWorld`, `Bounds` | Between the world and the cells |
| `EditLayer`, `AddLayer`, `RemoveLayer`, `LayerIndex` | Change the layers |
| `Tileset`, `Texture`, `NormalMap` | The ones in use. Assign your own, made in code, in place of the assets |
| `Settings` | The component, an immutable record |

Each call makes new settings, so change many cells with one `SetTiles` or `Fill`.

## Cost

A chunk in view is one instanced draw, plus one for each kind of animated tile in it. Its tiles stay on the GPU until they change, or until a tile next to its border does when it has rules. `RenderStats.TileChunks` counts the chunks, and `RenderStats.SpriteDraws` includes their draws.

A map of 512 x 512 tiles, 262,144 in all with some of them animated, in the Sandbox `2d` scene on an Intel Core i5-13600KF with an RTX 3060, in a Release build at 1280 x 720 without VSync:

| View | Chunks | Draws | Frame, median of five runs (range) | GPU |
| --- | --- | --- | --- | --- |
| 32 x 18 tiles | 4 | 8 | 0.45 ms (0.40 to 0.46) | 0.33 ms |
| The whole map | 256 | 512 | 1.01 ms (0.99 to 1.12) | 0.93 ms |

A chunk is built the first time it is seen: zooming out to the whole map at once took one frame of about 0.11 s. The map had no colliders in this measurement.

In the editor, a map of that size with random tiles, which do not compress, added about 4 ms to a frame while selected and 13 ms while painting.

## Limits

- The grid is rectangular. Isometric and hexagonal layouts are not implemented: neighbours, picking, sorting and colliders all assume rectangular cells.
- A tile fills its cell and cannot be flipped or rotated. Add a region for the mirrored image.
- Layers have no parallax of their own. Use a [sprite](SPRITES.md) for a moving background.
- In the browser the colliders are the same, but character controllers there do not climb slopes as steep as on desktop.

## Tools

| CLI and MCP | Use |
| --- | --- |
| `tileset_read`, `tileset_set`, `tileset_tile_set` | Read a tileset, create or change it, and add or change one tile. `addRegions` adds the missing regions, `ruleFrom` fills a rule |
| `node_add` with `primitive` `Tilemap`, `component_set` with `tilemap` | Add a map, and set its tileset, cell size and layers. A layer sent without `tiles` keeps those of the layer with the same name |
| `tilemap_set`, `tilemap_fill`, `tilemap_clear` | Put tiles in cells, fill a rectangle or a connected area with `flood`, empty a layer |
| `tilemap_layer_set` | Change a layer's settings, add, move or remove one. The tiles stay |
| `tilemap_read` | The layers, and the IDs of a rectangle in rows from top to bottom |

In the Sandbox `2d` scene **T** opens a level built from script (`samples/Sandbox/Scenes/TilesStation.cs`): **G** digs, **V** hides the front layer and **M** adds the large map, zooms out to it and removes it.
