# Models

glTF, GLB and OBJ files are imported with settings of their own, and a report says what a file holds before it enters the project. The **MODEL IMPORT** station of the `materials` scene (key **8**) shows one such file: vertex colors, a clear coat with two variants, sheen, colored glass, a lamp and a texture on the second UV set. `tools/gen-material-model.py` writes the file.

## Import

Drop a model on the window or choose **Import** in the **Assets** panel. The **Import model** dialog shows the report and the settings, and the report follows the settings while you change them. Later, select the asset to see both again; **Save import settings** imports that model anew and leaves the others alone. The settings live in the `.meta` file beside the model.

| Setting | Meaning |
| --- | --- |
| **Scale**, **Unit** | Meters per unit of the file. glTF says meters, but many files are in centimeters |
| **Up axis**, **Forward axis** | The axes of the file that become +Y and +Z |
| **Hierarchy** | **Keep** makes a node per node of the file. **Merge** makes one node with a part per material; a skinned, animated or morphed model keeps its nodes and says so in its report |
| **Normals**, **Smoothing angle** | **Calculate** replaces the file's normals and splits edges sharper than the angle. Calculated normals get calculated tangents |
| **Tangents** | **Calculate** replaces the file's tangents |
| **Weld vertices**, **Optimize order** | Joins equal vertices, and orders triangles and vertices for the GPU's caches |
| **Levels of detail** | How many simplified versions of each mesh to make, 0 to 8. A new file gets 3, see [below](#levels-of-detail) |
| **Triangles per level**, **Largest deviation** | The share of its triangles that each level keeps of the one before it, and the furthest a level may be from the mesh, as a share of the mesh's size |
| **Lightmap UVs** | Unwraps the UV set the lightmap baker reads instead of taking the file's second set |
| **Animations**, **Clips** | Whether to import animations, and which. A clip is a whole animation or a range of one, with a name, **Loop** and **Root motion** |
| **Root bone** | The bone whose motion is the root motion. Empty takes the topmost joint |
| **Materials**, **Replace materials** | **Import** takes the file's, **Use existing** a project material with the same name where there is one (the nearest folder wins), **None** the default. A replacement names a project material for one of the file's, and follows it when it moves |
| **Colliders** | A static Body with a box, convex, mesh or convex pieces collider on every mesh node. **Convex pieces** splits a mesh into [convex hulls](COLLIDERS.md). A skinned mesh gets none. The report counts them |
| **One body** | One Body on the model's root instead, with a [Colliders](COLLIDERS.md) component on every mesh node, so the model can move as a whole |
| **Cameras**, **Lights** | Adds components for the file's cameras and `KHR_lights_punctual` lights. The cameras are not the main camera |

**Colliders**, **Cameras**, **Lights** and the root motion of the first clip are given when a model is added to a scene. Models already in a scene keep their components. **Loop** belongs to the clip: an Animator repeats a clip only when both loop.

Scenes name the parts of a model by their position in it (`glb:<file>#<path>`), so a reimport keeps nodes, transforms and overrides. When a part goes away, for example after **Merge**, its nodes draw nothing, a Body that took its shape from it has none, the scene still opens and plays, and the Problems list names them. Player and web exports stop at them.

## Report

The report gives triangles, vertices, cache misses and the triangles of the levels of detail per mesh, materials with their features, textures with their size, skeletons, clips, variants, what the file is [compressed](#compressed-files) with, the size in meters and the estimated video memory. Notes in yellow are warnings, which are also in the Problems list:

- a file the model names is missing (the import stops at it)
- a feature of the file that is not imported
- a size that looks like a unit mistake: over 200 m or under 1 cm, or 20 m and 5 cm for a model with a skeleton. Setting **Scale** or **Unit** silences it

## Levels of detail

A mesh that is small in the picture is drawn with fewer triangles. The importer makes the simplified versions, each from the one before it, until it has the levels you asked for or the next one would be further from the mesh than **Largest deviation**. The levels keep the outline of open edges, texture seams, hard edges, places where the bones change, and the borders between the parts of a mesh, so no gaps open. They share the vertices of the mesh and only cost their triangles: about as much again as the mesh's own for three levels of half the size.

The renderer takes the simplest level whose error stays under a pixel and a half on a 1080-line screen, so a switch hardly shows, and a level stays until the mesh is a tenth smaller than its limit, so it does not flicker between two. With several cameras the one that needs the finest level decides. A skinned mesh is measured in its pose.

| Setting | Where | Effect |
| --- | --- | --- |
| **Level of detail bias** | Mesh Renderer, `MeshRenderer.LodBias` | How large the mesh counts: 2 keeps each level up to twice the distance, 0.5 goes to a simpler one at half of it |
| **Forced level of detail** | Mesh Renderer, `MeshRenderer.ForcedLod` | Always this level: 0 is the full mesh, null goes back to the size |
| **Level of detail bias** | **Scene → Levels of detail**, `Scene.Rendering.LodBias` | The same for every mesh. With several scenes loaded, the active one's counts |
| **Simpler shadow levels** | **Scene → Levels of detail**, `Scene.Rendering.ShadowLodOffset` | Draws shadows this many levels simpler than the mesh. 0, the default, gives both the same level |
| `lodBias` | [Quality tier](QUALITY.md) | Multiplies the bias of the scene |

```csharp
var renderer = App.GetMeshRenderer(Node)!;
foreach (var lod in renderer.Mesh!.Lods) Log.Info($"{lod.Triangles} triangles, {lod.Error:0.000} off the mesh");
Log.Info($"Level {renderer.Lod} in the last frame");
renderer.ForcedLod = 0;                 // a close-up keeps the full mesh
Scene.Rendering.LodBias = 0.5f;         // the whole scene goes to simpler levels sooner
```

A mesh a script builds gets levels with `MeshData.GenerateLods(settings)` before `App.CreateMesh`, or inside `Mesh.Edit`. It takes time, about a second for a mesh of 100,000 triangles, so do it while loading. Changing the triangles of the mesh removes the levels; moving its vertices with `SetVertices` keeps them.

Ray tracing uses the level that is drawn, so ray-traced shadows, reflections and global illumination agree with the picture. It ignores **Simpler shadow levels**.

These always use the full mesh:

- ray casts, picking, colliders taken from the mesh, lightmap baking and glTF export
- a material that moves vertices, with `vertexOffset` in its [shader](SHADERS.md) or with tessellation, unless a level is forced
- a mesh whose [morph targets](ANIMATION.md#morph-targets) have a weight, unless a level is forced. It takes levels again when every weight is 0
- the pieces of a [breakable object](BREAKABLES.md), which have few triangles and fade after a while. The object takes levels until it breaks
- a mesh that a simulation moves, such as cloth
- a mesh with baked light, or with dynamic layers that have to unwrap it: it draws from a copy without levels, also when one is forced

A mesh whose triangles share no vertices, as in many flat-shaded files, has nothing to simplify: turn on **Weld vertices**, or **Calculate** its normals with a wide **Smoothing angle**. The report shows a mesh that got no level.

Models imported before levels existed have none and look as they did. Select one and set **Levels of detail**, or reimport it. The `surfaces` scene of the Sandbox shows one model at seven distances (key **L**), and the `MeshLod` [debug view](DEBUG_VIEWS.md) colors a scene by level.

## What glTF maps onto

| In the file | In Vultured |
| --- | --- |
| `COLOR_0` | Vertex colors, linear, multiplied into the albedo and its alpha. They have 8 bits per channel, so values above 1 are cut. **Vertex colors** on a material turns them off (`Material.VertexColors`). OBJ files with `v x y z r g b` have them too |
| `TEXCOORD_1` | The second UV set. A material draws with the set of its base color texture; other maps that ask for another set are reported. The set is also the lightmap's |
| `KHR_texture_transform` | **UV tiling**, **UV offset** and **UV rotation**, shared by every map, with one more transform for the normal map |
| Alpha mode, cutoff, double sided | **Alpha mode**, **Alpha cutoff**, **Double sided** |
| `KHR_materials_emissive_strength` | Multiplies **Emissive color** |
| `KHR_materials_clearcoat`, `sheen`, `anisotropy`, `iridescence`, `transmission`, `volume`, `ior` | The material layers of the same names, with their textures |
| `KHR_materials_specular` | An index of refraction with the same reflectance. The hue of the color and the textures are not used, and a transmissive material ignores it, because its index also bends light |
| `KHR_materials_diffuse_transmission` | Thin transmission, without its tint and textures |
| `KHR_materials_unlit` | A black material that emits the color. Fog and bloom still reach it, and vertex colors do not |
| `KHR_materials_variants` | Variants to choose from, see below |
| `KHR_lights_punctual`, cameras | Light and Camera components. Candela and lux are the engine's units. A light without a range gets the one where it has faded to 0.01 lux, from 1 to 100 m |
| `KHR_mesh_quantization`, `KHR_draco_mesh_compression`, `EXT_meshopt_compression`, `KHR_meshopt_compression` | Plain geometry, see [Compressed files](#compressed-files) |
| `KHR_texture_basisu`, `EXT_texture_webp` | Textures like any other. A PNG or JPEG that the same texture also has is used instead |
| Morph targets | Drawn, with their names, starting weights and animation. See [Morph targets](ANIMATION.md#morph-targets) |

These are reported and left out: dispersion, volume scatter, diffuse roughness, specular-glossiness, GPU instancing, animation pointers, node visibility, DDS and AVIF textures, points and lines, and scenes after the default one. A file that *requires* an extension the importer does not know stops with its name, and so does a mesh whose vertex data is only in such an extension.

A [custom shader](SHADERS.md) starts from the albedo with its vertex color and reads the color as `i.color`. It draws with the base lighting, so a material that has one leaves out clear coat, sheen, anisotropy, iridescence and transmission. Terrain and vegetation do not use vertex colors.

## Compressed files

Many downloaded `.glb` files are compressed. The import decodes them, in the editor and at export, so the game and the web player load the same cooked meshes and textures as from any other file. The report has a line for what it found, and `ModelReport.Read` and `asset_model_report` give it as `Compression`. It is empty in `App.GetModelReport`, because an imported model is no longer compressed that way.

| Extension | What is read | In the report |
| --- | --- | --- |
| `KHR_draco_mesh_compression` | Triangle meshes of bitstream 2.2, which encoders have written since 2018, with every attribute | Draco geometry |
| `EXT_meshopt_compression`, `KHR_meshopt_compression` | Attributes, triangles and index sequences, with every filter, also for animations | meshopt geometry |
| `KHR_mesh_quantization` | Integer positions, normals, tangents and texture coordinates | quantized attributes |
| `KHR_texture_basisu` | KTX2 with ETC1S or UASTC, also with Zstandard. Not UASTC HDR | KTX2 ETC1S textures, KTX2 UASTC textures |
| `EXT_texture_webp` | Lossy and lossless WebP with alpha. Not animated ones | WebP textures, WebP lossless textures |

A texture is compressed again to a format of the GPU, so a model with PNG textures looks slightly better than the same one with KTX2. Damaged data stops the import with the name of the mesh or image. For a file that is already in the project, that message is in the Problems list.

A `.ktx2` file with ETC1S or UASTC is also a texture asset of its own. A `.webp` file is not.

## Variants

Select a model in the scene and choose a **Material variant**. It is part of the material key of each Mesh Renderer (`glb:<file>#<path>~<variant>`), so scenes, prefabs and save games keep it. Parts that show another material stay as they are.

## People

A model with the bones of a person plays the clips of every other one, and they play its clips. **Avatar** in the import settings says which bones those are when their names do not. See [Humanoid characters](HUMANOID.md).

## From a script

```csharp
public override void Start()
{
    var report = App.GetModelReport("Models/car.glb");
    Log.Info($"{report.Triangles} triangles, {report.Size.Y:0.0} m tall");
    foreach (var variant in App.GetModelVariants(Node)) Log.Info(variant);
    App.SetModelVariant(Node, "Midnight");   // null goes back to the model's own materials
}
```

`App.GetModelVariant` reads the current one. `Material.VertexColors` switches vertex colors on a material. For geometry of your own, set `Vertex.Color` in `App.CreateMesh`. A model taken with `App.Assets.AcquireImportedModel` has `Variants` and `SetVariant`. On desktop, `ModelReport.Read(path, settings)` reads the report of any file.

## From the command line

```powershell
& $editor call $project asset_model_report '{"source":"D:/Assets/car.glb"}'
& $editor call $project asset_import_file '{"source":"D:/Assets/car.glb","folder":"Models","settings":{"unit":"Centimeters","collider":"Convex"}}'
& $editor call $project asset_model_report '{"asset":"Models/car.glb"}'
& $editor call $project asset_model_configure '{"asset":"Models/car.glb","settings":{"weld":true,"clips":[{"name":"Idle","source":"Take 001","end":2.5}]}}'
& $editor call $project model_variant '{"scene":"Main","nodeId":"<id>","variant":"Midnight"}'
```

A compressed file needs no settings. The report says what is in it, and the import returns the asset:

```powershell
& $editor call $project asset_model_report '{"source":"D:/Assets/car-draco.glb"}'   # "compression": ["Draco geometry", "KTX2 UASTC textures"]
& $editor call $project asset_import_file '{"source":"D:/Assets/car-draco.glb","folder":"Models"}'
& $editor call $project problems_list '{}'
```

`asset_model_configure` keeps the settings you leave out, and `null` restores a default. `settings` in `asset_model_report` tries values without saving them. The levels of detail are `lodLevels`, `lodReduction` and `lodMaxDeviation`.

## Export

**File → Export as glTF…** writes the scene to a `.glb`, or to a `.gltf` with a `.bin` and its images beside it. The same command on a node exports the selection, and on a prefab in **Assets** the prefab. A path without a drive starts in the project folder. The export includes unsaved changes.

| Exported | As |
| --- | --- |
| Nodes, names and transforms | The node tree. Hidden nodes stay out unless you ask for them |
| Meshes | Positions, normals, tangents, both UV sets, vertex colors, skin weights and morph targets, of the full mesh without its [levels of detail](#levels-of-detail). Nodes that draw the same mesh share its data in the file |
| Materials with their overrides | glTF PBR values and maps, plus the extensions the importer reads: texture transform, emissive strength, clear coat, sheen, transmission, volume, index of refraction, anisotropy, iridescence and variants |
| Skeletons and clips | Skins and animations |
| Cameras, sun, point and spot lights | Cameras and `KHR_lights_punctual` |
| [World canvases](WORLD_CANVAS.md) | A rectangle, flat or curved, with the picture the canvas shows at that moment. A canvas on a mesh becomes the material of the mesh |
| Splines, cables and the terrain | Meshes, when **Splines, cables and terrain as meshes** is on. The terrain gets the resolution you choose, its holes, and its layers baked into one texture. It comes with a whole scene only |

The status bar sums up the file, and the console lists what glTF could not hold: particles, sprites and area lights stay out, and a custom shader material becomes the closest PBR values.

| Option | Effect |
| --- | --- |
| Inside the file | Embeds the images. A `.glb` does by default |
| Image format, JPEG quality, Largest side | Keeps PNG and JPEG files as they are, or converts and shrinks them. An image with transparency is always a PNG |
| Units per metre | 100 for a program that works in centimetres |
| Axes | Y up as in the scene, turned to face +Z, or Z up for programs that ignore the glTF convention |
| Move the first object to the origin | Leaves out where the object is in the scene |

From the command line, `model_export` takes the same options. It does not replace a file unless `overwrite` is true.

```powershell
& $editor call $project model_export '{"scene":"Main","path":"Exports/level.glb","terrainResolution":128}'
& $editor call $project model_export '{"scene":"Main","nodeIds":["<id>"],"path":"D:/Assets/crate.gltf","textureFormat":"Jpeg","maxTextureSize":1024,"atOrigin":true}'
& $editor call $project model_export '{"scene":"Props/Lamp.prefab.json","path":"Exports/lamp.glb"}'
```

A script exports what the player built, with spawned nodes, script meshes and materials as they are at that moment:

```csharp
var export = App.ExportGltf(Node, new() { MaxTextureSize = 1024 });
export.Save(Path.Combine(folder, "house.glb"));
foreach (var note in export.Report.Notes) Log.Info(note.Message);
```

`App.ExportGltf` also takes a list of nodes, and `App.ExportSceneGltf` exports the scene. `GltfExport.Main` and `Files` hold the bytes, for a game that sends them somewhere instead of saving. The export runs on the game's thread, so a large scene stops the picture for a moment. `ModelExportScript.cs` in the Sandbox's materials scene does this on **G**.

## In the browser

`App.ExportGltf` works in the browser, and `Save` downloads the files. The terrain is not exported there. Images are as large as in the export of the game.


Models are imported when the game is exported, so every import setting applies, and the browser chooses the levels of detail as the desktop does. The browser draws vertex colors, both UV sets and their transform, alpha modes, emissive strength, clear coat and sheen without their textures, the index of refraction and variants, and the `App` methods above have the same names. It keeps but does not draw transmission, volume, anisotropy, iridescence and **Double sided**, so back faces are culled. `GetModelReport` lists the textures with the size they have in the export.
