# Web export with WebAssembly and WebGPU

## Export and run the sample

In the editor, open `samples/Web`. In **Build settings**, select **Web**, **Release** and the scenes **Main** and **Accent**, with **Main** as the startup scene. Export to a new directory. You can pass the same parameters from the CLI or MCP with the `browser-wasm` runtime.

```powershell
dotnet build src/Vultured.Editor
dotnet src/Vultured.Editor/bin/Debug/net11.0/Vultured.Editor.dll call samples/Web build_export '{"output":"../../artifacts/web-ext","runtime":"browser-wasm","configuration":"Release"}'
pwsh tools/serve-web.ps1 artifacts/web-ext -Port 8080
```

Open `http://localhost:8080/` in a browser with WebGPU. You should see the checkered cube with a comet trail circling it, the sphere, the waving robot, the video panel, a rising mist and a fountain of sparks. The controls need focus on the canvas.

| Control | Effect |
| --- | --- |
| Click on the cube or sphere | Runs a CPU raycast and changes the emission of the hit material |
| Hold the left button | Speeds up the cube's rotation |
| **L** | Toggles the point light. The sun and spot keep lighting the scene |
| **F** | Turns the scene's volumetric fog on or off |
| **G** | Switches between a cold, desaturated grade with vignetting and the neutral image |
| **T** | Brings in rain over three seconds, then removes it. Exposed surfaces get wet |
| **P** | Places a puddle in front of the camera, with reflections, a wet edge and one ring per second. Press it again to splash it |
| **O** | Turns the scene's screen-space ambient occlusion on or off, with a radius of 0.8 m |
| **N** | Rewrites the `World Text` sign above the cube and turns on the text fog |
| **C** | Removes the clouds from the sky through `Scene.Lighting`, then puts them back |
| **E** | Adds a script-created particle fountain over the sphere with a burst of 120 particles and the `spark.png` sprite the script loaded with `App.LoadTexture`, and sways its jet. The next presses give it a sprite the script paints every frame (a `DynamicTexture`), then the soft default, then remove it |
| **I** | Adds a trail from script (`new TrailEmitter`, `Scene.Trails`) that weaves a figure eight in front of the scene, fed one point a frame with `Update`. The next press makes it wider and longer and gives it `checker.png`, repeating every half meter; the third removes it |
| **K** | Dims the sun and adds a spot that throws a window the script painted (a `DynamicTexture`) on the ground, and gives the lamp a cube cookie of soft rays. The next press swaps the window for `checker.png`, narrows the spot with the `builtin:NarrowSpot` [IES profile](LIGHT_CHANNELS.md#ies-profiles) and leaves the sphere out of its light channels; the third removes the spot and the cube cookie and brings back the sun |
| **3** or a gamepad's **Y** | Shows pixel art in 2D: an orthographic main camera, a point light, a sprite the script draws and `checker.png`, both sampled as `TextureSampling.PixelArt`, a striped strip that repeats a 2x1 image, and Neutral tone mapping. The next press goes back. The button is the action `Pixel art` of `Controls.input.json` |
| **5** | Opens a 2D level above the scene: a Sprite animator, a pixel-perfect Camera 2D that follows the runner inside the level's bounds, and parallax pillars, drawn at art resolution. The next press draws at the canvas's resolution and shakes the camera; the third removes the level |
| **4** | Adds three sprites from script, two discs and a nine-slice panel, all from one sheet the script cuts into regions, and a [sprite rig](SPRITE_RIGS.md) of two bones that sways. The next press lights the panel, moves it to a sorting layer behind and swaps the image of the rig; the third removes them |
| **6** | Builds a tilemap from script, a wall of 40x2 tiles with a second layer in front. The next press digs the tile a ray from above hits; the third removes the map |
| **7** | Simulates 2D physics in front of the scene: crates that turn green where they land, a disc on a hinge and a character that walks to a wall. The next press throws a disc at the crates; the third removes it all |
| **8** | Hangs a wall lit by [2D lights](LIGHTS2D.md) alone: a swaying torch behind two discs that cast soft shadows, a spot light, a window from an image a script painted, a freeform puddle and an additive ember. The next press sharpens the shadows and lets the scene's lights in; the third removes the wall |
| **9** | Hangs a static wire and a simulated rope that falls over a beam. The next press cuts the rope in two; the third removes them |
| **0** | Swings a tail of discs on [spring bones](ANIMATION.md#spring-bones) from a peg, off the ball beside it. The next press blows a wind at it; the third removes it |
| **W** | Crosses three panes of coloured glass, sorted by distance. The next press averages their layers with [`Scene.Rendering.Transparency`](TRANSPARENCY.md); the third removes them |
| **D** | Gives the Robot [hitboxes](HITBOXES.md) from its skeleton and four poses a second, and shoots at its arm; the console names the bone. The next press takes both away |
| **.** | Shows a sign and a panel whose texts come from a [string table](LOCALIZATION.md). The next presses go through Polish, Greek, Russian and back to English. The button counts with the plural form of the language |
| **,** | Steps through the [quality tiers](QUALITY.md): Ultra, Low, Medium and back to High |
| **S** | Exports the robot with its skeleton and clip through `App.ExportGltf`, and the browser downloads `robot.glb` |
| **M** | Dresses the sphere in a material the script builds with `App.CreateMaterial` from two loaded images, a colour map and a normal map, and gives back its own surface on the next press |
| **Q** | Steps the sphere through the shading models a script sets on a `Material`: toon bands with an inverted hull outline, a clear coat over a pink sheen, then parallax relief from `checker.png` as a height map, tiled twice each way with `Material.Uv`. The fourth press gives the sphere its own surface back |
| **B** | Reads the maps of the `Checker.material.json` asset as textures (`Material.Albedo`, `NormalMap`, `HeightMap`), dresses the sphere in a green copy built from them, and gives back its own surface on the next press |
| **1** | Dresses the sphere in a surface graph built with `App.CreateGraphMaterial`: a checker of matte orange and polished dark squares, the same checker driving the colour and the roughness. The next press gives the sphere its own surface back |
| **A** | Loads or unloads `Accent`, with a transparent panel, a light and a 3D audio source |
| **R** | Reloads `Main` and unloads the additive scenes |
| **Enable audio**, then **Space** | Enables game audio and plays a tone |

A Canvas2D bar at the bottom summarizes the controls, after the `spark.png` icon drawn with `Canvas2D.DrawImage`.

### Captured mouse

A script captures the mouse by setting `mouse.Cursor.CursorMode = CursorMode.Raw`, as on desktop. The browser grants pointer lock only during a gesture. The page requests it when you click the canvas, and in the frame where the script wants it if a recent click is still active. An embedded page that denies pointer lock leaves the mouse free, and `mouse.Position` follows the cursor. With pointer lock, `mouse.Position` advances by the raw movements. **Esc** releases the mouse and the script sees `CursorMode.Normal` again.

### Configure static hosting

On a remote server, use HTTPS. Deploy the static files, including `vultured.js` and `vultured-runtime.js`, together with `_framework/`, `player.json`, `game.pack.json` and the parts `game.pack.000`, `game.pack.001` and so on. Include the precompressed `.br` and `.gz` files. The `_framework/` folder contains `Vultured.Web.dll`, `Vultured.Browser.dll` and `vultured.wasm`, the Mono WebAssembly runtime from the .NET SDK.

For a request to the original path, pick the precompressed file based on `Accept-Encoding`. When preferences are equal, use Brotli. Serve the original file if the client requests `identity`, or if no acceptable variant exists and the client allows `identity`. `tools/serve-web.ps1` applies the same negotiation for `GET` and `HEAD`.

- Set `Content-Encoding: br` for `.br` or `Content-Encoding: gzip` for `.gz`. Prevent the server or CDN from compressing again.
- Set `Vary: Accept-Encoding` on uncompressed responses too. If you send `Content-Length`, use the size of the file you serve.
- Use the MIME type of the original path. Serve `.wasm` as `application/wasm`, `.js` modules as `text/javascript`, and `.dll` files and package parts as `application/octet-stream`. The parts are already gzip-compressed and have no precompressed files: serve them as they are, without `Content-Encoding`.

### Split package

The web export does not publish `game.pack` whole. `WebPack` splits it into parts of 16 MiB of package data, `game.pack.000`, `game.pack.001` and so on, each compressed with gzip. Next to them it writes `game.pack.json` with the package size and, for each part, the name, the bytes to download, the package bytes it holds and the SHA-256 of the file. The page downloads four parts at a time (`fetchPack` in `vultured-runtime.js`), decompresses them with `DecompressionStream` and reassembles them into a single buffer for `BrowserPlayer.Load`.

- If a connection drops midway, the part resumes with a `Range` request from the first missing byte. If the server ignores the range or encodes the body, the part restarts from zero. Failed requests retry after 1, 2, 4 and 8 seconds, and every new byte resets the count.
- After five attempts in a row with no new bytes, the page shows the error and the **Retry** button. Clicking it resumes the downloads from where they stopped. An error outside the downloads shows the same button, which reloads the page.
- A part with a different SHA-256, for example a cached copy from an earlier export, is downloaded again without the cache. If it still does not match, the page asks you to upload the full export again.
- `player.json`, `mesh.wgsl`, the font, `assemblies.txt`, the .NET assemblies and `vultured.wasm` follow the same retry policy. The assemblies and `vultured.wasm` go through the .NET runtime's `withResourceLoader`. The runtime downloads in parallel with the package.
- During the download the page shows a bar in the center and the text `Downloading 37 / 71 MB`, then `Starting…` until the first frame.

The gzip compression of the parts does not depend on the server: the package travels compressed even on a host that does not negotiate `Content-Encoding`. Some hosts send the parts with `Content-Encoding: gzip`. The itch.io CDN recognizes the gzip bytes and sends them as they are, so the browser delivers the part already decompressed. GitHub Pages compresses it again instead, so the browser removes only the second compression and delivers the part as stored. The loader accepts both forms. It detects which one arrived from the first two bytes and checks the matching length in the manifest. An already decompressed part skips the SHA-256 check, which covers the compressed bytes. For itch.io, upload a zip with `index.html` at the root and without the `.br` and `.gz` files.

## Player API and limits

`Vultured.Browser` compiles the CPU scene and scripting sources shared with the desktop. The export generates a registry for all the `Behaviour` scripts of the project, so nodes built in code can use them too. Mono interprets the IL, and the Release publish applies trimming. Use the invariant culture in scripts meant for the web too. The `VULTURED_BROWSER` symbol marks browser-specific APIs in scripts compiled by the export.

### Scenes, rendering and assets

- Use `App.Scenes.Load(name)` to replace the active scene. Use `App.Scenes.LoadAsync(name, SceneLoadMode.Additive)` to add a scene. Unload it with `App.Scenes.Unload(name)`. Requests apply between frames. `LoadAsync` shows the name in `App.Scenes.Loading` and yields one frame before reading the scene on the browser thread.
- The active scene provides the main camera (`Scene.MainCamera`), the sun (`Scene.SunNode`), `Scene.Lighting` and `Scene.Rendering`. The player draws the meshes of all loaded scenes and lights them with the lights of all of them. `Lighting.ShadowDistance` controls the coverage of the 1024 px sun shadow map with 3×3 PCF. Set the distance to zero to skip the pass.
- Use `Node.Components.Surface` or a shared material. `App.Materials.Get("Materials/x.material.json")` returns the asset's shared `Material`: changes to base color, emission, roughness, metallic and alpha apply from the next frame to every node that uses it. `Register`, `Remove` and `Assign` work as on desktop. `Material.Albedo`, `NormalMap` and `HeightMap` return the maps as `Texture` objects, as on desktop (see [Textures from scripts](#textures-from-scripts)). A material from `App.CreateMaterial` draws the script textures it was given, and `App.SetMaterialAlbedo` replaces the albedo of any shared material (see [Textures from scripts](#textures-from-scripts)). The player supports albedo, normal map, G/B for roughness/metallic, R for occlusion, and emissive. Color maps are sampled in sRGB. During upload the player generates the mips, averaging in linear space for color maps. The HDR pass uses a GGX BRDF and sorts `AlphaMode.Blend` materials by the depth of the mesh center. Exposure, bloom and grading follow the Post-processing section.
- A glTF model in a scene is the node hierarchy with `glb:` Mesh Renderers that the editor creates. `Node.Components.Animator` on the root node names the file in `Asset` and picks the clip, start time, speed, loop and pause. When the scene loads, the player creates the desktop's `Animator` from it with `AnimatorSettings.Create` over `ModelInstance.Bind`, as SceneRuntime does, and advances every animator before the scripts each frame. The player applies the bone matrices of each skin to the vertices on the GPU in the geometry and shadow passes.
- `App.GetAnimator(node)` returns that `Animator`, with `Model.Clips`, `ClipIndex`, `Position`, `Playing`, `Loop`, `Speed`, `Select`, `Seek` and `Advance`, plus the blending, layers, events, root motion and constraints in [Animation](ANIMATION.md) (foot placement stands on **Body** colliders and on the terrain), and `App.SetAnimator(node, animator)` replaces or removes it, with the desktop's signatures. A script builds a new one from any `AnimatorSettings` over the model it reads with `App.Assets.LoadImported(key)`: `settings.Create(ModelInstance.Bind(((ModelAsset)App.Assets.LoadImported("robot.gltf")).Model, node))`. Before replacing an animator, call `Select(-1)` and `Model.Unbind()` on the old one so the new one binds the model in its bind pose, as on desktop; a model whose skin no animator binds draws in its bind pose. Clip sampling, the joint hierarchy and the skin matrices run in the engine assembly (`ModelInstance`, `Skeleton`, `SkinPose`), not in the interpreted script. As on desktop, editing `Node.Components.Animator` while the scene runs changes nothing until the scene loads again; the browser used to read the component every frame. The web sample's **J** key holds the robot's wave at 0.55 s, plays it once at triple speed, removes the animator and builds one from the component again. Animation adds no measurable CPU time per frame: in Chrome on a desktop CPU the sample's median frame CPU over three runs was 3.3 to 4.4 ms with the robot's animator looping and 3.5 to 4.0 ms with none.
- `Mesh` and `MeshRenderer` are the desktop's types. `App.GetMeshRenderer(node)` (or `node.MeshRenderer`) returns the node's renderer, whose `Mesh` and `Material` start as the shared read-only mesh and material of the component's keys, and `App.CreateMesh(data, usage)` makes a mesh the script can change with `SetGeometry`, `SetVertices`, `SetIndices`, `Edit`, `RecalculateNormals` and `RecalculateTangents`, released with the scene. Draw it with `node.AddMeshRenderer(mesh, material)`, `new Node(name, mesh, material)` or `GetMeshRenderer(node).Mesh = mesh`; copy an asset mesh with `App.CreateMesh(renderer.Mesh.Source)`. The edits, bounds and normals run in the engine assembly, shared with the desktop. The player uploads a script's mesh when a frame first draws it; after an edit, the first draw of the next frame writes the new geometry into the same WebGPU buffers, which grow to twice the size when the geometry outgrows them, so a mesh changed every frame costs one upload a frame however many nodes draw it. `MeshUsage` changes nothing in the browser beyond `Usage`, which turns `Dynamic` after repeated edits as on desktop. Disposing a mesh stops drawing it and frees its buffers at the end of the frame.
- `App.RebuildMeshCollider(node)` takes the triangles a node draws now for the mesh colliders of its Body and Colliders components, with the desktop's checks, and `App.Physics` and the character controllers query those triangles from then on (see [CPU queries and kinematic controller](#cpu-queries-and-kinematic-controller)). `App.SaveMeshAsset` throws `NotSupportedException`: the browser has no project folder to write a glTF into.
- Differences from desktop: the browser resolves a Mesh Renderer's keys when its `Mesh` or `Material` is first read and again whenever a script writes another key into the component, where the desktop resolves them once when the scene loads; a mesh or material a script assigned holds until its key changes. A renderer without a material draws its mesh with the mesh's own material (the glTF primitive's, or the default), where the desktop draws nothing. The web sample's **X** key shows a hidden ribbon whose mesh the script makes with `App.CreateMesh` and waves every frame, adds a tapered tower built from an editable copy of the cube's mesh with the cube's material, rebuilds the ribbon's collider and drops a ray on it, then hides both. Cost of the waving ribbon (225 vertices moved by the interpreted script, normals recomputed and the mesh uploaded every frame), as the median frame CPU time in headless Chrome on a desktop CPU: 4.30 ms before **X**, 4.54 ms with the ribbon waving and 4.35 ms with it hidden, over 80 samples each; alternating six times between waving and hidden, 40 samples each, the median difference was 0.4 ms within a drift of about 0.5 ms between rounds. A script mesh costs nothing in frames that do not edit it.
- The player downloads `game.pack` once, in the parts described in [Split package](#split-package). The ZIP index lets it open scene and asset entries on first use. `App.OpenAsset` opens a raw entry and `App.Assets.LoadImported` reads imported assets by key or GUID. Replacing and unloading a scene free its buffers, video textures and surface textures.
- An orthographic `Scene.MainCamera` lights surfaces, fits the sun shadow, fills the fog and fades soft particles by its own projection, as on desktop.
- The projection keeps the right-handed world, Y up, counterclockwise front faces and 0..1 depth. WGSL reads the rows of `System.Numerics` matrices as columns. The player undoes the Y flip of the Vulkan projection.

- The web export uses the KTX2 textures already baked for the desktop, BC7 for color and BC5 for normal maps, and drops mip levels above 512 px for colour images and 256 px for normal maps and linear data (`WebAssetSize`). Images with the **Point** filter stay whole, and an asset's **Web size** import setting replaces the limit (see [Pixel art and web size](EDITOR.md#pixel-art-and-web-size)). If the adapter exposes `texture-compression-bc`, the player uploads the blocks as they are. Otherwise it decodes them to RGBA8 on the CPU. The shader rebuilds the Z of normal maps from X and Y.

The web features match the existing inspectors for Lighting, Exposure, Surface, Mesh Renderer, Animator, Body, Character, Audio source and Video player. The window shows one camera; other cameras render into textures (see [Views into textures](#views-into-textures)). Terrain draws with its layers and holes but without grass and plants; [Terrain layers, holes and sculpting](TERRAIN.md#in-the-browser) lists what differs. [Morph targets](ANIMATION.md#morph-targets) draw with the same limit of 32 at a time; the CPU adds them when a weight changes.

### Local lights and volumetric fog

- Each frame the player picks up to 16 local lights among the point, spot and area lights of all loaded scenes (`WebSceneRendering.SelectLights`). It drops lights that are off and those whose range does not reach the frustum. It sorts the rest by how far the camera is outside their range, then by distance from the source. A torch carried by the camera therefore always stays on. The color is `Color * Intensity`, as on desktop (`LightGather`).
- The lights use the desktop's `GpuLight` layout (`LightPacking`) and the same attenuation, cone and BRDF as `surface_lighting.glsl`. The web has no clusters: every fragment and every froxel tests all the lights of the frame.
- [Light channels and IES profiles](LIGHT_CHANNELS.md) work as on desktop on surfaces, sprites, water and fog. `ShadowChannels` affects only the sun.
- `FogScattering` of a point or spot light works as on desktop. `Scene.Rendering.Fog.BeamQuality` does nothing: the browser has no shadow maps for these lights, so their [light beams](LIGHT_BEAMS.md) shine through walls.
- Area lights use linearly transformed cosines with the desktop's `ltc_ggx.bin` table, loaded once as a texture. By default an emissive rectangle shows the light source. Disable **Show plane** in the inspector or set `App.GetLight(node)!.ShowPlane = false` to hide the rectangle. The light, including its `AreaLightSettings.Image` and specular highlights, still reaches surfaces.
- `SpotLightSettings.Cookie` projects the image into the cone as on desktop, in the fog too. `PointLightSettings.Cookie` tints a point light by direction with its six face images, on surfaces and in the fog. Spot cookies and area light images share 8 layers of 256 px with mips, and point cookies 4 slots of six such layers in the same array. When the layers run out, the image unused for the longest gives up its layer.
- A script reads and replaces the cookies through `App.GetLight(node)`, as on desktop: `Light.Cookie` is the spot cookie or area light image and `Light.CubeCookie` the point cookie. Loading resolves them from the settings keys; a script assigns any `Texture` (a package image from `App.LoadTexture`, its own pixels or a `DynamicTexture`) or a `CubeTexture` (`new CubeTexture(size, rgba)`, `CubeTexture.Generate`), or null to remove it. A new key in the settings resolves again. As on desktop, a light copies the texture into its layer when it first uses it: later changes to a `DynamicTexture`'s pixels do not reach the cookie while it keeps its layer. `CubeTexture.FromFiles` reads files, so it fails in the browser.
- The browser samples a point cookie face by face from the 2D array, with the Vulkan cube orientation of `CubeTexture.Direction`; the desktop uses a cube array with 128 px faces. Filtering does not blend across face edges, so a sharp cookie can show a faint seam where faces meet.
- Cost: a cookie adds no CPU work per frame once it has its layer. Filling layers is CPU work in the frame where a light first uses the texture, because the player resamples it to 256 px in C#: about 11 ms per layer in headless Chrome on a desktop CPU, so a cube cookie (six layers) and a spot cookie together took 77 ms in that frame. Load and assign cookies when a hitch does not matter, such as at scene start. On the GPU, each cookie adds one texture sample per lit pixel and froxel.
- `Scene.Rendering.Fog` (`VolumetricFogSettings`) drives the volumetric fog with the same compute steps as the desktop: a grid of 160 × 90 × 48 `rgba16float` froxels, injection with height fog, `Add` and `Clear` volumes, wind-driven noise, the sun with its shadow map and local lights with Henyey-Greenstein phase, temporal reprojection and integration. The fog covers opaque surfaces, transparent surfaces and the sky. The density is the maximum of the scene's and `WeatherState.FogDensity`, and the weather's wind moves the noise (`FogHistory`, shared with `VolumetricFogPass`). A script can change every setting, or the volumes with `Scene.Rendering.Fog.SetVolumes`, at runtime.
- The fog uses the web's single-cascade sun shadow map, like the desktop without ray tracing. `Rendering.RayTracing.Shadows` has no effect on the web: WebGPU exposes neither ray queries nor acceleration structures.
- Point, spot and area light shadows are desktop only for now, although WebGPU allows them. The browser accepts `CastShadows` and the other shadow fields of the light settings, `Light.CastShadows` and `Light.ShadowSoftness`, and `PointShadowBudget`, `SpotShadowBudget`, `SpotShadowDistance` and `SoftShadowQuality` in `Scene.Rendering`, keeps and saves their values, and draws the lights without shadows. The build report warns about each light it affects.

### Weather

- `Scene.Weather` (`WeatherSystem`) advances every frame with the simulation clock, after the scripts, as in `Application`. A script changes the preset with `Scene.Weather.SetPreset` or assigns a new `WeatherSystem`. The transition lasts `TransitionSeconds`.
- The weather dims the sun and sky, thickens and darkens the clouds and brings its own wind (`WeatherRendering.Apply`, shared with the desktop). The ambient lighting baked from the sky also reads the dimmed sky. In thunderstorms the lightning adds its point light and the thunder plays with the delay of its distance, as on desktop.
- Rain, snow, wetness and ground snow use the desktop's occlusion map: 512 × 512 texels of depth seen from above, over 64 m around the camera. Opaque surfaces inside its view write to it, so the ground under a roof stays dry.
- Exposed surfaces darken, turn glossy, form puddles with rain rings and gather snow, using the math of `weatherSurface` in `surface_lighting.glsl`.
- Raindrops, snowflakes, splash rings and their four droplets are instanced quads around the camera, in the desktop's amounts (`WeatherRendering.PrecipitationCounts`). They are drawn after transparent surfaces, with the scene depth read-only: they vanish under roofs, fade where they touch geometry and take the sky's brightness and the fog, as in `precipitation.frag`. As on desktop, local lights do not light them.
- [Weather profiles, schedules and Weather regions](WEATHER.md) work as on desktop. `mesh.wgsl` blends the eight regions nearest the camera into the rain, snow, wetness and snow cover of each surface, drop and water ripple, as `weatherAt` in `common.glsl` does; the sky, light, fog, wind and exposure take the weather where the camera is.
- Not yet ported, not used by Vesper Lane (which uses rain): the visible lightning bolt in thunderstorms and the arcs of the `ElectricArc` component, which the desktop draws as ribbons with `electric.frag`. On the web the lightning lights the scene and the sky, but the bolt is not visible. WebGPU allows it.

### Sky and clouds

- The sky is the desktop's gradient sky (`skyRadiance` and `sky.frag`): zenith, horizon and ground from `Scene.Lighting`, the sun disc and its halo, the clouds, the lightning glow in thunderstorms and the volumetric fog. It is drawn after opaque surfaces, where the depth stayed on the far plane.
- The clouds follow `clouds.glsl`: a layer of Perlin-Worley noise between `CloudAltitude` and `CloudAltitude + CloudThickness`, with `CloudCoverage`, `CloudDensity` and `WindVelocity`, marched toward the sun with two light samples. The weather thickens them, darkens them and moves them with its wind. A script changes them with `Scene.Lighting = Scene.Lighting with { ... }`, and the next frame uses them.
- As on desktop, the march (24 steps) runs at half resolution where the scene shows the sky. A temporal filter blends it with the reprojected previous frame, shifted by the elapsed wind (`CloudHistory`, shared with `Renderer.Clouds.cs`). The sky then resamples it at full resolution, ignoring samples covered by geometry.
- The two noise volumes (128³ for shape, 32³ for erosion) are computed once per device with a compute shader that uses the same hash as `CloudNoise`. Every voxel matches the desktop's within one 8-bit step.
- Water reflects the sky with its clouds from the prefiltered cubemap, as on desktop.
- With `CloudShadowStrength` above 0 the clouds shade surfaces, water and fog: one 512 × 512 `r16float` map a frame, marched through the same noise as the sky (`cloud_shadow_fragment`, the twin of `cloud_shadow.frag`).

### Ambient lighting

- The player bakes the `IblMaps` maps with the same shaders as the desktop: the sky with clouds into a 256 px cubemap with mips (`env_sky.frag`, without the sun disc), the 128 px GGX prefiltered copy with one roughness per mip, the 32 px irradiance and the 128 px split-sum BRDF table.
- Surfaces, water and fog read them as on desktop: irradiance for the diffuse part, the prefiltered cubemap and BRDF table for the specular part, and upward and downward irradiance for the fog's ambient light. Material occlusion dims only this light.
- The sky is baked again when `Scene.Lighting` or the weather changes, at most every 0.1 s, and every 10 s while the clouds move (`IblSchedule`, shared with the desktop). A new device bakes everything again.
- Not yet ported, not used by Vesper Lane: the equirectangular HDR skybox (`SceneRendering.Skybox`), which on desktop replaces the sky in the cubemap (`env_equirect.frag`). WebGPU allows it.
- Not yet ported, not used by Vesper Lane: the physical time-of-day sky (`TimeOfDay`), with its atmosphere LUTs computed in compute shaders, the moon and the stars. WebGPU allows it.

### Screen-space occlusion and reflections

- `Scene.Rendering.ScreenSpace` drives the same passes as the desktop's `ScreenSpacePasses`. A prepass writes depth, wet roughness and normals of opaque surfaces. GTAO (`screen_gtao.frag`) and the Hi-Z reflection trace (`screen_reflections.frag`) run at half resolution. A 3 × 3 filter blends them with the reprojected history, and a bilateral upsample brings them back to full resolution.
- `AmbientOcclusion`, `OcclusionRadius` and `OcclusionStrength` darken the ambient light of opaque surfaces with the desktop's multi-bounce and specular occlusion. `Reflections`, `ReflectionDistance` and `ReflectionThickness` replace the cubemap with the previous frame's scene where the ray finds it, blurred by mip according to roughness.
- [Reflection probes](REFLECTIONS.md) lie under the screen-space reflections, as on desktop. The player reads the scene's baked pictures from the package into one `rgb9e5ufloat` cube array and blends and projects them as the desktop does. It takes no pictures at runtime: a realtime probe keeps its baked one, `ReflectionProbe.Capture()` does nothing, and a probe without a bake leaves the sky.
- Constants and history come from `ScreenSpaceHistory`, shared with the desktop. A script changes the settings at runtime, and the history restarts on the next frame.
- The surface shader reads 25 textures per stage, nine more than the WebGPU minimum. The player requests `maxSampledTexturesPerShaderStage` 25, and on an adapter that does not grant it, it stops with an error. Desktop adapters grant more: Chrome reported 48 on an RTX 3060.
- The HDR copy that reflections read on the next frame stays within the finite half-float range, on web and desktop (`screen_reduce.frag`). This keeps a saturated pixel from spreading frame after frame through the surfaces that reflect it.
- `Rendering.RayTracing.Reflections` has no effect on the web: WebGPU exposes neither ray queries nor acceleration structures. Reflections stay screen-space.

### World text

- The World Text component (`WorldTextSettings`) creates the same `WorldText` as the desktop when the scene loads. Scripts find it in `Scene.WorldTexts` and change its text, colors, size and orientation at runtime. The next frame draws them.
- `WorldTextBatcher`, shared with `WorldTextRenderer`, prepares the glyphs: per font, first the depth-tested labels and then the foreground ones, each group from back to front. The shader is `world_text.frag`: a distance field with outline and shadow, then exponential fog toward the horizon with `Rendering.WorldTextFogDensity`. As on desktop, text is drawn after rain and snow and skips the volumetric fog.
- The font is the page's Inter Regular, where the desktop uses the first system font. The distance field atlas is baked once per session, on the first scene with text, in about one second of WASM.

### Particles

- The Particle emitter component (`ParticleSettings`) creates the same `ParticleEmitter` as on desktop when the scene loads (`AuthoredEmitters`, shared with `SceneRuntime`). As on desktop, the player reads the component only at scene start: adding, changing or removing `Node.Components.Particles` later does not create or remove an emitter. Each frame, after the scripts, the emitter follows its node's position, turns the component's direction with the node, and spawns only while the node and its parents are visible. Then every emitter in `Scene.Emitters` of every loaded scene steps.
- Scripts add, change, burst and remove emitters through `Scene.Emitters`, `new ParticleEmitter(...)` and `Burst`, with the same code as on desktop.
- `ParticleBatcher`, shared with the desktop `ParticleRenderer`, packs the frame in the engine assembly. Alpha particles of all loaded scenes are merged and sorted back to front, and additive particles follow in emitter order. Consecutive particles with the same sprite and blend mode form one instanced draw of camera-facing quads. One call per frame hands WebGPU every instance, 52 bytes each. The particles are drawn after rain and snow and before the world text, before post-processing, depth-tested against the scene without writing depth. Per-particle colour (HDR for additive emitters), size, rotation, `SoftnessDistance` (the fade near opaque surfaces) and the volumetric fog match `particle.frag`.
- Fan emission (`Shape`, `FanAngle`, `FanThickness`, `FanAxis`) and velocity stretching (`VelocityStretch`, `MaxStretch`) run in the shared `ParticleEmitter` and `ParticleBatcher`, so they behave as on desktop. The web particle vertex shader draws a stretched particle as particle.vert does: a streak from its head at the particle back along its velocity, turned to face the eye, which shortens to a round quad when it points at the camera.
- The sprite is `ParticleEmitter.Texture`, as on desktop: the component's `Texture` from the game package (sampled as sRGB colour with mips), or any texture a script sets, such as one from `App.LoadTexture` or a `DynamicTexture`, whose painted rectangles reach the GPU every frame. A script can change the sprite of a live emitter or set it back to null. Without one, or once it is disposed, the emitter uses the same soft round default as the desktop. If a component's texture is missing from the package, the player logs a warning and uses the default. Emitters that share a texture and a blend mode share a draw. Emitters of components that name the same texture share one `Texture` for the session; each `App.LoadTexture` call returns a new texture, as on desktop.
- A frame draws at most 32,768 particles, alpha particles first, as on desktop.
- The simulation (`ParticleEmitter.Update`) and the packing run in the Mono interpreter, so the CPU limits the particle count. The table shows measurements from headless Chrome on an Intel Core i5-13600KF with an RTX 3060, from `?profile` (`vulturedWeb.stats().cpu` and the GPU timestamp of the scene passes). Half of the particles are alpha and half additive. At 10,000 particles, about 1.7 ms goes to the simulation, 1.6 ms to the sort and packing, and 0.25 ms to the upload.

| Live particles | CPU per frame | GPU scene passes | Frame rate (uncapped) |
| ---: | ---: | ---: | ---: |
| 0 | 1.45 ms | 0.33 ms | 166 fps |
| 2,000 | 2.19 ms | 0.37 ms | 163 fps |
| 10,000 | 5.03 ms | 0.66 ms | 165 fps |
| 30,000 | 13.8 ms | 0.75 ms | 71 fps |

Each particle costs about 0.4 µs of CPU per frame. At that rate this machine keeps about 25,000 particles at 60 Hz (estimated from the rows above). On a CPU three to four times slower, such as a laptop or phone, plan for 5,000 to 10,000.

### Trails

- The Trail component (`TrailSettings`) creates the same `TrailEmitter` as on desktop when the scene loads (`AuthoredTrails`, shared with `SceneRuntime`), with its texture from the game package. As on desktop, the player reads the component only at scene start. Each frame, after the scripts, the trail ages its samples and follows its node's position while the node and its parents are visible, and forgets its samples while hidden.
- Scripts add, feed, change and remove trails through `Scene.Trails`, `new TrailEmitter` and `Update`, with the same code as on desktop. Width, `WidthCurve`, `Color`, `MaxAge`, `MaxLength`, `MinDistance`, orientation, `MetersPerV`, corner subdivisions, blend, `SoftnessDistance` and `Texture` all take effect on the next frame. `TrailEmitter.Texture` takes any `Texture`: a component's image, one from `App.LoadTexture` or a `DynamicTexture`; without one, or once it is disposed, the ribbon is plain white tinted by its colour, as on desktop.
- `TrailBatcher`, shared with the desktop `TrailRenderer`, builds every ribbon of all loaded scenes in the engine assembly (`TrailEmitter.Build`, camera-facing or flat) into one vertex list, 36 bytes a vertex. Alpha trails are drawn back to front by the depth of their middle and additive ones follow, one triangle strip per trail. One call per frame hands WebGPU every vertex. Trails are drawn after rain and snow and before the particles, as on desktop, depth-tested without writing depth and unculled. The texture repeats along the trail, the soft fade near opaque surfaces and the volumetric fog match `trail.frag`, and additive trails keep their HDR colour.
- Cost: with the sample's comet and the **I** trail (about 300 vertices together, rebuilt every frame), the median frame CPU time in headless Chrome on a desktop CPU was 3.92 ms with the comet alone, 3.90 ms with the script's white trail added and 3.99 ms once it was 0.45 m wide and textured, the medians of three alternating rounds of 40 samples each. The difference is under the noise of about 0.3 ms between rounds. The GPU work is one strip per trail in the transparent pass.

### Tilemaps

- The Tilemap component and `App.GetTilemap` work as in [Tilemaps](TILEMAPS.md), with the same script code as on desktop. A chunk of 32x32 tiles uploads once, when it is first in view or its tiles change, and is one instanced draw, plus one for each kind of animated tile in it. Rays, overlaps and character controllers meet the colliders of the tiles.
- An export contains the `.tileset` files its scenes name, with their texture and normal map.

### 2D physics

- Rigid body 2D, Joint 2D, Character 2D, `App.Physics2D` and the callbacks run the desktop's code, so [2D physics](PHYSICS_2D.md) behaves the same here. Keep to about 100 bodies in motion: see [Cost](PHYSICS_2D.md#cost).

### Sprites

- The Light 2D and Shadow caster 2D components, `App.GetLight2D` and `App.GetShadowCaster2D` work as in [2D lights and shadows](LIGHTS2D.md#in-the-browser), which lists what differs.
- The Sprite component, regions, atlases, sorting layers and `App.GetSprite` work as in [Sprites](SPRITES.md), with the same script code as on desktop. `SpriteBatcher`, shared with the desktop `SpriteRenderer`, sorts and packs the frame, and the player draws one instanced call for each run of sprites that share textures and lighting.
- An export may shrink a sprite's image (`WebAssetSize`). The regions stay in pixels of the imported image, so scripts and sizes do not change.
- The Sprite animator, the Camera 2D and `Sprite.Parallax` run the desktop's code. With `Upscale` the scene's targets take the small size and the last pass enlarges the picture on the canvas; the game UI keeps the canvas's resolution.
- [Sprite rigs](SPRITE_RIGS.md) draw with the same batches and script code. `mesh.wgsl` bends their vertices as `sprite_skin.vert` does.
- A view with a `Target` does not draw sprites, as with particles and trails, and is not enlarged.

### Decals

- Decal components (`DecalSettings`), the temporary decals scripts spawn through `App.Decals` (the active scene's `Scene.Decals` pool) and the runtime textures of `App.GetDecal(node).Material` draw as on desktop, with the same API and no `#if`. Each decal projects along its node's local +Z into a box of `Size`, with albedo and normal maps, tint, `Blend`, `AlbedoWeight`, `NormalStrength`, `Roughness` and `Metallic`, `SortOrder`, `ReceiveMask` against the receiving node's layer mask, and the grazing (`AngleStart`, `AngleEnd`) and distance (`FadeStart`, `FadeEnd`) fades. `Scene.DecalsEnabled` turns them off, `DecalPool.Budget` evicts the oldest decal, and pool decals expire on the simulation clock after the scripts, as on desktop. A script edit takes effect on the next frame.
- `DecalBatcher`, shared with the desktop `Renderer`, collects the decals of every loaded scene, sorts them by sort order, culls them against the view and their fade distance, packs them in the desktop's 144-byte layout and bins them into 32 × 18 screen tiles. One call per frame hands WebGPU the decals and tile lists, and nothing while no decal is visible. Every opaque surface, in the forward pass and the screen prepass, applies the decals of its tile in order before lighting, with the code of `decal_surface.glsl`. Blended surfaces receive no decals, as on desktop.
- The ground that water soaks with `WaterSettings.WetShore` is one of these decals, as on desktop.
- Differences from desktop: the decal images share one sRGB array of 128 px layers with mips, 32 layers for albedo and 32 for normal maps, where the desktop has 128 of each; past that, a decal whose texture finds no free layer this frame is skipped and the player warns once. Normal maps are stored sRGB-encoded so that sampling returns their values. As on desktop, a texture is copied into its layer once, so later changes to a `DynamicTexture` do not reach the decal. A `VideoTexture` draws the decal with its tint only. Decal images count as one more sampled texture, so the player now needs 20 sampled textures per shader stage.
- Cost: with the sample's authored decal and six impacts (seven decals over about a fifth of the screen), the GPU time of the geometry pass in headless Chrome on a desktop GPU was 0.237 ms against 0.231 ms with decals off, the medians of three alternating rounds; the median frame CPU time (3.12 ms against 2.96 ms, and 3.99 ms against 4.25 ms in a second run) moved within the noise of about 0.3 ms between rounds. Filling a decal image layer costs CPU in the frame a texture first uses it, as for cookies, at a quarter of a 256 px light image.

### Water

- The Water component (`WaterSettings`) works as on desktop: rectangles, circles, the mesh of the node's Mesh Renderer, and infinite ocean, with still water, flowing water with a flow map, and analytic waves (`Gerstner` and `Stylized`). `App.GetWater(node)`, `App.WaterAt` and `App.SplashWater` return the same `WaterBody` as the desktop. A script changes the level, settings or shape at runtime and the next frame draws them.
- The values of each surface reach the shader from `WaterSurfaceUniforms`, shared with `WaterRenderer`. Water is drawn after opaque surfaces on a copy of HDR color and depth, with refraction and Beer-Lambert absorption, fresnel, sky reflection, the sun, point light reflections, the thin shore (`ShoreBlend`) and the rain rings of `water_fragment.glsl`. As on desktop, it skips the volumetric fog.
- With `ScreenReflections` and `Scene.Rendering.ScreenSpace.Reflections` on, still and flowing water enters the prepass as a flat surface and the material SSR pass traces it. The water shader then bends the lookup with the ripples, as `water_fragment.glsl` does.
- The ripple grids (128 × 128) advance at 120 steps per second with the same compute shader as `water_ripple.comp`. Rain from the active scene falls on the water wherever nothing shelters it, with the same upward raycast as the desktop against the meshes of Mesh Renderers and models. The web does not simulate the CPU copy of the grids (`RippleGrid.Step`): interpreted WASM cannot handle 16,384 cells per step. `WaterBody.GetHeight` therefore does not include ripples on the web.
- The [underwater view and caustics](UNDERWATER.md) are drawn for every water the browser draws, with the desktop's settings, `Scene.Underwater`, `App.GetSubmersion` and muffled sound. [What differs](UNDERWATER.md#in-the-browser) is listed there.
- `WetShore` wets the ground around rectangles, circles and meshes with the decal the desktop adds for each body of water (see [Decals](#decals)).
- Not yet ported, not used by Vesper Lane: the `Realistic` ocean, which on desktop computes the spectrum with FFT in compute shaders. On the web it is not drawn, and the player reports it once in the log. WebGPU allows it.
- The Ripple component (`RippleSettings`) leaves a ring at each interval on the given water or on the water under the node, as on desktop (`WebRipples`).
- Splashes from bodies falling into water (`BodySplashes`) follow PhysX dynamic bodies, which the browser does not run.
- `Buoyancy`, `Density`, `LinearDrag`, `AngularDrag` and the current of a Water component keep their values but float nothing in the browser, for the same reason. `WaterBody.CurrentAt` works.
- Not yet ported, not used by Vesper Lane: liquid (the Fluid component, `FluidSettings`). The web player neither steps the particles nor draws the screen-space surface (`fluid_*.frag`), so `App.GetFluid(node)` returns a volume that the player neither fills from its Fill box nor steps. The player reports it once in the log. The solver runs on the CPU and the passes need nothing WebGPU lacks, but interpreted WASM cannot step thousands of particles per frame.

### Textures from scripts

- `Texture` and `App.LoadTexture(key, srgb, normal)` have the desktop's signatures, so the same script loads a project image and uses it in the browser: as a material map (`App.CreateMaterial(color, albedo, normalMap, heightMap)`, `App.SetMaterialAlbedo`), a particle sprite (`ParticleEmitter.Texture`), a trail image (`TrailEmitter.Texture`), a water map (`WaterBody.FlowMap`, `WaterBody.NormalMap`) or a Canvas2D image (`Canvas2D.DrawImage`). `srgb` samples the image as colour; `normal` as a normal map, whose Z the shader rebuilds.
- Loading is synchronous. The game package is in memory before the first frame, so `App.LoadTexture` returns a texture with its `Width`, `Height` and `MipLevels` set, and throws `FileNotFoundException` if the image is not in the package. The player uploads the texture when a pass first draws it, once for every scene and pass that uses it.
- The export packages every asset a script names in a string literal, such as `App.LoadTexture("spark.png")`, together with what the scenes reference and `build.extraAssets`. This applies to desktop exports too. A key built at runtime, such as `$"Textures/{name}.png"`, is not found by the export: list those images in `build.extraAssets`. Prefabs follow the same rule, with or without their `.prefab.json` ending: see [Spawn nodes at runtime](EDITOR.md#spawn-nodes-at-runtime).
- The texture constructors and factories have the desktop's signatures: `new Texture(App.Graphics, width, height, rgba, srgb)`, `Texture.FromMemory`, `Texture.FromStream` (PNG, JPEG or KTX2) and `Texture.SolidColor`, and `new DynamicTexture(App.Graphics, ...)`. In the browser `App.Graphics` is a placeholder for the one WebGPU device. The player keeps the pixels on the CPU so that a new device receives them again, and generates the mips when it uploads them. `Texture.FromFile` throws `PlatformNotSupportedException`: the browser has no file system, so use `App.LoadTexture` or `App.OpenAsset` with `Texture.FromStream`.
- A texture's `TextureSampling` (filter, wrap, mipmaps) works as on desktop, from the import settings or from the `sampling` argument of `App.LoadTexture`, `Texture.FromMemory`, `Texture.FromStream` and the constructor. Water maps keep a repeating linear sampler. The export applies its automatic size limit before a script chooses a sampling, so for an image that only a script filters with points set **Web size** to **Full size** in the import settings.
- The caller owns a texture, as on desktop. `Dispose` frees the GPU copy at the end of the frame, and what still draws with the texture falls back to a default: the material's own map (white when it has none), the soft sprite for particles, flat water for a water map, and a plain rectangle in the tint colour for a Canvas2D image. A `DynamicTexture` that no pass draws during a frame is also freed and uploads again whole when it is drawn again.
- `Material.Albedo`, `NormalMap` and `HeightMap` return a `Texture`, as on desktop, so code such as `App.CreateMaterial(tint, asset.Albedo, asset.NormalMap)` or `App.SetMaterialAlbedo(other, asset.Albedo)` runs unchanged. Each returns the script's texture when one was set (`App.CreateMaterial`, `App.SetMaterialAlbedo`), else the image the material asset names, else white for `Albedo` and null for the other two. The material creates the texture of an asset image at the first call, reading only the image's size from the package, and returns the same object afterwards; it owns that texture, so do not dispose it. Differences from desktop: the asset's map drawn by the material and the texture the getter returns upload as two GPU copies when both are drawn. The getters cost nothing per frame: in Chrome the sample's **B** press, which reads both maps, builds a material and uploads its images, took one frame of 20.5 ms against a 7.3 ms peak before it, and the mean CPU frame stayed at 3.5 ms.
- `App.CreateMaterial` takes a `heightMap` that `Material.Displacement` draws as parallax relief (see [Toon shading, material layers and relief](#toon-shading-material-layers-and-relief)). `Texture.View`, `Sampler`, `PixelFormat`, `GpuBytes` and `IsBlockCompressed` are Vulkan objects and statistics of the desktop renderer and do not exist in the browser.

### Toon shading, material layers and relief

- The browser `Material` has the desktop's toon, outline, layer and displacement members with the same signatures: `ShadingModel`, `ToonBands`, `ToonRamp`, `ToonShadowThreshold`, `ToonSpecularStrength`, `ToonRimStrength`, `OutlineColor`, `OutlineWidth`, `Layers`, `LayerMaps` and `Displacement`. They read and write the material's surface settings, so a script change reaches every node that draws the material on the next frame, and the Surface component and material assets draw the same fields. `ShadingConstants` packs them for the shader with the desktop renderer's limits.
- `Uv`, `NormalUv`, `Projection`, `TriplanarScale` and `TriplanarSharpness` place a material's textures as on desktop, scroll included, in the colour, shadow, prepass and outline passes. `map_surface` in `mesh.wgsl` follows `surface_mapping.glsl`, and `TextureMapping` packs the values for both. See [Import and reuse assets](EDITOR.md#import-and-reuse-assets) for the fields and their limits.
- Material instances and the overrides of a Mesh Renderer work as on desktop, from assets, scenes and scripts, with the same API. An exported instance ships with its parents, so a script's change to a parent reaches it. The browser draws each object in a call of its own either way, so overrides save no draw calls there. See [Material instances](EDITOR.md#material-instances).
- [Marks in snow, mud and sand](GROUND_MARKS.md#in-the-browser) have the names of the desktop: `Scene.GroundMarks` with `Stamp`, `Track`, `Clear`, `DepthAt` and `Save`. Characters and scripts leave them. The ground is shaded as pressed in, but its geometry stays.
- Toon shading follows `surface_lighting.glsl`: `ToonBands` analytic steps (2 to 16) or the asset's `ToonRamp` strip, fetched without filtering; the step highlight scaled by `ToonSpecularStrength`; the sun only where its shadow is lighter than `ToonShadowThreshold`; sky light from the irradiance straight up with screen-space AO; the rim light; and the toon form of area lights, which keeps their footprint and image.
- Outlines are the desktop's inverted hulls: with the scene's `Rendering.Outlines.InvertedHull` on, every opaque material with an `OutlineWidth` above zero draws its back faces pushed out along the normals by that many framebuffer pixels (at most 12), in `OutlineColor` through the volumetric fog, after the opaque pass. The screen-space outline pass (`Outlines.ScreenSpace`) is not drawn in the browser.
- Layers follow `layeredDirect` and `layeredEnvironment` for lit surfaces with a lighting layer, as on desktop: the clear coat (`ClearCoat`, `ClearCoatRoughness`, a Kelemen-visibility GGX lobe on top that dims the base, and its own reflection of the environment), the sheen (`SheenColor`, `SheenRoughness`, the Charlie lobe with Neubelt visibility and energy compensation from the BRDF table's third channel, which the player now integrates as the desktop does) and `IndexOfRefraction` for the dielectric reflectance. Area lights light layered surfaces with the desktop's four-point quadrature. Toon surfaces take no layers, as on desktop.
- `Displacement` draws parallax occlusion mapping from `HeightMap` (the asset's height map or the one given to `App.CreateMaterial`) as `displacement_fragment.glsl` does: the UV Jacobian, 8 to 32 steps by view angle with a refined hit, the fade between 12 and 40 m and at grazing angles, and the relief's self-shadow on the sun. The relief moves every map and the screen-space prepass normal.
- Vertex colors (`Vertex.Color`, glTF `COLOR_0`) multiply the albedo and its alpha as on desktop, and `Material.VertexColors` turns them off. `App.GetModelReport`, `App.GetModelVariants`, `App.GetModelVariant` and `App.SetModelVariant` work on the models of the package ([Models](MODELS.md)).
- Differences from desktop: the layer maps (`LayerMaps`, glTF clear coat, sheen and the Surface component's `ClearCoatNormalMap`) are not drawn, so the factors apply uniformly and the coat follows the geometric normal; anisotropy, transmission, iridescence, subsurface and `DoubleSided` are kept but not drawn. WebGPU has no tessellation, so `DisplacementMode.Tessellation` draws as parallax, as on a desktop GPU without tessellation, and `ParallaxDepthWrite` and `MaxTessellationFactor` change nothing; Dynamic layers still blend on a surface with relief. The height map and toon ramp are two more sampled textures, so the player now needs 22 per stage.
- Cost: with the sample's sphere (about 2 % of a 1280 × 720 frame) toon with a 3 px hull, layered, or with relief, the GPU time of the geometry pass in headless Chrome on an RTX 3060 stayed within 0.004 ms of the plain sphere over five alternating rounds (minimum 0.262 to 0.266 ms, median 0.624 to 0.634 ms; the spread between the two is the GPU's clock state), and the median frame CPU time (3.5 to 4.1 ms) moved within the noise between rounds. Parallax costs up to 44 height samples per pixel within 12 m, so a surface filling the screen costs more than this sample shows; beyond 25 m it costs one sample. A hull is one more draw of its mesh.

### Surface graphs

- Surface graphs draw as on desktop: the Surface component's and material assets' `Graph`, and `App.CreateGraphMaterial(graph, color, albedo)` with the same signature and the same checks (the desktop's `ArgumentException` for more than 64 nodes, a node that reads a later one, a missing output or a value that is not finite). The colour output multiplies the base colour and the roughness output replaces the material's, before Dynamic layers, decals and weather, as the desktop's generated `surface` function does.
- The desktop compiles each graph to GLSL. The browser has no runtime shader compiler for that, so `SurfaceGraph.Pack` turns the graph into rows of a node table in the engine assembly, the player sends the table only when the frame's graphs change, and `mesh.wgsl` evaluates the rows of the draw's graph in order in the forward and screen prepass fragments. No graph needs a pipeline of its own.
- Differences from desktop: a graph the desktop would reject draws its base surface in the browser, with one warning in the log, where the desktop fails to load it.
- Cost: the sample's 7-node graph on the sphere (about 2 % of a 1280 × 720 frame) adds about 0.05 ms of GPU time to the geometry pass in headless Chrome on an RTX 3060 (0.27 to 0.32 ms); surfaces without a graph stay within 0.01 ms of the shader without graphs, and the CPU within the 0.3 ms noise.

### Custom shaders

- A material's custom shader draws from its WGSL twin, `Name.shader.wgsl`, with the parameters of the GLSL file, material instances and per-object overrides as on desktop. [Custom shaders](SHADERS.md#in-the-browser) has what the twin needs and what a surface with one does not draw. `App.CreateShaderMaterial`, `App.SetShaderParameter` and `Material.Parameters` have the desktop's names.
- `WebShader.Module` puts the twin into a copy of `mesh.wgsl`, with a prefix on its own names, and `webgpu.js` compiles pipelines for the kind of surface that asked: opaque or blended, mirrored, outlined. They compile in the background and the object draws once they are ready.
- The shader's textures take the bindings of Dynamic layers, the toon ramp and the height map, which keeps the draw inside WebGPU's texture limit.

### Views into textures

- `App.CreateViewTexture`, `App.CreateViewMaterial`, `Canvas2D.DrawImage(ViewTexture)`, `View.Target` and `ViewTexture.Resize` work as on desktop. A view in `Scene.Views` of the active scene with a `Target` renders its camera into that texture every frame, before the main view, in `Order` and then registration order, so a monitor or a HUD image shows the picture of the same frame. Each view has its own resolution (the texture's size), `Viewport` inside the texture (rounded to whole pixels as on desktop), `LayerMask`, `Exposure` and `PostProcessing` grade. A monitor material is emissive, black and fully rough, as on desktop, and follows resizes.
- Camera components that are not the main camera create their views when the scene loads, as on desktop: one with an output size renders into a texture of that size, and its monitor node draws it. The cameras follow their nodes after the scripts' `Update`.
- A view reuses the main view's draws, sun shadow map, local lights, environment cube and weather maps. It draws the opaque surfaces with their inverted hulls, the sky with clouds marched at every pixel (16 steps, without the main view's half-resolution history), and the transparent surfaces sorted from its own eye, then tone maps. A monitor seen by its own camera shows the previous frame.
- Differences from desktop: the browser draws only views with a target, so a view or Camera component without one draws nothing (the player logs a warning for the component) and the window always shows the main camera full size. A view has no bloom, god rays, lens flare, FXAA, volumetric fog, screen-space AO or reflections, decals, water, rain or snow, particles, trails or world text; `BloomStrength`, `GodRayStrength` and `LensFlareStrength` change nothing in it. The sun shadow map and the 16 local lights are chosen for the main camera, so surfaces the main camera does not see can lose their shadows and nearby lights in a view. Mirror captures (`CaptureMirrors`) are desktop only.
- Cost: the web sample's **Z** key adds a 320 × 180 security camera shown on a monitor and the HUD. In headless Chrome at 1280 × 720 on an RTX 3060, its passes take 0.05 to 0.09 ms of GPU time (`Target views` in `vulturedWeb.stats().timings` with `?profile`; medians 0.055 to 0.091 ms over three runs of five alternating rounds). The copy into the texture after them is not timed. The median frame CPU time rose by 0.15 to 0.2 ms (for example 1.95 to 2.15 ms), within the 0.3 ms noise between rounds: the view adds its frame values, one call and a repeat of the main view's draw list in JavaScript. A view's GPU time grows with its pixel count and with the number of draws in its layers.

### Debug views

`Scene.Rendering.DebugView` and `View.DebugView` have the same names as on desktop ([DEBUG_VIEWS.md](DEBUG_VIEWS.md)). The browser draws `Unlit`, `Normals`, `Roughness`, `Metallic`, `AmbientOcclusion`, `Depth`, `LightingOnly`, `GroundMarks`, `MeshLod` and `LightComplexity`, which counts the lights the browser selected, at most 16. The others do nothing: the lit scene stays and the player logs a warning. `Wireframe` and `LitWireframe` need line polygons, which WebGPU does not have; `MotionVectors` needs a velocity pass; `ShadowCascades` needs cascades, and the browser has one sun shadow map; `Overdraw`, `MipLevel`, `TexelDensity`, `TextureStreaming` and `LightmapDensity` need pipelines or values the web shaders do not have.

### Frame captures

`App.CaptureFrame()` works, with fewer details than on desktop. See [Frame Debugger](FRAME_DEBUGGER.md#in-the-browser).

### Texture streaming

The browser loads every texture whole, at the size of the export. `App.Textures` has the members of the [desktop player](TEXTURE_STREAMING.md#in-the-browser) and does nothing: `Available` is false, and waits and requests complete at once. `TextureWaitSeconds` of a scene has no effect.

### Script lifecycle, collisions and timers

- `FixedUpdate`, `LateUpdate`, `App.Time.Scale`, `App.After`, `App.Every`, `App.Delay`, `App.NextFrame` and `App.Until` work as on desktop ([Lifecycle, collisions and timers](EDITOR.md#lifecycle-collisions-and-timers)). Waits use no thread: they continue from the player's frame.
- `FixedUpdate` runs at the desktop's 60 steps per second, followed by the step of [2D physics](PHYSICS_2D.md) when the scene uses it. No 3D physics step runs.
- The callbacks of 2D physics work as on desktop. In 3D they have the same names, but only a character starts them, because nothing simulates the bodies. `OnCollisionEnter`, `OnCollisionStay` and `OnCollisionExit` fire for the floor a character stands on and for what stops it, and `OnTriggerEnter` and `OnTriggerExit` for the triggers its capsule overlaps, on the scripts of both nodes. Two 3D bodies never report each other.
- A 3D contact has a point and a normal; its impulse is zero, as for characters on desktop.

### Input actions, gamepads and touch

`App.Input` works as on desktop, with gamepads through the Gamepad API and fingers through pointer events. See [Input actions](INPUT.md#in-the-browser) and [Phones and gamepads](#phones-and-gamepads).

### Window and fullscreen

`App.Window` works with the canvas. The browser enters fullscreen only on a click or a key press, and `Quit()` does nothing. See [Window and display](WINDOW.md#in-the-browser).

### Photo mode, pictures and clips

`App.PhotoMode` and `App.Captures` work as on desktop, with each picture and clip offered as a download and MediaRecorder as the encoder. See [Photo mode](PHOTO_MODE.md#in-the-browser) for the differences.

`App.Recorder` and `App.Replay` work for what the browser simulates; `App.SaveClip` and `App.SaveReplay` throw. See [Rewind](REWIND.md#in-the-browser).

### Record and replay a session

`App.Session` records and replays as on desktop, with the same files. A recording stays in memory, and `App.SaveSession` offers it as a download. See [Record a play session](SESSIONS.md#in-the-browser).

### Settings menu and player options

`App.SettingsMenu` and `App.Options` work as on desktop. Rows for the resolution, the monitor, VSync and motion blur are faded with the reason. See [Settings menu and accessibility](PLAYER_SETTINGS.md#in-the-browser).

`App.Quality` has the project's [quality tiers](QUALITY.md#in-the-browser) and the automatic mode, which times frames by their interval because the browser does not time the graphics card for a page. A tier sizes the picture, the sun's shadow map and the fog grid. The web sample's comma key steps through the tiers.

### Languages and fonts

`App.Localization`, string tables and `App.Fonts` work as on desktop. The browser has no system fonts, so scripts beyond Latin, Greek and Cyrillic need a font of the project. See [Languages and fonts](LOCALIZATION.md#in-the-browser).

### Save games and player settings

`App.Saves` and `App.Settings` work as on desktop and keep their data in `localStorage`: about 5 MB for each site, and no velocities. See [Save games and player settings](SAVES.md#where-the-files-are).

### Desktop APIs missing in the browser

The browser assembly compiles the same scene and scripting sources as the desktop, so most script code runs unchanged. These members of `AppServices` and the types scripts use have no browser version yet. A script that uses them compiles only for desktop, inside `#if !VULTURED_BROWSER`. [WEB_PARITY.md](WEB_PARITY.md) tracks the port of each one.

| Member | Why it is missing | Cost to port |
| --- | --- | --- |
| `App.Physics` as `PhysicsWorld`, `PhysicsBody` forces and velocities, mass worked out from the shapes, `App.GetRagdoll`, `App.GetVehicle` | The browser runs no PhysX: `App.Physics` is a `WebPhysics` with raycasts and overlaps | Large: a physics engine in WASM |
| `App.SoftPhysics`, `AddCloth`, `AddSoftBody`, `GetSoftObject` | Cloth and soft bodies are not ported | Large |
| `App.GetProjector` | Projectors are not drawn in the browser; the plan is in [WEB_PARITY.md](WEB_PARITY.md) | Medium to large |
| `App.CreateCustomPostPass`, `SceneRendering.CustomPostProcessing`, `Skybox` | Custom post passes are user GLSL, which WebGPU cannot compile without a GLSL-to-WGSL translator; the HDR skybox is not ported. The plan is in [WEB_PARITY.md](WEB_PARITY.md) | Medium (skybox) to large (custom passes) |
| `App.Graphics` members, `App.Renderer`, `Profiler`, `SupportsRayMaterials` | Vulkan renderer objects | Not planned |
| `SoundBuffer.Load(audio, path)`, `SceneQueries.Raycast` | No file system; scene raycasts use `App.Physics.Raycast` in the browser | Small |

### Dynamic layers and dynamic textures

- `DynamicTexture` is the same class as on desktop: `Rgba`, `SetPixels`, `PaintAt`, `PaintStroke`, `PaintSphere` and `AverageAlpha` run in C# in the engine assembly, so scripts interpreted by Mono only make the calls. `App.CreateDynamicTexture` creates one, and `App.CreateMaterial(color, texture)` or `App.SetMaterialAlbedo(material, texture)` draws it as a shared material's albedo. A `DynamicTexture` is a `Texture`, as on desktop, so it also serves as a particle sprite, a normal map, a water map or a Canvas2D image. Each frame the player sends WebGPU only the rectangles that changed since the last frame (at most four per texture, merged), in one call per texture. Dynamic textures have one mip level in the browser.
- The Dynamic layers component (`DynamicLayersSettings`) works as on desktop: `App.GetDynamicLayers(node)`, `Scene.DynamicLayerSurfaces`, `PaintSphere`, `Coverage` and `Reset` behave the same, with the same layer UVs and the same blend in `mesh.wgsl`. The layer textures of a surface share one texture array and its tiled textures another, so a surface adds two sampled textures to the material pass whatever its layer count; the player asks the adapter for 20 sampled textures per stage, with the decal images. Tiled layer textures are resampled to 256 × 256 when the surface is built.
- Aim brushes with `DynamicLayerSurface.Raycast`, which needs no collider, or with `App.Physics.Raycast` on a node whose Body has the `TriangleMesh` shape. Both return the world point on the mesh that `PaintSphere` takes. The browser's physics tests every triangle of every triangle-mesh body, and its character controller queries them too, so for many painted surfaces prefer `DynamicLayerSurface.Raycast`. `Scene.Raycast` is desktop only.
- Cost: a sphere brush covering about 2 % of a 512 × 512 surface takes about 0.7 ms (removing a layer) to 1 ms (painting a colour) in headless Chrome on a desktop CPU, so a game can paint every frame. Building a surface (its texel map and initial layers) takes longer and happens when the scene loads or the settings change.
- Painted state lives in memory only, as on desktop: it is not saved and returns to the authored coverage when the scene reloads.

### Post-processing

- The player runs the `PostProcess.cs` chain in the same order and with the same math as the desktop. Bloom halves the HDR image over five levels and climbs back up, adding each blurred level to the previous one, then to the HDR image with `Scene.Rendering.BloomStrength`. Tone mapping applies `Exposure`, white balance, saturation, contrast, the curve of `PostProcessing.ToneMapping` (the Narkowicz ACES fit, or Neutral, which only clips at 1), lift, gamma and gain, the colour table, vignetting and grain from `tonemap.frag`. FXAA (`fxaa.frag`) works on the already mapped image.
- The values arrive every frame from `Scene.Rendering` and `Scene.Rendering.PostProcessing` (`Contrast`, `Saturation`, `Temperature`, `Vignette`, `FilmGrain`, `Fxaa`), packed by `PostUniforms` as on desktop. A script changes them at runtime and the next frame uses them.
- Post volumes blend with the same code as on desktop, and `App.GetBlendedPost` returns the same values. Their depth of field and motion blur overrides change nothing in the picture, because the browser has neither, and `build_web_check` warns about them.
- Automatic exposure reads back the smallest bloom level (1/32 of the canvas size) without waiting for it, so the picture adapts a few frames after the desktop does. Only the main camera is metered: views with a target blend the volumes around their camera but keep the fixed exposure.
- An image with the layout of a colour table (256 × 16, 1024 × 32, 4096 × 64) keeps its size whatever the default limit. Import it with `lossless`, and set no **Web maximum size** of its own: resizing the strip breaks its layout.
- Tone mapping and FXAA write through sRGB views, like the desktop's sRGB swapchain. Canvas2D stays on top of the chain.
- Before bloom, sun rays (`GodRayStrength`) and lens flare (`LensFlareStrength`) read a half-resolution mask of the sun disc and add to the HDR image, as in `sun_mask.frag`, `god_rays.frag` and `lens_flare.frag`. The sun's screen position and the fade as it leaves the view come from `SunScreen.Project`, shared with the desktop.
- The desktop multiplies exposure by the time-of-day factor (`TimeOfDay`). The web has no physical sky, so it uses `Exposure` as it is.
- Not yet ported, not used by Vesper Lane: depth of field needs three bokeh passes over the scene depth. Motion blur needs the velocity buffer, which the web does not write. WebGPU allows both.
- `CustomPostProcessing` stays desktop-only: its passes are GLSL shaders compiled at runtime, and WebGPU accepts only WGSL.

### Canvas2D

`App.Canvas` has the same shape as on desktop: `Size`, `Scale`, `Font`, `MeasureText`, `DrawText` with alignment and wrapping, `DrawRect`, `DrawImage` with a `Texture`, tint and UV rectangle, `PushClip` and `PopClip`. Layout uses the same code as the desktop (`CanvasGeometry`, `BakedFont`, `TextLayout`). The player draws the triangles in a WebGPU pass after the post-processing chain, on an sRGB view of the swapchain, so blending happens in linear light as on desktop. The font is Inter Regular, served with the page together with its OFL license. On desktop the canvas uses the first system font, so text width can differ slightly. Each image is one batch over its texture. `DrawImage` with a `ViewTexture` draws the view's picture of the same frame.

`DrawBlurredBackground(position, size, opacity)` draws the scene behind a rectangle, blurred, as on desktop. When a batch of the frame asks for it, the player copies the finished picture (after tone mapping and FXAA, before Canvas2D) and blurs it once with the desktop's `BlurPass` math: a separable Gaussian up to `Scene.Rendering.PostProcessing.BackgroundBlurRadius` of 8 framebuffer pixels, a Dual Kawase pyramid of up to four half-size levels above, through sRGB views so the blur averages linear light. Every rectangle of the frame samples that one result at its own screen position, with `opacity` as alpha and the clip of `PushClip` as scissor. The radius is clamped to 0..96, and at 0 the backdrop draws nothing, as on desktop. There is no ImGui pass to sit under. `Panel.BackgroundBlur` of the [GUI](#gui) draws through the same call. The web sample's **U** key shows a frosted panel at a 6 px and then a 32 px radius.

The blur runs only in frames that draw a backdrop. In headless Chrome at 1280 x 720 on an RTX 3060, its passes take 0.56 to 0.60 ms of GPU time at a 6 px radius (two full-size Gaussian passes) and 0.49 to 0.50 ms at 32 px (the Kawase pyramid). These are the medians of four runs from `?profile`, where `vulturedWeb.stats().timings` reports them as `Canvas2D backdrop`. The copy before them is not timed. The frame's CPU time showed no measurable change: 3.1 to 4.2 ms with a panel, against 2.7 to 3.7 ms after hiding it.

### GUI

`App.Gui` and `App.GetWidget<T>(node)` work as on desktop. The retained GUI (`Vultured.Ui`: `Gui`, panels, stacks, grids, scroll views, labels, buttons, checkboxes, toggles, selects, text inputs, sliders, progress bars, images, modal dialogs, tooltips, focus navigation, themes and nine-slice skins) is managed code the browser compiles from the desktop sources, and it draws through `Canvas2D` as on desktop. Widget components create their widgets when the scene loads, as the desktop player builds them (`SceneWidgets`), follow their node's visibility every frame and leave the GUI with their scene. Replacing the active scene applies its light or dark theme. `Panel.BackgroundBlur` samples the blurred backdrop of [Canvas2D](#canvas2d).

- Order in a frame, as in `Application`: the GUI takes the frame's mouse, wheel and key events and lays out before the scripts update, then draws over the scripts' Canvas2D drawing. `Gui.WantsPointer` and `Gui.WantsKeyboard` tell scripts that the GUI used the input.
- Input: the page sends the pointer in framebuffer pixels, which the player divides by the canvas scale, the wheel in notches (about 100 pixels or 3 lines each, positive away from the user) and the characters typed into text fields. Under a pointer lock the GUI sees no pointer.
- Differences from desktop: copy, cut and paste use a clipboard inside the player, not the system clipboard, and Ctrl shortcuts do not reach the player, so `Ctrl+A`, `C`, `X` and `V` do nothing in text fields. Tab keeps its browser meaning as well as moving the GUI focus. Text uses the page's Inter Regular, so widgets can measure slightly differently than with the desktop's system font.
- [World canvases](WORLD_CANVAS.md) put a GUI on objects in the scene, with the same component, pointer, lock and script API as on desktop. Under pointer lock the player points with the middle of the screen.
- Cost: the sample's panel (a frosted panel, a label, a slider, a button and a video image) adds about 0.5 ms of frame CPU in headless Chrome on a desktop CPU, and its backdrop about 0.09 ms of GPU time at 1280 × 720 (RTX 3060).
- The web sample's **2** key shows the panel, built from Widget components that the scene keeps hidden: the script frosts it, counts the button's clicks in the title, reads the slider and binds the video board's player to an image.

### CPU queries and kinematic controller

Assign a `BodySettings` to the nodes you want to query. `App.Physics.Raycast` returns the nearest node with distance in meters, point, normal, and UV for triangles. `OverlapSphere` returns the nodes that intersect a sphere. Both APIs accept a layer mask, a node to ignore and an option to include triggers. A body with [several colliders](COLLIDERS.md) answers with all of them: `WebRaycastHit.ColliderName` says which shape a ray met, and `OverlapSphereColliders` lists each shape in the sphere with its name.

The backend uses boxes, spheres, capsules and the triangles of the mesh the node's Mesh Renderer draws. As the desktop cooks a mesh collider once, the browser takes those triangles when a query first meets the body and keeps them, so later edits of a script's mesh reach the queries only after `App.RebuildMeshCollider(node)`. For `ConvexMesh` it uses the source triangles, and for `ConvexPieces` those of the hulls, which the build carries. A mesh that a script makes is split in the browser, which can take seconds. An overlap with a mesh tests the triangulated surface. An overlap with non-uniformly scaled primitives uses a conservative radius. Skinning deforms the visible mesh, while queries use the rest geometry.

`App.GetCharacter(node)` returns a `Vultured.Physics.CharacterController` with the desktop's shape: `Move(velocity, seconds)` returns the distance moved, `Jump()` queues a jump, `IsGrounded`, `VerticalSpeed`, `Height` and `FootPosition` read the state, and assigning `FootPosition` teleports the character. With `Keyboard` on, the player uses WASD and Space. The controller uses the node's origin as the foot position and combines discrete steps, overlaps for obstacles and raycasts toward the ground (`WebCharacter`). It supports gravity, jumping, sliding along axes, and steps up to `StepOffset`, measured from the last floor. `Crouch()` shrinks the capsule to the desktop's default crouching height (the straight part at 40%) and keeps the feet in place, `TryStand()` restores the standing height only when the space it adds above the capsule is clear and returns whether it did, and `IsCrouching` and `Height` report the state; as on desktop, a crouched capsule steps no higher than it is tall. `Options` returns the `CharacterOptions` the desktop builds from the Character component. The browser honours its radius, height, slope limit, step offset, jump speed, slide and default crouching height; the air control, coyote time, jump buffer, maximum fall speed, ground snap and push options keep their values but do nothing. `Destroy()` stops the controller: the player no longer moves the node, `IsDestroyed` turns true and the moving members throw `ObjectDisposedException`, as on desktop. The overlaps behind the controller test a box collider exactly when its transform has no shear, so a flat scaled slab, such as a low ceiling, blocks only what touches it. The web sample's **H** key sends a walker crouching under a low beam, where `TryStand` fails, and walks it out until it stands. Crouching adds no work per frame; `TryStand` tests a few spheres over the added height. In Chrome on a desktop CPU the sample's median frame CPU was 3.55 ms with the walker standing and moved every frame and 3.5 ms once its controller was destroyed, so the controller's per-frame work is under the noise; frames that draw the walker's status line on the HUD measured about 4 to 4.2 ms. `App.GetBody(node)` returns a `PhysicsBody` that reads and writes the Body component's `IsTrigger` and `Layer`, and whose `Colliders`, `FindCollider` and `AddCollider` read and write the shapes of the Colliders components. Its motion settings (`CollisionDetection`, `LockedAxes`, `GravityScale`, `LinearDamping`, `AngularDamping`, `MaxLinearVelocity`, `MaxAngularVelocity`, `SleepThreshold`, `SetSolverIterations`, `CenterOfMassOffset`, `InertiaTensor`) keep the values a script writes but have no effect, and `Sleep()` and `WakeUp()` do nothing. PhysX simulation, joints, dynamic contacts, sweeps and forces stay outside the backend: the browser does not run PhysX. The Sandbox scene `web-queries` demonstrates the same CPU queries with desktop rendering.

Force zones push characters and particles in the browser as on desktop, and `App.GetForceZone` changes them. `App.Explode` pushes characters and the pieces of breakable objects, with its line of sight blocked by the Body components, and returns how many it reached. Nothing simulates the bodies, so zones and explosions leave them where they are, a conveyor carries only characters and `PhysicsBody.BuoyancyDensity` has no effect.

`Scene.Wind` and [Wind zones](WIND.md) work as on desktop: `Scene.Wind.At` gives the same wind, and particles, force zones that follow the wind, fog, clouds, rain and snow take it. There is no grass or cloth to bend, and `Scene.Wind.ShowArrows` draws nothing.

[Cables](CABLES.md) hang, swing and draw as on desktop, with the same `Scene.CreateCable` and `App.GetCable`. In a 2D world they pull the bodies that hold them. In 3D nothing simulates the bodies, so a body that holds an end stands still and is not pulled, and cables meet only the boxes, spheres and capsules of Body components: they pass through mesh colliders.

[Breakable objects](BREAKABLES.md#on-the-web) come apart when a script hits them or `App.Explode` reaches them, and their pieces fall onto the colliders of the scene. Bodies do not move here, so none breaks an object by hitting it.

### Surface types

[Surface types](SURFACES.md) load from the package, and `App.Surfaces` has the same names. `Footstep`, `Under`, `Impact`, `Resolve`, `Types`, the animation event and the `Surface` of query hits and collisions work, with sounds, prefabs and decals. The 2D world also plays its impacts and slides by itself and takes friction and bounce from the types. In 3D nothing simulates the bodies, so no impact or slide plays by itself and friction and bounce have no effect. A painted terrain layer names the surface of the ground.

### Spring bones

`App.GetSpringBones` and the **Spring bones** component work as in [Animation](ANIMATION.md#spring-bones), with the desktop's solver: the same movement gives the same swing.

### Animation by distance and hitboxes

Animators that nobody sees skip their pose, and `Culling`, `UpdateRates`, `HoldPose`, `Scene.Animation` and the tier's `animationPoses` work as in [Animation](ANIMATION.md#characters-that-are-far-away-or-not-seen).

`App.Hitboxes` and the **Hitboxes** component run the desktop's code and need no physics engine: the same shot at the same pose hits the same bone, see [Hitboxes](HITBOXES.md). `App.Physics.Raycast` still tells whether a wall stands before the character.

### Humanoid characters

Shared clips, avatars, `App.AnimationLibrary` and `HumanoidClip` run the desktop's code, see [Humanoid characters](HUMANOID.md). An export ships the models whose clips are named.

### Ragdolls

Characters with a **Ragdoll** component stay animated, because the browser simulates no 3D bodies: `Fall`, `Hit` and `GetUp` return false and `Available` is false. Making and reading ragdolls works, see [Ragdolls](RAGDOLLS.md#in-the-browser).

### Dialogue, subtitles and cutscenes

`App.Dialogue`, `App.Subtitles`, `App.Cutscenes` and their components work as in [Dialogue, subtitles and cutscenes](DIALOGUE.md).

### State machines and behaviour trees

The **State machine** and **Behaviour tree** components, `App.GetStateMachine`, `App.GetBehaviourTree` and the tasks and conditions of the project work as in [State machines and behaviour trees](LOGIC_GRAPHS.md). The export finds the classes with `[LogicNode]` by itself.

### Virtual cameras and camera shake

`App.Cameras`, `App.GetVirtualCamera`, `App.GetShakeSource`, `App.Shake` and `App.ShakeScale` work as in [Virtual cameras](CAMERAS.md). The third-person camera stays out of walls with five rays against the Body components, where the desktop sweeps a sphere.

### Audio and video

- The mixer, music, acoustic zones and occlusion of [Audio](AUDIO.md) work with the same script code; its last section lists what differs. The buses are Web Audio nodes (`audio.js`), and `AudioMixer`, `MusicPlayer` and `SceneAudio` are the desktop's sources. The player reads the meters and sends what changed once a frame.
- A compressed sound is a pair of `HTMLAudioElement`s, so that a loop's start is ready when its end comes.
- `App.Audio`, `SoundBuffer` and `AudioSource` have the desktop's shape. `App.CreateSound(pcm)` and `App.PlaySound(sound, position, gain, loop, bus)` create Web Audio voices with `Gain`, `Pitch`, `Loop`, `Position`, `ReferenceDistance`, `MaxDistance`, `RolloffFactor`, `Play`, `Pause`, `Stop` and `IsPlaying`. A voice with `Position` goes through an HRTF `PannerNode`. The player computes attenuation with OpenAL's clamped inverse law (`AudioAttenuation`), because the Web Audio inverse model does not stop at `MaxDistance`.
- `App.PlaySoundEffect` plays 16-bit PCM WAV files included in the assets. `Node.Components.Audio` starts a clip when the component enters the scene, with the same voices. Use a mono WAV for a spatial source.
- The browser keeps the page muted until a gesture: the first click or key press in the canvas, or **Enable audio**, starts the audio. Loops and music started earlier start at that moment. One-shot sounds requested before the gesture are lost.
- Set `Node.Components.Video` on a mesh with UVs. When the scene loads, each Video component opens a player bound to its node, with the component's `Autoplay`, `Loop` and `Volume`, as on desktop; `App.GetVideo(node)` returns it. Editing the component while the scene runs does not change the player, as on desktop. Pick a format the browser plays, such as WebM VP8. Before **Enable audio**, videos play muted. The sample's WebM comes from the clip in the desktop `video` scene.
- `App.Videos` is the desktop's `VideoService` and its players are the desktop's `VideoPlayer`, so the same script code runs on both: `App.Videos.Open(App.AssetPath("clip.webm"))` and `Remove`, then `Play`, `Pause`, `Stop`, `Seek`, `Loop`, `Volume`, `PlaybackRate` (0.25 to 4, pitch included), `PrepareAsync`, `Position`, `Duration`, `PresentedTimestamp`, `PresentedFrames`, `DroppedFrames`, `IsPlaying`, `Error`, the `EndOfStream` event and `BindMaterial(node)`. In the browser `App.AssetPath` returns the package key, and `Open` also takes the key itself. The player's `Texture` is a `VideoTexture`, a `Texture` you can pass to `App.CreateMaterial`, `App.SetMaterialAlbedo` or `Canvas2D.DrawImage`, as on desktop. Name the video in a script string literal, a scene or `build.extraAssets` so the export packages it.
- Each player is an `HTMLVideoElement`, and the browser keeps the clock: `Position` and the counters follow the element once a frame, after the scripts, in one call for all the scene's players. Commands reach the element at once. Each element has one GPU texture at its size, shared by the meshes it plays on and its `VideoTexture`; the renderer copies the element's picture into it with `copyExternalImageToTexture` only when `requestVideoFrameCallback` reports a new picture, so a 30 fps clip costs 30 copies a second whatever the display rate.
- `BindImage` shows the video on a [GUI](#gui) `Image`, as on desktop, and follows the texture when the video's size changes. A Video component on a node that also has an Image widget binds it when the scene loads.
- Differences from desktop: projectors do not take videos. `UsesAudioClock` is always false, because the element times picture and sound together. `PresentedFrames` counts the pictures the browser presented and `DroppedFrames` comes from `getVideoPlaybackQuality`. `Duration` is 0 and `Texture` null until the element has loaded the video's metadata and first picture, a frame or more after `Open`. A looping element restarts by itself at its end and raises `EndOfStream` once per loop.
- The web sample's **V** key pauses the panel's video at 1.5 s, plays it at double speed and draws its texture on the HUD, then opens a second player of the clip from script and binds it to the metal sphere, and last removes it. Cost, as the median frame CPU time over 80 samples in headless Chrome on a desktop CPU: 1.80 ms with the panel's player, 2.30 ms with the second player bound to the sphere and its texture on the HUD, and 2.27 ms once the second player was removed. A player's per-frame work is under that drift of about 0.3 ms.

## Phones and gamepads

The same export runs on a phone. The page tells a phone or tablet by its browser or by a finger being the main pointer, and `App.Window.IsHandheld` says so to scripts. A laptop with a touch screen counts as a computer.

**Nothing here has run on a real phone yet.** The checks use desktop Chrome in the shape of a phone; see [what Android Chrome needs](#what-android-chrome-needs).

### Settings of the export

Set them under **Phones and sharp screens** in the build settings of a web build, or with `project_web` and `project_web_set`:

```powershell
& $editor call $project project_web_set '{"orientation":"landscape","installable":true,"mobileMaxPixelRatio":1.25}'
```

| Setting | Default | Effect |
| --- | --- | --- |
| `maxPixelRatio` | 2 | The most pixels drawn to a CSS pixel, so a screen with a ratio of 3 does not cost nine times the pixels. 0 draws all the screen has |
| `orientation` | `Any` | `Landscape` or `Portrait` holds the screen while the game is in fullscreen or installed, where the browser can |
| `fullscreenOnTap` | true | On a phone or tablet the first tap asks for fullscreen, unless the player chose the page before |
| `installable` | false | Writes `manifest.webmanifest`, `icon-192.png` and `icon-512.png` from the project's icon, or a plain play sign, so the browser can install the game |
| `mobilePreset` | `Auto` | When the mobile preset applies: `Auto` on phones and tablets, `Always` or `Never` |
| `mobileMaxPixelRatio` | 1.5 | Replaces `maxPixelRatio` |
| `mobileQuality` | `Low` | The quality tier a new player starts with, in place of the project's. The [tier](QUALITY.md) decides on shadows, post-processing and a resolution scale on top of the pixel ratio. A name the project does not have keeps the project's tier |

Add `?mobile` to the address to try the preset on a computer, or `?mobile=off` to leave it out on a phone. The player's own choices in the [settings menu](PLAYER_SETTINGS.md) win over all of them.

### Screen

- The canvas fills what the browser's bars leave free and follows them and every turn of the phone. A script can change `App.Window.MaxPixelRatio` and `App.Window.Orientation` at any time.
- `App.Window.SafeArea` is how far a notch, rounded corners and system bars reach into the picture, in the units of `App.Gui` and `App.Canvas`. The GUI keeps clear of it by itself through `App.Gui.SafeArea`. What you draw on `App.Canvas` does not, so add it there. `App.Window.Changed` tells when it changes.
- An iPhone gives a web page neither fullscreen nor a held screen. An installed game starts without the browser's bars there.

### Touch

- Every finger reaches the [input actions](INPUT.md#touch) and the on-screen controls. The first finger also moves the mouse and holds its left button.
- An action with the role **Look** that is bound to the mouse also follows a finger dragged beside the widgets, unless it has a touch binding of its own.
- A finger drags the pages of the settings menu and any `ScrollView`.
- Over the canvas the page does not scroll, zoom, select text or open a long-press menu.
- A script that captures the mouse gets a free cursor on a phone.
- A text field does not open the on-screen keyboard. Ask for names and numbers with buttons, or expect a Bluetooth keyboard.

### Gamepads

Pads feed the same actions as on desktop, dead zones, several players and rebinding in the settings menu included. The browser shows a pad after its first button press, only over HTTPS or on localhost, and the player reads only pads with the browser's standard layout. Rumble depends on the browser and the pad: `App.Input.Rumble` returns false where there is none.

### Sound and the background

The first touch turns the sound on. When the player leaves the tab or locks the phone, the game stops, sounds and videos pause, held keys and fingers are let go, and changed settings are saved. Back in the tab it goes on from the same moment.

A browser without WebGPU, an insecure address and a graphics chip below the player's needs each show a message in place of the game.

### What Android Chrome needs

- [x] A canvas of the right size and shape on a sharp screen, through turns and sliding bars
- [x] Several fingers, on-screen controls and a look by drag, with the page's own gestures off
- [x] Safe area in the GUI and in scripts
- [x] Gamepads with rebinding
- [x] Sound from the first touch, and a pause in the background
- [x] A lighter start through the mobile preset
- [x] A manifest and icons that desktop Chrome accepts for installing
- [x] A message where WebGPU is missing
- [ ] Fullscreen and the held screen granted by a browser. Headless Chrome refuses fullscreen to every page, so only the request and a simulated grant are tested
- [ ] A run on a real phone: frame rate, heat, memory and the touch screen itself
- [ ] A check that phone graphics chips offer the 25 textures per shader stage the player needs. WebGPU guarantees 16, and the player shows a message below 25
- [ ] ASTC or ETC2 textures. Chips without BC formats get uncompressed textures, which take four times the memory
- [ ] The on-screen keyboard for text fields
- [ ] Safari on iOS

### Check it without a phone

```powershell
node tools/web-phone-checks.mjs
node tools/phone-web-test.mjs http://localhost:8080/ --example --shots artifacts/phone
```

The first runs the input mapping, canvas size, safe area and window logic under Node, with simulated fingers, pads and browser objects; the smoke test below includes it. The second drives headless, muted Chrome in the shape of a phone against a served export: the screen and a turn, a notch, the first tap, two fingers, a gamepad, a hidden tab and a browser without WebGPU. `--example` also plays `samples/Web`: walking and looking with two thumbs, and a pad's button rebound in the settings menu. `--platformer` instead plays an export of the 2D platformer template with the stick, the buttons and a pad.

`samples/Web/Assets/Scripts/PhoneControls.cs` is the example script. On desktop, **Z** in the Sandbox `ui` scene shows the safe area of a phone (`PhoneStation.cs`).

## Verify the site

The export uses .NET 11 with the local `wasm-tools` and `wasm-experimental` workloads. To publish the runtime without a project's content, run `dotnet publish src/Vultured.Web -c Release -warnaserror`. The output is in `src/Vultured.Web/bin/Release/net11.0/browser-wasm/publish/site`. To include the manifest, scenes and package, use `build_export`.

With the server running, run the Node smoke test again.

```powershell
node tools/test-web.mjs artifacts/web-ext http://localhost:8080/ --precompressed
```

The test runs Mono WASM and the `Behaviour` scripts for 2,400 frames. It checks uploads, fog, grading, ambient occlusion, rain, the authored and script-created particle emitters with their sort, batches and sprites (a loaded texture, a painted dynamic texture and the default), the authored and script-created trails with their width, colour, blend and texture, the sprites a script adds with their batches, nine-slice, flip and lighting, the sprite rig it bends and changes, the 2D level with its animated sprite, its camera and the enlarged picture, the tilemap a script builds and digs with its chunk uploads, the 2D bodies, hinge and character a script simulates, the spring bones a script hangs, blows at and removes, the hitboxes a script fits and shoots at and the poses a rate holds back, the authored decal and the decals a script spawns, repaints, recolours and hides with their image layers and screen tiles, the material built from loaded textures, the material built from a material asset's map getters, the light cookies a script assigns (a painted window, a loaded image and a cube cookie), the Canvas2D image, the puddle with reflections and the clouds toggled from script, the ambient lighting bake, the world text rewritten from script, the meshes a script makes, edits once a frame and draws, picking, the animated palette, scene transitions, the media components, resource recreation and additive startup. With `--precompressed` it checks the HTTP representations and sums the Brotli bytes of the startup resources.

To test the download on a slow, unstable network, serve the export with `tools/serve-web-flaky.mjs` and run the test again without `--precompressed`. With `--gzip-encoding` the server sends the parts like the itch.io CDN, with `Content-Encoding: gzip` and no partial requests. With `--gzip-twice` it compresses every file again, like GitHub Pages.

```powershell
node tools/serve-web-flaky.mjs artifacts/web-ext --port 8090 --rate 500000 --drop 0.5 --lifetime 60
node tools/test-web.mjs artifacts/web-ext http://localhost:8090/
```

The server splits 500,000 bytes per second across all connections. It cuts half of the responses over 1 MB at a random byte, plus every response that lasts more than 60 seconds, and it accepts ranges. It logs every cut and every resume. The Node test downloads the package and runtime with the page's retries. For the real page, open the same address in Chrome.

### WebGPU checklist

1. Open `http://localhost:8080/?debug&profile`. Check that the canvas updates and that the console has no WGSL or WebGPU errors.
2. Check the shadow of the cube and the robot, the animated arm, the relief of the cube texture, the video in the panel, the mist that fades where it meets the ground and the sparks.
3. Click the cube and the sphere, then use **L**. Check the emission change on click and the change in the point light.
4. Enable audio. Use **A** to load and unload `Accent`, and watch the transparency and the resource counters return. Use **R** with `Accent` loaded and check that the scene restarts from its initial setup.
5. In the console, run `await vulturedWeb.readPixel()` to read a canvas pixel. Run `vulturedWeb.loseDevice()` and check that the scene resumes without reloading the page. Repeat the readback to check the new device.
6. Read `vulturedWeb.stats()`. With `timestamp-query` available, `timings` reports the last sample in milliseconds for the shadow map, HDR pass, fog, post-processing and the Canvas2D backdrop blur.

## samples/Web size

The transfer includes the Brotli bodies of the startup resources and the gzip parts of `game.pack`. The comparison uses Release exports of the same project before and after the extension. The new pack includes `Accent`, the robot and the video clip.

| Measure | Before | With the extension |
| --- | ---: | ---: |
| Brotli transfer at startup | 2,051,493 bytes | 2,136,690 bytes |
| Startup resources | 27 | 29 |

## Plan for the next phases

- Automate the readback on a machine with headless WebGPU. Verify the passes on more adapters.
- Evaluate block-compressed textures for compatible adapters and deferred download of large assets.
- Extend coverage of materials and add grass and plants to the terrain. Evaluate WebGL2 based on the devices to support.
