# Marks in snow, mud and sand

Feet, wheels and bodies press marks into soft ground. The ground sinks, a rim rises around the mark and its floor darkens. Marks stay where they were made, fill back in over time and under falling snow, and can be saved with the game.

## Turn it on

In the editor, turn on **Scene → Ground marks**. From a script:

```csharp
Scene.GroundMarks.Settings = new() { Enabled = true, Range = 24 };
```

With **T**, the Sandbox's weather scene flies to a snow field where a car, a walker, a ball and a crate leave tracks. [`SnowTracksScript`](../samples/Sandbox/Scenes/WeatherScene.Tracks.cs) presses a ring with **R**, smooths the snow around the walker with **C** and lets heavy snow fill the tracks with **X**. **T** again shows a mud floor, which is a mesh.

## Which ground is soft

- **Terrain layers** are as soft as their [surface type](SURFACES.md). In the surface type's inspector, turn on **Takes ground marks** or choose **Snow**, **Mud** or **Sand**. A type without marks, such as rock, takes none.
- **Snow of the weather** covers all of it, rock too. Its softness is `Settings.Snow`, and its depth follows the [weather](WEATHER.md)'s `SnowCover`. Where a collider keeps the sky off the ground, no snow lies.
- **Meshes** take marks after you turn on **Ground marks** in their Mesh renderer (`node.MeshRenderer!.GroundMarks`). The mesh needs a collider with a soft surface type, or snow on it.

| Setting | Meaning | Snow | Mud | Sand |
| --- | --- | --- | --- | --- |
| `Depth` | Metres something heavy sinks in, up to 1 | 0.14 | 0.07 | 0.035 |
| `Rim` | Height of the rim as a share of the mark's depth | 0.3 | 0.35 | 0.4 |
| `Darkening` | How much darker the deepest floor is | 0.35 | 0.55 | 0.25 |
| `Fill` | Metres that fill back in each minute; 0 keeps marks for good | 0.002 | 0.001 | 0.004 |

```csharp
App.Surfaces.Types.Register(new SurfaceType { Name = "bog", Marks = SurfaceMarks.Mud with { Depth = 0.2f } });
```

Soft terrain is drawn as much higher as it is deep. Colliders do not move, so what stands on the ground sinks in and its mark reaches down to the collider.

## What leaves marks

- **Characters** leave footprints. With [Foot placement](ANIMATION.md) each foot prints where and when it comes down. Without it a left and a right print alternate every `Stride` metres.
- **Vehicles** leave a continuous track under every wheel that touches the ground, with the lugs of its tyre.
- **Dynamic bodies** press in where they lie and leave a groove where they slide or roll. `MaxBodies` bounds how many moving bodies are looked at in a frame; when there are more, they take turns. [Debris](BREAKABLES.md) presses in like any other body, and nothing marks the ground over a hole of the terrain.

`Characters`, `Vehicles` and `Bodies` in the settings turn each of them off.

## From a script

```csharp
var marks = Scene.GroundMarks;
marks.Stamp(new(point, new Vector2(0.6f, 1.2f)) { Shape = GroundStampShape.Box, Angle = 0.4f, Pressure = 0.8f });
marks.Track(from, to, width: 0.2f, tread: 0.16f);   // A wheel, a sledge or a dragged stick.
marks.Clear(point, radius: 3);                      // Clear() removes them all.

float depth = marks.DepthAt(point);                 // Metres, negative on a rim, 0 without a mark.
if (marks.Read(point) is { } mark && mark.Age < 10) Follow(point);
float soft = marks.SoftnessAt(point);               // How deep a mark could go here.
```

`Stamp` and `Track` return false where the ground takes no marks. `Stamp` finds the ground itself; set `Marks` to give a softness of your own, and `Depth` to limit how deep it goes. `Stats` counts the tiles, the tiles the renderer drew, the samples written and the milliseconds of the last frame.

## Range, memory and time

Marks are drawn within `Range` metres of the camera and fade out over the last tenth. Farther ones are kept and come back with the camera. They live in tiles of 64 by 64 samples, 2 m wide at the default `TexelSize`, of some 36 KB each. Above `MaxTiles` (1024, some 36 MB) the tiles farthest from the camera go first.

`FillSpeed` multiplies how fast all marks fill in, and `SnowfallFill` is what snow adds at full strength.

The snow field of the Sandbox, seen from close by at 1280x720 on an RTX 3060 in a Release build:

| | Marks off | Marks on |
| --- | --- | --- |
| GPU, terrain | 0.52 ms | 1.38 ms |
| GPU, writing the map | 0 | 0.06 ms |
| CPU, 51 tiles, one vehicle, one character and two bodies | 0 | 0.3 to 0.4 ms |

The renderer writes at most 96 tiles in a frame, so after a jump of the camera the marks may take a few frames to be complete. Terrain far from any mark is drawn as before.

## Save games

[Save games](SAVES.md) hold the marks of a scene while `Save` is on. `Scene.GroundMarks.Save()` returns them as bytes for a format of your own, and `Load` puts them in place of the current ones. Marks made with another `TexelSize` do not fit: `Load` then returns false and the ground is smooth.

## In the editor and from the command line

**Scene → Ground marks** has the scene settings, and the surface type inspector the softness of a surface. `ground_marks_set` and `surface_type_set` with `marks` do the same from the command line.

The [debug view](DEBUG_VIEWS.md) `GroundMarks` shows the map: blue to red with depth, white on the rims.

## In the browser

The names are the same and marks are kept, filled and saved alike. There are three differences:

- Nothing is raised or tessellated. Terrain and meshes look pressed in by the shading alone, so a mark does not change a silhouette.
- Characters and scripts leave marks. The browser simulates no 3D vehicles or bodies.
- Colliders answer from the first `Update` on. In `Start`, a `Stamp` on a mesh needs `Marks`.

## Limits

- There is one height for each place seen from above. A bridge and the ground below it share their marks.
- Meshes keep their geometry: their marks are shading, with a view-dependent offset, on desktop too.
- A GPU without tessellation shades the marks of the terrain in the same way.
- Marks cast no shadows; their floors darken instead.
- Marks do not change the grip of wheels or the speed of characters. Read `DepthAt` or `SoftnessAt` for that.
