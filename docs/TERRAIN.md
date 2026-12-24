# Terrain layers and holes

A terrain has 1 to 16 painted layers. Each layer is a full material. Holes take ground away, so that a cave, a tunnel mouth or a cellar can be built with meshes. Both work in the editor, from scripts and from the command line, on desktop and in the browser.

## Layers

Open **Scene → Terrain**. The list shows a thumbnail, the name and the share of the ground of each layer, with buttons to add, move and remove one. Select a layer to edit it. To replace its material, change its images: the ground it covers stays.

| Setting | `LandscapeLayer` | Meaning |
| --- | --- | --- |
| Name | `Name` | What scripts find the layer by |
| Colour and height | `Texture` | The colour. The alpha channel is the height, unless there is a height map |
| Normal map, Roughness map, Occlusion map, Height map | `NormalMap`, `RoughnessMap`, `OcclusionMap`, `HeightMap` | Optional images |
| Tint, Roughness, Normal strength | `Tint`, `Roughness`, `NormalScale` | Factors on the images |
| Tiling per metre | `Tiling` | Repeats of the image in a metre |
| Triplanar on slopes | `Triplanar` | Maps the layer from the sides too, so that it does not stretch on steep ground |
| Grows on | `Role` | Where the layer lies before any stroke: flat ground, slopes, cliffs, above the snow line, or only where it is painted |
| Surface type | `Surface` | The [surface type](SURFACES.md) of the ground where the layer weighs most |

Where layers mix, the higher one shows first: grass stays in the joints between stones.

Each point of the ground keeps its four strongest layers. When you paint a fifth, the weakest one gives way. Images of different sizes are brought to one size, so use the same size for all layers of a terrain.

A terrain saved before this version has the four built-in layers in their old order and loads without a conversion.

## Holes

Turn on **Paint with left mouse** and **Cut holes**, then paint. Hold Ctrl to fill. **Fill every hole** gives all the ground back.

A hole consists of whole cells of the heightfield. The cell size is the terrain's size divided by its samples less one, for example 0.5 m for 128 m and 257 samples. Hide the stepped edge under the mesh that lines the hole.

A hole is left out of:

- the picture and the shadows
- raycasts, sweeps, overlaps and the collision of bodies and characters
- grass, plants and scattered prefabs
- the baked navigation grid, when **Bake → Navigation → Walk on the terrain** is on

The heights under a hole stay, so filling it restores the ground as it was.

**Walk on the terrain** (`NavigationBakeSettings.Terrain`) is off by default. The grid has a limit of two million columns, so a large terrain needs a coarser cell size.

## From a script

`App.Terrain` reads and changes the terrain of the running scene:

```csharp
using System.Numerics;
using Vultured;

/// <summary>Digs a pit with a muddy rim where its node stands, one second after the start.</summary>
public sealed class Dig : Behaviour
{
    public override void Start() => App.After(1, () =>
    {
        var terrain = App.Terrain;
        if (!terrain.Exists) return;
        var here = new Vector2(Node.Transform.Position.X, Node.Transform.Position.Z);
        var mud = terrain.FindLayer("Mud");
        if (mud >= 0) terrain.Paint(mud, here, radius: 4);
        terrain.CutHole(here, radius: 1.5f);
        Log.Info($"Ground left: {terrain.HasGround(here.X, here.Y)}.");
    });
}
```

| Member | Result |
| --- | --- |
| `Exists`, `Heightfield`, `Layers`, `FindLayer(name)` | The terrain, its heights and its layers. `FindLayer` returns -1 for an unknown name |
| `GetWeight(layer, x, z)`, `GetWeights(x, z)` | The weights at a world position |
| `GetCoverage(layer)` | Share of the terrain, from 0 to 1 |
| `HasGround(x, z)` | False in a hole and outside the terrain |
| `Paint(layer, center, radius, strength, falloff)` | Paints a circle |
| `CutHole(center, radius, square)`, `FillHole(...)` | Cuts and fills |

The changes are strokes in `Scene.Landscape.Brushes` and `Scene.Landscape.Holes`. Every stroke stays in the list, and each new one copies it, so paint now and then rather than in every frame: at 60 strokes a second the list has 36,000 entries after ten minutes. For tyre tracks and footprints use [ground marks](GROUND_MARKS.md), which press into the layer as deep as its surface type is soft.

To change the list of layers, assign `Scene.Landscape` with `AddLayer`, `ReplaceLayer`, `RemoveLayer` or `MoveLayer`, which keep the strokes and the grass on the right layer.

The `terrain` scene of the Sandbox has a tunnel station (key **2**): sixteen layers on a hillside and a ball that rolls through a hole into a tunnel. The script is `samples/Sandbox/Scenes/TerrainScene.Tunnel.cs`.

## From the command line

| Command | Use |
| --- | --- |
| `terrain_layers` | The layers with their settings and coverage, and the holes |
| `terrain_layer_add`, `terrain_layer_replace`, `terrain_layer_move`, `terrain_layer_remove` | The list of layers |
| `terrain_paint` | A stroke of any layer |
| `terrain_hole` | Cuts a circle or a square. `fill` gives the ground back |
| `terrain_sample` | Height, normal, layer weights and whether there is ground at a point |

## What it costs

The terrain keeps a list of the layers present in each patch of 8 x 8 weight texels, and a pixel samples only the layers of its patch, at most four. The number of layers in the list therefore costs memory but few extra samples.

Median GPU time of the terrain pass in the `terrain` scene at 1920 x 1080, in Release on a GeForce RTX 3060:

| Ground | Terrain pass | Whole GPU frame |
| --- | ---: | ---: |
| Four layers, engine before this version | 1.91 ms | 5.7 ms |
| Four layers in view | 2.05 ms | 5.9 ms |
| Sixteen layers painted everywhere, about four mixing at each point | 3.73 ms | 7.5 ms |

## In the browser

The browser draws the same layers and holes, and queries, characters, foot placement and surface types use the same ground. These parts differ:

- No grass, conifers, broadleaves or bushes are drawn.
- Detail levels switch in one step instead of morphing.
- 3D bodies are not simulated, so nothing rolls on the terrain or falls through a hole except characters.
- A raycast that meets the terrain names the scene's root node, and `OverlapSphere` leaves the terrain out.
- With several scenes loaded, only the active scene's terrain is drawn and collides.
