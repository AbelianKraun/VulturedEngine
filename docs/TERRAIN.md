# Terrain layers, holes, sculpting, roads and rivers

A terrain has 1 to 16 painted layers. Each layer is a full material. Holes take ground away, so that a cave, a tunnel mouth or a cellar can be built with meshes. Sculpting brushes change its heights. Edit layers keep each change apart, so that it can be weakened, moved or turned off later, and roads and rivers follow a spline. All of it works in the editor, from scripts and from the command line, on desktop and in the browser.

## Layers

Open **Scene → Terrain**. The list shows a thumbnail, the name and the share of the ground of each layer, with buttons to add, move and remove one. Select a layer to edit it. To replace its material, change its images: the ground it covers stays.

| Setting | `LandscapeLayer` | Meaning |
| --- | --- | --- |
| Name | `Name` | What scripts find the layer by |
| Color and height | `Texture` | The colour. The alpha channel is the height, unless there is a height map |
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

## Sculpting

Turn on **Sculpt the ground** in **Scene → Terrain** and choose a brush. The outline on the ground shows what the brush reaches, and the fainter one inside it where it has its full strength.

| Brush | `TerrainBrushMode` | What it does |
| --- | --- | --- |
| Raise, Lower | `Raise`, `Lower` | Moves the ground up or down. In the editor by **Metres per second** while you hold the button. Ctrl does the opposite |
| Smooth | `Smooth` | Evens out bumps smaller than about a quarter of the brush. Hold Shift to smooth with any other brush that you hold |
| Flatten | `Flatten` | Pulls the ground to the height where you pressed |
| Set height | `SetHeight` | Pulls it to **Height (m)**. Ctrl+click takes the height under the pointer |
| Ramp | `Ramp` | Drag from one end to the other: a slope twice the radius wide |
| Noise | `Noise` | Adds hills and hollows, **Noise scale (m)** apart |
| Sharpen | `Sharpen` | Deepens hollows and, less, lifts ridges, as running water does |
| Stamp | `Stamp` | Each click adds the relief of a square grey image, **Stamp height (m)** high |

**Brush radius**, **Brush strength**, **Brush falloff** and **Falloff curve** (smooth, linear, dome or peak) shape all of them. A ramp and a stamp always have full strength. Pen pressure is not read.

A stroke, from the press to the release, is one undo step. It holds only the tiles of 32 x 32 samples that it moved, and undo moves only those. **Reset sculpting** takes back everything and can be undone too.

What follows the ground at once:

- the picture, the shadows and the collision of bodies and characters. What stands on rising ground is lifted, and a sleeping body whose ground sinks falls
- layers that grow by height and slope, with your strokes on top of them. A new cliff gets rock
- grass, trees and bushes. A tree on ground that becomes 10 degrees steeper than its kind grows on disappears, and comes back with the ground
- objects placed with **Scatter foliage or prefab**. Other objects stay where they are
- navigation, when **Walk on the terrain** is on, by the next frame in a running game, also after a hole or a resize. In the editor, bake it again
- [ground marks](GROUND_MARKS.md), which are smoothed where the ground moved

The scene keeps the sculpting as differences over the ground that the heightmap or the seed makes. So you can change the base height, the seed or the erosion later and keep your work. A scene grows with the ground you touched, not with the number of strokes: about 1 to 2 KB for a tile.

### Size, resolution and heightmaps

**Resize terrain** changes the samples per side, the size in metres, or both, and keeps the sculpting, the painted strokes and the holes. **Keep the ground in place** cuts the ground off or carries its edge on. Without it the landscape stretches, and objects stay where they are.

**Export heightmap** writes the heights, sculpting included, as a 16-bit grey PNG or as RAW (`.raw`, `.r16`), the lowest point black and the highest white. It reports the base height and the height that make the same ground from the image again. To import one, see `asset_import_heightmap` and the **Heightmap** field. To merge the sculpting into the heightmap, export it, choose the new file as the heightmap with the reported heights, and reset the sculpting.

## Edit layers

**Edit layers** in **Scene → Terrain** lists what goes over the base of the terrain. The base is the ground that the heightmap or the seed makes, with what is sculpted and painted on it. The row at the top of the list goes over all others. A terrain saved before this version has only the base and loads as it was, to the bit.

| Kind | What makes its ground |
| --- | --- |
| Sculpt and paint | The brushes, while its row is selected |
| Noise | Hills and hollows, on a disc or on the whole terrain |
| Stamp | The relief of a square grey image |
| Road, River | A spline, see [Roads and rivers](#roads-and-rivers) |

The eye turns a layer off and on, and the arrows move it. **Opacity** weakens its heights and its paint. **Blend** (`TerrainLayerBlend`) says how its heights meet the ground below:

| Blend | Result |
| --- | --- |
| Add | Raises and lowers the ground by the layer |
| Max | Lifts the ground to the layer where it is lower |
| Min | Cuts the ground down to the layer where it is higher |
| Replace | Takes the layer's height |

A brush works on the selected row and sees the ground up to it. On a layer at half its opacity it still moves the ground as far as you ask. A layer that is off or has no opacity, or that makes its own ground, cannot be painted or sculpted in the editor, and **Terrain brush** says why. **Reset sculpting** clears the selected row alone. Holes belong to the terrain and not to a layer.

Do not confuse an edit layer (`TerrainEditLayer`) with a layer of material (`LandscapeLayer`).

## Roads and rivers

**Add edit layer → Road** or **River** makes an object with a **Spline path** in the middle of the view, and the layer that shapes the ground along it.

- A **road** levels the ground across its width and ramps between the heights of its points. Beyond the **Shoulder** the ground returns to what it was within the **Falloff**. The mesh has U across and V along the road, one unit for each width, and collision.
- A **river** carves a bed as deep as **Depth** below its points, which lie on the water, and raises low banks. Its water is a [Water](EDITOR.md) component with **Flow along** on: ripples, foam and `CurrentAt`, which carries what floats, follow the bends. Draw the points in the direction it flows.

Both can paint a layer of material and take away grass, trees, bushes and scattered objects on their way. Cleared objects are hidden and lose their collision; they stay in the scene and come back when the road moves or goes away. In a crossing the later layer wins: a road over a river is a dam, so leave a gap and put a bridge there.

Select the object to edit the spline in the view. Drag a point over the terrain, or its arrows along the axes. The handle at the edge sets the width and the roll there. **Ctrl+click** on the curve adds a point, and Bezier splines have handles for their tangents. A dragged point lies on the ground below the road, not on the road itself. **Level** in the component keeps the path level across, but for the roll.

A road is a layer and an object. When the object is removed, its layer does nothing; the list says so. **Resize terrain** without **Keep the ground in place** does not stretch splines.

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
| `Sculpt(brush)` | One touch of a `TerrainBrush` |
| `ReadHeights(samples)`, `WriteHeights(samples, heights)` | The heights of a rectangle of samples. `Heightfield.SamplesIn(min, max)` finds the one around a place |
| `ResetHeights()` | Takes back the sculpting of the base or of the active edit layer |
| `Resize(samples, size, keepGround)` | Another resolution or size. Builds the terrain again |
| `EditLayers`, `FindEditLayer(name)` | The edit layers, from the first to the last |
| `AddEditLayer(layer, index)`, `SetEditLayer(layer)`, `MoveEditLayer(id, index)`, `RemoveEditLayer(id)` | Change the list |
| `ActiveEditLayer` | The layer that `Sculpt`, `WriteHeights`, `ResetHeights` and `Paint` work on. Null is the base |
| `CreateRoad(name, points, width, layer, material)`, `CreateRiver(name, points, width, depth, layer)` | An object with a spline and its layer |
| `LastComposition` | How many samples the last change composed again, and the time it took |
| `LoadStamp(key)` | A `TerrainStamp` from a grey image of the project. Import it with `asset_import_heightmap`, so that an exported game carries it |

```csharp
using System.Numerics;
using Vultured;

/// <summary>Leaves a crater with a raised rim where its node hits something.</summary>
public sealed class Shell : Behaviour
{
    private bool _exploded;

    public override void OnCollisionEnter(Collision collision)
    {
        // It stays where it fell, and touches the ground again as it settles.
        if (_exploded || !App.Terrain.Exists) return;
        _exploded = true;
        var here = new Vector2(Node.Transform.Position.X, Node.Transform.Position.Z);
        App.Terrain.Sculpt(new(TerrainBrushMode.Raise, here, Radius: 4) { Amount = 0.4f });
        App.Terrain.Sculpt(new(TerrainBrushMode.Lower, here, Radius: 2.5f) { Amount = 1.5f, Curve = TerrainFalloff.Dome });
    }
}
```

`App.GetSpline(node)` moves and samples the spline of a road, a river or any other object with a **Spline path**, and `Scene.CreateSpline` makes one:

```csharp
using System.Numerics;
using Vultured;
using Vultured.Splines;

/// <summary>Lays a road and lets its middle wander over the hill.</summary>
public sealed class Wandering : Behaviour
{
    private SceneSpline _road = null!;

    public override void Start()
    {
        var road = App.Terrain.CreateRoad("Road", [On(-40, 0), On(0, 0), On(40, 10)], width: 6, App.Terrain.FindLayer("Dirt"));
        _road = App.GetSpline(road)!;
    }

    public override void Update(Time time) => _road.MovePoint(1, On(0, 8 * MathF.Sin((float)time.Total)));

    private Vector3 On(float x, float z) => new(x, App.Terrain.Heightfield!.GetHeight(x, z), z);
}
```

| Member of `SceneSpline` | Result |
| --- | --- |
| `PointCount`, `GetPoint(index)`, `SetPoint(index, point)` | The points with tangents, roll and width factor (`Scale`), in the space of the object |
| `PointPosition(index)`, `MovePoint(index, position)`, `AddPoint(...)`, `InsertPoint(...)`, `RemovePoint(index)` | The points in the world |
| `Length`, `PositionAt(distance)`, `FrameAt(distance)`, `Project(point)` | Samples the curve |
| `Settings` | The whole component: `Closed`, `Width`, `Type` and the rest |

The mesh, the collision, the followers and the ground follow in the same frame, after the scripts have run. Read the ground again in the next frame.

`Sculpt` and `WriteHeights` change `Scene.Landscape.Sculpt`, or the active edit layer. Unlike strokes of paint they do not add up, so a script can call them in every frame. `HeightmapWriter.EncodePng(App.Terrain.Heightfield)` makes a 16-bit image of the ground while the game runs. A [rewind](REWIND.md) takes sculpting back, but not paint and holes. A [save game](SAVES.md) keeps none of them: do the changes again after a load, or keep the heights in a file of your own.

The changes are strokes in `Scene.Landscape.Brushes` and `Scene.Landscape.Holes`. Every stroke stays in the list, and each new one copies it, so paint now and then rather than in every frame: at 60 strokes a second the list has 36,000 entries after ten minutes. For tyre tracks and footprints use [ground marks](GROUND_MARKS.md), which press into the layer as deep as its surface type is soft.

To change the list of layers, assign `Scene.Landscape` with `AddLayer`, `ReplaceLayer`, `RemoveLayer` or `MoveLayer`, which keep the strokes and the grass on the right layer.

The `terrain` scene of the Sandbox has a tunnel station (key **2**): sixteen layers on a hillside and a ball that rolls through a hole into a tunnel. The script is `samples/Sandbox/Scenes/TerrainScene.Tunnel.cs`. At the sculpting station (key **3**, `TerrainScene.Sculpt.cs`) a script digs a crater, into which a ball rolls, and raises a mound with a ramp. **J** presses a relief into the ground. At the road station (key **4**, `TerrainScene.Roads.cs`) a script lays a road and a river over the hills and moves a point of the road. **R** and **X** turn their layers off and on.

## From the command line

| Command | Use |
| --- | --- |
| `terrain_layers` | The layers with their settings and coverage, and the holes |
| `terrain_layer_add`, `terrain_layer_replace`, `terrain_layer_move`, `terrain_layer_remove` | The list of layers |
| `terrain_paint` | A stroke of any layer |
| `terrain_hole` | Cuts a circle or a square. `fill` gives the ground back |
| `terrain_sculpt` | One touch of any sculpting brush |
| `terrain_heights_get`, `terrain_heights_set`, `terrain_heights_reset` | Reads and writes the heights of a rectangle of samples, and takes back all sculpting |
| `terrain_edit_layers` | The edit layers. `terrain_paint`, `terrain_sculpt` and the commands for heights take one as `editLayer` |
| `terrain_edit_layer_add`, `terrain_edit_layer_set`, `terrain_edit_layer_move`, `terrain_edit_layer_remove` | The list of edit layers |
| `terrain_road_create`, `terrain_river_create` | An object with a spline and its edit layer |
| `spline_point_set`, `spline_point_add`, `spline_point_remove`, `spline_sample` | The points of any spline, and places on it |
| `terrain_resize` | Samples per side, size, or both |
| `terrain_heightmap_export` | A 16-bit PNG or RAW image of the heights |
| `terrain_sample` | Height, normal, layer weights and whether there is ground at a point |

## What it costs

The terrain keeps a list of the layers present in each patch of 8 x 8 weight texels, and a pixel samples only the layers of its patch, at most four. The number of layers in the list therefore costs memory but few extra samples.

Median GPU time of the terrain pass in the `terrain` scene at 1920 x 1080, in Release on a GeForce RTX 3060:

| Ground | Terrain pass | Whole GPU frame |
| --- | ---: | ---: |
| Four layers, engine before this version | 1.91 ms | 5.7 ms |
| Four layers in view | 2.05 ms | 5.9 ms |
| Sixteen layers painted everywhere, about four mixing at each point | 3.73 ms | 7.5 ms |

Median time of one touch of a sculpting brush for each part that follows, in milliseconds, in Release on the same computer. A touch costs what its radius covers, and hardly more on a larger terrain:

| Terrain | Radius | Heights | Layers | Geometry | Collision | Navigation |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| 513 samples, 512 m | 10 m | 0.09 | 0.99 | 0.37 | 0.06 | 8.1, a million cells of 0.5 m |
| 2049 samples, 2048 m | 10 m | 0.20 | 0.70 | 0.37 | 0.02 | |
| 2049 samples, 2048 m | 40 m | 1.16 | 3.64 | 1.47 | 0.40 | |

Collision costs more now and then, when the ground leaves the range of heights that the collider can hold and all of it is written again. Navigation is baked again once a frame, whatever the number of touches, and most of its time in the table goes into copying the list of a very large mesh. Undo of a stroke of 30 touches on the largest terrain, every tile of it sculpted before, takes about 10 ms.

A change composes only the ground that it reaches: for a moved point of a spline that is the ground beside the four segments around it, whatever the size of the terrain and the length of the road. On a terrain of 1025 samples with a road of 12 points and a river, a point between segments of 80 m composes 53,000 of 1,050,000 samples in 10 ms (median, Release, heights and layers of material). In the `terrain` scene, with its sixteen layers, plants and collision, it is 13,000 samples and about 15 ms. `App.Terrain.LastComposition` has both numbers. They leave out GPU-driven grass: where a road or a river that clears plants moves, the grass uploads the heights of the whole terrain again.

## In the browser

The browser draws the same layers and holes, and queries, characters, foot placement and surface types use the same ground. These parts differ:

- Sculpting from a script has the same names and results: the picture, the layers, characters, queries and navigation follow.
- Edit layers, roads and rivers have the same names and results, also when a script changes them. It is slower: a moved point that composes 17,000 samples takes about 160 ms in desktop Chrome, so do not move one in every frame. A spline with a deformed model as its geometry keeps the mesh it was exported with.
- No grass, conifers, broadleaves or bushes are drawn.
- Detail levels switch in one step instead of morphing.
- 3D bodies are not simulated, so nothing rolls on the terrain or falls through a hole except characters.
- A raycast that meets the terrain names the scene's root node, and `OverlapSphere` leaves the terrain out.
- With several scenes loaded, only the active scene's terrain is drawn and collides.
