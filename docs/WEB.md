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
| **K** | Dims the sun and adds a spot that throws a window the script painted (a `DynamicTexture`) on the ground, and gives the lamp a cube cookie of soft rays. The next press swaps the window for `checker.png`; the third removes the spot and the cube cookie and brings back the sun |
| **M** | Dresses the sphere in a material the script builds with `App.CreateMaterial` from two loaded images, a colour map and a normal map, and gives back its own surface on the next press |
| **B** | Reads the maps of the `Checker.material.json` asset as textures (`Material.Albedo`, `NormalMap`, `HeightMap`), dresses the sphere in a green copy built from them, and gives back its own surface on the next press |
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

`Vultured.Browser` compiles the CPU scene and scripting sources shared with the desktop. The export generates a registry for the `Behaviour` scripts attached to the included scenes. Mono interprets the IL, and the Release publish applies trimming. Use the invariant culture in scripts meant for the web too. The `VULTURED_BROWSER` symbol marks browser-specific APIs in scripts compiled by the export.

### Scenes, rendering and assets

- Use `App.Scenes.Load(name)` to replace the active scene. Use `App.Scenes.LoadAsync(name, SceneLoadMode.Additive)` to add a scene. Unload it with `App.Scenes.Unload(name)`. Requests apply between frames. `LoadAsync` shows the name in `App.Scenes.Loading` and yields one frame before reading the scene on the browser thread.
- The active scene provides the main camera (`Scene.MainCamera`), the sun (`Scene.SunNode`), `Scene.Lighting` and `Scene.Rendering`. The player draws the meshes of all loaded scenes and lights them with the lights of all of them. `Lighting.ShadowDistance` controls the coverage of the 1024 px sun shadow map with 3×3 PCF. Set the distance to zero to skip the pass.
- Use `Node.Components.Surface` or a shared material. `App.Materials.Get("Materials/x.material.json")` returns the asset's shared `Material`: changes to base color, emission, roughness, metallic and alpha apply from the next frame to every node that uses it. `Register`, `Remove` and `Assign` work as on desktop. `Material.Albedo`, `NormalMap` and `HeightMap` return the maps as `Texture` objects, as on desktop (see [Textures from scripts](#textures-from-scripts)). A material from `App.CreateMaterial` draws the script textures it was given, and `App.SetMaterialAlbedo` replaces the albedo of any shared material (see [Textures from scripts](#textures-from-scripts)). The player supports albedo, normal map, G/B for roughness/metallic, R for occlusion, and emissive. Color maps are sampled in sRGB. During upload the player generates the mips, averaging in linear space for color maps. The HDR pass uses a GGX BRDF and sorts `AlphaMode.Blend` materials by the depth of the mesh center. Exposure, bloom and grading follow the Post-processing section.
- A glTF model in a scene is the node hierarchy with `glb:` Mesh Renderers that the editor creates. `Node.Components.Animator` on the root node names the file in `Asset` and picks the clip, start time, speed, loop and pause. When the scene loads, the player creates the desktop's `Animator` from it with `AnimatorSettings.Create` over `ModelInstance.Bind`, as SceneRuntime does, and advances every animator before the scripts each frame. The player applies the bone matrices of each skin to the vertices on the GPU in the geometry and shadow passes.
- `App.GetAnimator(node)` returns that `Animator`, with `Model.Clips`, `ClipIndex`, `Position`, `Playing`, `Loop`, `Speed`, `Select`, `Seek` and `Advance`, and `App.SetAnimator(node, animator)` replaces or removes it, with the desktop's signatures. A script builds a new one from any `AnimatorSettings` over the model it reads with `App.Assets.LoadImported(key)`: `settings.Create(ModelInstance.Bind(((ModelAsset)App.Assets.LoadImported("robot.gltf")).Model, node))`. Before replacing an animator, call `Select(-1)` and `Model.Unbind()` on the old one so the new one binds the model in its bind pose, as on desktop; a model whose skin no animator binds draws in its bind pose. Clip sampling, the joint hierarchy and the skin matrices run in the engine assembly (`ModelInstance`, `Skeleton`, `SkinPose`), not in the interpreted script. As on desktop, editing `Node.Components.Animator` while the scene runs changes nothing until the scene loads again; the browser used to read the component every frame. The web sample's **J** key holds the robot's wave at 0.55 s, plays it once at triple speed, removes the animator and builds one from the component again. Animation adds no measurable CPU time per frame: in Chrome on a desktop CPU the sample's median frame CPU over three runs was 3.3 to 4.4 ms with the robot's animator looping and 3.5 to 4.0 ms with none.
- `Mesh` and `MeshRenderer` are the desktop's types. `App.GetMeshRenderer(node)` (or `node.MeshRenderer`) returns the node's renderer, whose `Mesh` and `Material` start as the shared read-only mesh and material of the component's keys, and `App.CreateMesh(data, usage)` makes a mesh the script can change with `SetGeometry`, `SetVertices`, `SetIndices`, `Edit`, `RecalculateNormals` and `RecalculateTangents`, released with the scene. Draw it with `node.AddMeshRenderer(mesh, material)`, `new Node(name, mesh, material)` or `GetMeshRenderer(node).Mesh = mesh`; copy an asset mesh with `App.CreateMesh(renderer.Mesh.Source)`. The edits, bounds and normals run in the engine assembly, shared with the desktop. The player uploads a script's mesh when a frame first draws it; after an edit, the first draw of the next frame writes the new geometry into the same WebGPU buffers, which grow to twice the size when the geometry outgrows them, so a mesh changed every frame costs one upload a frame however many nodes draw it. `MeshUsage` changes nothing in the browser beyond `Usage`, which turns `Dynamic` after repeated edits as on desktop. Disposing a mesh stops drawing it and frees its buffers at the end of the frame.
- `App.RebuildMeshCollider(node)` takes the triangles a node draws now as the Convex mesh or Triangle mesh collider of its Body, with the desktop's checks, and `App.Physics` and the character controllers query those triangles from then on (see [CPU queries and kinematic controller](#cpu-queries-and-kinematic-controller)). `App.SaveMeshAsset` throws `NotSupportedException`: the browser has no project folder to write a glTF into.
- Differences from desktop: the browser resolves a Mesh Renderer's keys when its `Mesh` or `Material` is first read and again whenever a script writes another key into the component, where the desktop resolves them once when the scene loads; a mesh or material a script assigned holds until its key changes. A renderer without a material draws its mesh with the mesh's own material (the glTF primitive's, or the default), where the desktop draws nothing. The web sample's **X** key shows a hidden ribbon whose mesh the script makes with `App.CreateMesh` and waves every frame, adds a tapered tower built from an editable copy of the cube's mesh with the cube's material, rebuilds the ribbon's collider and drops a ray on it, then hides both. Cost of the waving ribbon (225 vertices moved by the interpreted script, normals recomputed and the mesh uploaded every frame), as the median frame CPU time in headless Chrome on a desktop CPU: 4.30 ms before **X**, 4.54 ms with the ribbon waving and 4.35 ms with it hidden, over 80 samples each; alternating six times between waving and hidden, 40 samples each, the median difference was 0.4 ms within a drift of about 0.5 ms between rounds. A script mesh costs nothing in frames that do not edit it.
- The player downloads `game.pack` once, in the parts described in [Split package](#split-package). The ZIP index lets it open scene and asset entries on first use. `App.OpenAsset` opens a raw entry and `App.Assets.LoadImported` reads imported assets by key or GUID. Replacing and unloading a scene free its buffers, video textures and surface textures.
- The projection keeps the right-handed world, Y up, counterclockwise front faces and 0..1 depth. WGSL reads the rows of `System.Numerics` matrices as columns. The player undoes the Y flip of the Vulkan projection.

- The web export uses the KTX2 textures already baked for the desktop, BC7 for color and BC5 for normal maps, and drops mip levels above 1024 px (`WebAssetSize`). If the adapter exposes `texture-compression-bc`, the player uploads the blocks as they are. Otherwise it decodes them to RGBA8 on the CPU. The shader rebuilds the Z of normal maps from X and Y.

The web features match the existing inspectors for Lighting, Exposure, Surface, Mesh Renderer, Animator, Body, Character, Audio source and Video player. Rendering uses one camera. Terrain, morph targets and multipass views stay outside the web backend.

### Local lights and volumetric fog

- Each frame the player picks up to 16 local lights among the point, spot and area lights of all loaded scenes (`WebSceneRendering.SelectLights`). It drops lights that are off and those whose range does not reach the frustum. It sorts the rest by how far the camera is outside their range, then by distance from the source. A torch carried by the camera therefore always stays on. The color is `Color * Intensity`, as on desktop (`LightGather`).
- The lights use the desktop's `GpuLight` layout (`LightPacking`) and the same attenuation, cone and BRDF as `surface_lighting.glsl`. The web has no clusters: every fragment and every froxel tests all the lights of the frame.
- Area lights use linearly transformed cosines with the desktop's `ltc_ggx.bin` table, loaded once as a texture. Each area light is also drawn as an emissive, transparent rectangle. `AreaLightSettings.Image` colors both the rectangle and the light.
- `SpotLightSettings.Cookie` projects the image into the cone as on desktop, in the fog too. `PointLightSettings.Cookie` tints a point light by direction with its six face images, on surfaces and in the fog. Spot cookies and area light images share 8 layers of 256 px with mips, and point cookies 4 slots of six such layers in the same array. When the layers run out, the image unused for the longest gives up its layer.
- A script reads and replaces the cookies through `App.GetLight(node)`, as on desktop: `Light.Cookie` is the spot cookie or area light image and `Light.CubeCookie` the point cookie. Loading resolves them from the settings keys; a script assigns any `Texture` (a package image from `App.LoadTexture`, its own pixels or a `DynamicTexture`) or a `CubeTexture` (`new CubeTexture(size, rgba)`, `CubeTexture.Generate`), or null to remove it. A new key in the settings resolves again. As on desktop, a light copies the texture into its layer when it first uses it: later changes to a `DynamicTexture`'s pixels do not reach the cookie while it keeps its layer. `CubeTexture.FromFiles` reads files, so it fails in the browser.
- The browser samples a point cookie face by face from the 2D array, with the Vulkan cube orientation of `CubeTexture.Direction`; the desktop uses a cube array with 128 px faces. Filtering does not blend across face edges, so a sharp cookie can show a faint seam where faces meet.
- Cost: a cookie adds no CPU work per frame once it has its layer. Filling layers is CPU work in the frame where a light first uses the texture, because the player resamples it to 256 px in C#: about 11 ms per layer in headless Chrome on a desktop CPU, so a cube cookie (six layers) and a spot cookie together took 77 ms in that frame. Load and assign cookies when a hitch does not matter, such as at scene start. On the GPU, each cookie adds one texture sample per lit pixel and froxel.
- `Scene.Rendering.Fog` (`VolumetricFogSettings`) drives the volumetric fog with the same compute steps as the desktop: a grid of 160 × 90 × 48 `rgba16float` froxels, injection with height fog, `Add` and `Clear` volumes, wind-driven noise, the sun with its shadow map and local lights with Henyey-Greenstein phase, temporal reprojection and integration. The fog covers opaque surfaces, transparent surfaces and the sky. The density is the maximum of the scene's and `WeatherState.FogDensity`, and the weather's wind moves the noise (`FogHistory`, shared with `VolumetricFogPass`). A script can change every setting, or the volumes with `Scene.Rendering.Fog.SetVolumes`, at runtime.
- The fog uses the web's single-cascade sun shadow map, like the desktop without ray tracing. `Rendering.RayTracing.Shadows` has no effect on the web: WebGPU exposes neither ray queries nor acceleration structures.
- Not yet ported, not used by Vesper Lane: point light shadows (`PointShadowBudget`). WebGPU allows them.

### Weather

- `Scene.Weather` (`WeatherSystem`) advances every frame with the simulation clock, after the scripts, as in `Application`. A script changes the preset with `Scene.Weather.SetPreset` or assigns a new `WeatherSystem`. The transition lasts `TransitionSeconds`.
- The weather dims the sun and sky, thickens and darkens the clouds and brings its own wind (`WeatherRendering.Apply`, shared with the desktop). The ambient lighting baked from the sky also reads the dimmed sky. In thunderstorms the lightning adds its point light and the thunder plays with the delay of its distance, as on desktop.
- Rain, snow, wetness and ground snow use the desktop's occlusion map: 512 × 512 texels of depth seen from above, over 64 m around the camera. Opaque surfaces inside its view write to it, so the ground under a roof stays dry.
- Exposed surfaces darken, turn glossy, form puddles with rain rings and gather snow, using the math of `weatherSurface` in `surface_lighting.glsl`.
- Raindrops, snowflakes, splash rings and their four droplets are instanced quads around the camera, in the desktop's amounts (`WeatherRendering.PrecipitationCounts`). They are drawn after transparent surfaces, with the scene depth read-only: they vanish under roofs, fade where they touch geometry and take the sky's brightness and the fog, as in `precipitation.frag`. As on desktop, local lights do not light them.
- Not yet ported, not used by Vesper Lane (which uses rain): the visible lightning bolt in thunderstorms and the arcs of the `ElectricArc` component, which the desktop draws as ribbons with `electric.frag`. On the web the lightning lights the scene and the sky, but the bolt is not visible. WebGPU allows it.

### Sky and clouds

- The sky is the desktop's gradient sky (`skyRadiance` and `sky.frag`): zenith, horizon and ground from `Scene.Lighting`, the sun disc and its halo, the clouds, the lightning glow in thunderstorms and the volumetric fog. It is drawn after opaque surfaces, where the depth stayed on the far plane.
- The clouds follow `clouds.glsl`: a layer of Perlin-Worley noise between `CloudAltitude` and `CloudAltitude + CloudThickness`, with `CloudCoverage`, `CloudDensity` and `WindVelocity`, marched toward the sun with two light samples. The weather thickens them, darkens them and moves them with its wind. A script changes them with `Scene.Lighting = Scene.Lighting with { ... }`, and the next frame uses them.
- As on desktop, the march (24 steps) runs at half resolution where the scene shows the sky. A temporal filter blends it with the reprojected previous frame, shifted by the elapsed wind (`CloudHistory`, shared with `Renderer.Clouds.cs`). The sky then resamples it at full resolution, ignoring samples covered by geometry.
- The two noise volumes (128³ for shape, 32³ for erosion) are computed once per device with a compute shader that uses the same hash as `CloudNoise`. Every voxel matches the desktop's within one 8-bit step.
- Water reflects the sky with its clouds from the prefiltered cubemap, as on desktop.

### Ambient lighting

- The player bakes the `IblMaps` maps with the same shaders as the desktop: the sky with clouds into a 256 px cubemap with mips (`env_sky.frag`, without the sun disc), the 128 px GGX prefiltered copy with one roughness per mip, the 32 px irradiance and the 128 px split-sum BRDF table.
- Surfaces, water and fog read them as on desktop: irradiance for the diffuse part, the prefiltered cubemap and BRDF table for the specular part, and upward and downward irradiance for the fog's ambient light. Material occlusion dims only this light.
- The sky is baked again when `Scene.Lighting` or the weather changes, at most every 0.1 s, and every 10 s while the clouds move (`IblSchedule`, shared with the desktop). A new device bakes everything again.
- Not yet ported, not used by Vesper Lane: the equirectangular HDR skybox (`SceneRendering.Skybox`), which on desktop replaces the sky in the cubemap (`env_equirect.frag`). WebGPU allows it.
- Not yet ported, not used by Vesper Lane: the physical time-of-day sky (`TimeOfDay`), with its atmosphere LUTs computed in compute shaders, the moon and the stars. WebGPU allows it.

### Screen-space occlusion and reflections

- `Scene.Rendering.ScreenSpace` drives the same passes as the desktop's `ScreenSpacePasses`. A prepass writes depth, wet roughness and normals of opaque surfaces. GTAO (`screen_gtao.frag`) and the Hi-Z reflection trace (`screen_reflections.frag`) run at half resolution. A 3 × 3 filter blends them with the reprojected history, and a bilateral upsample brings them back to full resolution.
- `AmbientOcclusion`, `OcclusionRadius` and `OcclusionStrength` darken the ambient light of opaque surfaces with the desktop's multi-bounce and specular occlusion. `Reflections`, `ReflectionDistance` and `ReflectionThickness` replace the cubemap with the previous frame's scene where the ray finds it, blurred by mip according to roughness.
- Constants and history come from `ScreenSpaceHistory`, shared with the desktop. A script changes the settings at runtime, and the history restarts on the next frame.
- The surface shader reads 17 textures per stage, one more than the WebGPU minimum. The player requests `maxSampledTexturesPerShaderStage` 17, and on an adapter that does not grant it, it stops with an error.
- The HDR copy that reflections read on the next frame stays within the finite half-float range, on web and desktop (`screen_reduce.frag`). This keeps a saturated pixel from spreading frame after frame through the surfaces that reflect it.
- `Rendering.RayTracing.Reflections` has no effect on the web: WebGPU exposes neither ray queries nor acceleration structures. Reflections stay screen-space.

### World text

- The World Text component (`WorldTextSettings`) creates the same `WorldText` as the desktop when the scene loads. Scripts find it in `Scene.WorldTexts` and change its text, colors, size and orientation at runtime. The next frame draws them.
- `WorldTextBatcher`, shared with `WorldTextRenderer`, prepares the glyphs: per font, first the depth-tested labels and then the foreground ones, each group from back to front. The shader is `world_text.frag`: a distance field with outline and shadow, then exponential fog toward the horizon with `Rendering.WorldTextFogDensity`. As on desktop, text is drawn after rain and snow and skips the volumetric fog.
- The font is the page's Inter Regular, where the desktop uses the first system font. The distance field atlas is baked once per session, on the first scene with text, in about one second of WASM.

### Particles

- The Particle emitter component (`ParticleSettings`) creates the same `ParticleEmitter` as on desktop when the scene loads (`AuthoredEmitters`, shared with `SceneRuntime`). As on desktop, the player reads the component only at scene start: adding, changing or removing `Node.Components.Particles` later does not create or remove an emitter. Each frame, after the scripts, the emitter follows its node's position, turns the component's direction with the node, and spawns only while the node and its parents are visible. Then every emitter in `Scene.Emitters` of every loaded scene steps.
- Scripts add, change, burst and remove emitters through `Scene.Emitters`, `new ParticleEmitter(...)` and `Burst`, with the same code as on desktop.
- `ParticleBatcher`, shared with the desktop `ParticleRenderer`, packs the frame in the engine assembly. Alpha particles of all loaded scenes are merged and sorted back to front, and additive particles follow in emitter order. Consecutive particles with the same sprite and blend mode form one instanced draw of camera-facing quads. One call per frame hands WebGPU every instance, 40 bytes each. The particles are drawn after rain and snow and before the world text, before post-processing, depth-tested against the scene without writing depth. Per-particle colour (HDR for additive emitters), size, rotation, `SoftnessDistance` (the fade near opaque surfaces) and the volumetric fog match `particle.frag`.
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

### Water

- The Water component (`WaterSettings`) works as on desktop: rectangles, circles, the mesh of the node's Mesh Renderer, and infinite ocean, with still water, flowing water with a flow map, and analytic waves (`Gerstner` and `Stylized`). `App.GetWater(node)`, `App.WaterAt` and `App.SplashWater` return the same `WaterBody` as the desktop. A script changes the level, settings or shape at runtime and the next frame draws them.
- The values of each surface reach the shader from `WaterSurfaceUniforms`, shared with `WaterRenderer`. Water is drawn after opaque surfaces on a copy of HDR color and depth, with refraction and Beer-Lambert absorption, fresnel, sky reflection, the sun, point light reflections, the thin shore (`ShoreBlend`) and the rain rings of `water_fragment.glsl`. As on desktop, it skips the volumetric fog.
- With `ScreenReflections` and `Scene.Rendering.ScreenSpace.Reflections` on, still and flowing water enters the prepass as a flat surface and the material SSR pass traces it. The water shader then bends the lookup with the ripples, as `water_fragment.glsl` does.
- The ripple grids (128 × 128) advance at 120 steps per second with the same compute shader as `water_ripple.comp`. Rain from the active scene falls on the water wherever nothing shelters it, with the same upward raycast as the desktop against the meshes of Mesh Renderers and models. The web does not simulate the CPU copy of the grids (`RippleGrid.Step`): interpreted WASM cannot handle 16,384 cells per step. `WaterBody.GetHeight` therefore does not include ripples on the web.
- `WetShore` wets the ground around rectangles, circles and meshes with the mask from `decal_surface.glsl` (up to 32 visible masks per frame), like the decal the desktop adds for each body of water.
- Not yet ported, not used by Vesper Lane: the `Realistic` ocean, which on desktop computes the spectrum with FFT in compute shaders. On the web it is not drawn, and the player reports it once in the log. WebGPU allows it.
- The Ripple component (`RippleSettings`) leaves a ring at each interval on the given water or on the water under the node, as on desktop (`WebRipples`).
- Splashes from bodies falling into water (`BodySplashes`) follow PhysX dynamic bodies, which the browser does not run.
- Not yet ported, not used by Vesper Lane: liquid (the Fluid component, `FluidSettings`). The web player neither steps the particles nor draws the screen-space surface (`fluid_*.frag`), so `App.GetFluid(node)` returns a volume that the player neither fills from its Fill box nor steps. The player reports it once in the log. The solver runs on the CPU and the passes need nothing WebGPU lacks, but interpreted WASM cannot step thousands of particles per frame.

### Textures from scripts

- `Texture` and `App.LoadTexture(key, srgb, normal)` have the desktop's signatures, so the same script loads a project image and uses it in the browser: as a material map (`App.CreateMaterial(color, albedo, normalMap, heightMap)`, `App.SetMaterialAlbedo`), a particle sprite (`ParticleEmitter.Texture`), a trail image (`TrailEmitter.Texture`), a water map (`WaterBody.FlowMap`, `WaterBody.NormalMap`) or a Canvas2D image (`Canvas2D.DrawImage`). `srgb` samples the image as colour; `normal` as a normal map, whose Z the shader rebuilds.
- Loading is synchronous. The game package is in memory before the first frame, so `App.LoadTexture` returns a texture with its `Width`, `Height` and `MipLevels` set, and throws `FileNotFoundException` if the image is not in the package. The player uploads the texture when a pass first draws it, once for every scene and pass that uses it.
- The export packages every asset a script names in a string literal, such as `App.LoadTexture("spark.png")`, together with what the scenes reference and `build.extraAssets`. This applies to desktop exports too. A key built at runtime, such as `$"Textures/{name}.png"`, is not found by the export: list those images in `build.extraAssets`.
- The texture constructors and factories have the desktop's signatures: `new Texture(App.Graphics, width, height, rgba, srgb)`, `Texture.FromMemory`, `Texture.FromStream` (PNG, JPEG or KTX2) and `Texture.SolidColor`, and `new DynamicTexture(App.Graphics, ...)`. In the browser `App.Graphics` is a placeholder for the one WebGPU device. The player keeps the pixels on the CPU so that a new device receives them again, and generates the mips when it uploads them. `Texture.FromFile` throws `PlatformNotSupportedException`: the browser has no file system, so use `App.LoadTexture` or `App.OpenAsset` with `Texture.FromStream`.
- The caller owns a texture, as on desktop. `Dispose` frees the GPU copy at the end of the frame, and what still draws with the texture falls back to a default: the material's own map (white when it has none), the soft sprite for particles, flat water for a water map, and a plain rectangle in the tint colour for a Canvas2D image. A `DynamicTexture` that no pass draws during a frame is also freed and uploads again whole when it is drawn again.
- `Material.Albedo`, `NormalMap` and `HeightMap` return a `Texture`, as on desktop, so code such as `App.CreateMaterial(tint, asset.Albedo, asset.NormalMap)` or `App.SetMaterialAlbedo(other, asset.Albedo)` runs unchanged. Each returns the script's texture when one was set (`App.CreateMaterial`, `App.SetMaterialAlbedo`), else the image the material asset names, else white for `Albedo` and null for the other two. The material creates the texture of an asset image at the first call, reading only the image's size from the package, and returns the same object afterwards; it owns that texture, so do not dispose it. Differences from desktop: the asset's map drawn by the material and the texture the getter returns upload as two GPU copies when both are drawn, and nothing draws `HeightMap`. The getters cost nothing per frame: in Chrome the sample's **B** press, which reads both maps, builds a material and uploads its images, took one frame of 20.5 ms against a 7.3 ms peak before it, and the mean CPU frame stayed at 3.5 ms.
- `App.CreateMaterial` keeps its `heightMap` argument but draws nothing with it, because the browser has no parallax or displacement. `Texture.View`, `Sampler`, `PixelFormat`, `GpuBytes` and `IsBlockCompressed` are Vulkan objects and statistics of the desktop renderer and do not exist in the browser.

### Desktop APIs missing in the browser

The browser assembly compiles the same scene and scripting sources as the desktop, so most script code runs unchanged. These members of `AppServices` and the types scripts use have no browser version yet. A script that uses them compiles only for desktop, inside `#if !VULTURED_BROWSER`. [WEB_PARITY.md](WEB_PARITY.md) tracks the port of each one.

| Member | Why it is missing | Cost to port |
| --- | --- | --- |
| `App.Physics` as `PhysicsWorld`, `PhysicsBody` forces, velocities, mass and colliders, `App.GetRagdoll`, `App.GetVehicle` | The browser runs no PhysX: `App.Physics` is a `WebPhysics` with raycasts and overlaps | Large: a physics engine in WASM |
| `App.SoftPhysics`, `AddCloth`, `AddSoftBody`, `GetSoftObject` | Cloth and soft bodies are not ported | Large |
| `App.Decals`, `Scene.Decals`, `App.GetDecal`, `App.GetProjector` | Decals and projectors are not drawn in the browser | Medium to large |
| The toon, outline, layer and displacement properties of `Material` | The browser draws no toon, layers or displacement | Large: the shading models |
| `App.CreateViewTexture`, `CreateViewMaterial`, `Canvas2D.DrawImage(ViewTexture)`, `View.Target` | The browser renders one camera | Large |
| `App.CreateGraphMaterial`, `CreateCustomPostPass`, `SceneRendering.CustomPostProcessing`, `Skybox` | Custom GLSL passes and graph materials have no WGSL path | Large |
| `App.Gui`, `GetWidget` | The ImGui-based GUI is desktop only; use `Canvas2D` | Large |
| `App.Graphics` members, `App.Renderer`, `Profiler`, `TerrainHeightfield`, `SupportsRayMaterials` | Vulkan renderer objects; terrain is not ported | Not planned |
| `SoundBuffer.Load(audio, path)`, `SceneQueries.Raycast` | No file system; scene raycasts use `App.Physics.Raycast` in the browser | Small |

### Dynamic layers and dynamic textures

- `DynamicTexture` is the same class as on desktop: `Rgba`, `SetPixels`, `PaintAt`, `PaintStroke`, `PaintSphere` and `AverageAlpha` run in C# in the engine assembly, so scripts interpreted by Mono only make the calls. `App.CreateDynamicTexture` creates one, and `App.CreateMaterial(color, texture)` or `App.SetMaterialAlbedo(material, texture)` draws it as a shared material's albedo. A `DynamicTexture` is a `Texture`, as on desktop, so it also serves as a particle sprite, a normal map, a water map or a Canvas2D image. Each frame the player sends WebGPU only the rectangles that changed since the last frame (at most four per texture, merged), in one call per texture. Dynamic textures have one mip level in the browser.
- The Dynamic layers component (`DynamicLayersSettings`) works as on desktop: `App.GetDynamicLayers(node)`, `Scene.DynamicLayerSurfaces`, `PaintSphere`, `Coverage` and `Reset` behave the same, with the same layer UVs and the same blend in `mesh.wgsl`. The layer textures of a surface share one texture array and its tiled textures another, so a surface adds two sampled textures to the material pass whatever its layer count; the player asks the adapter for 19 sampled textures per stage. Tiled layer textures are resampled to 256 × 256 when the surface is built.
- Aim brushes with `DynamicLayerSurface.Raycast`, which needs no collider, or with `App.Physics.Raycast` on a node whose Body has the `TriangleMesh` shape. Both return the world point on the mesh that `PaintSphere` takes. The browser's physics tests every triangle of every triangle-mesh body, and its character controller queries them too, so for many painted surfaces prefer `DynamicLayerSurface.Raycast`. `Scene.Raycast` is desktop only.
- Cost: a sphere brush covering about 2 % of a 512 × 512 surface takes about 0.7 ms (removing a layer) to 1 ms (painting a colour) in headless Chrome on a desktop CPU, so a game can paint every frame. Building a surface (its texel map and initial layers) takes longer and happens when the scene loads or the settings change.
- Painted state lives in memory only, as on desktop: it is not saved and returns to the authored coverage when the scene reloads.

### Post-processing

- The player runs the `PostProcess.cs` chain in the same order and with the same math as the desktop. Bloom halves the HDR image over five levels and climbs back up, adding each blurred level to the previous one, then to the HDR image with `Scene.Rendering.BloomStrength`. Tone mapping applies `Exposure`, white balance, saturation, contrast, the Narkowicz ACES curve, vignetting and grain from `tonemap.frag`. FXAA (`fxaa.frag`) works on the already mapped image.
- The values arrive every frame from `Scene.Rendering` and `Scene.Rendering.PostProcessing` (`Contrast`, `Saturation`, `Temperature`, `Vignette`, `FilmGrain`, `Fxaa`), packed by `PostUniforms` as on desktop. A script changes them at runtime and the next frame uses them.
- Tone mapping and FXAA write through sRGB views, like the desktop's sRGB swapchain. Canvas2D stays on top of the chain.
- Before bloom, sun rays (`GodRayStrength`) and lens flare (`LensFlareStrength`) read a half-resolution mask of the sun disc and add to the HDR image, as in `sun_mask.frag`, `god_rays.frag` and `lens_flare.frag`. The sun's screen position and the fade as it leaves the view come from `SunScreen.Project`, shared with the desktop.
- The desktop multiplies exposure by the time-of-day factor (`TimeOfDay`). The web has no physical sky, so it uses `Exposure` as it is.
- Not yet ported, not used by Vesper Lane: depth of field needs three bokeh passes over the scene depth. Motion blur needs the velocity buffer, which the web does not write. WebGPU allows both.
- `CustomPostProcessing` stays desktop-only: its passes are GLSL shaders compiled at runtime, and WebGPU accepts only WGSL.

### Canvas2D

`App.Canvas` has the same shape as on desktop: `Size`, `Scale`, `Font`, `MeasureText`, `DrawText` with alignment and wrapping, `DrawRect`, `DrawImage` with a `Texture`, tint and UV rectangle, `PushClip` and `PopClip`. Layout uses the same code as the desktop (`CanvasGeometry`, `BakedFont`, `TextLayout`). The player draws the triangles in a WebGPU pass after the post-processing chain, on an sRGB view of the swapchain, so blending happens in linear light as on desktop. The font is Inter Regular, served with the page together with its OFL license. On desktop the canvas uses the first system font, so text width can differ slightly. Each image is one batch over its texture. `DrawImage` with a `ViewTexture` is missing: the browser renders one camera.

`DrawBlurredBackground(position, size, opacity)` draws the scene behind a rectangle, blurred, as on desktop. When a batch of the frame asks for it, the player copies the finished picture (after tone mapping and FXAA, before Canvas2D) and blurs it once with the desktop's `BlurPass` math: a separable Gaussian up to `Scene.Rendering.PostProcessing.BackgroundBlurRadius` of 8 framebuffer pixels, a Dual Kawase pyramid of up to four half-size levels above, through sRGB views so the blur averages linear light. Every rectangle of the frame samples that one result at its own screen position, with `opacity` as alpha and the clip of `PushClip` as scissor. The radius is clamped to 0..96, and at 0 the backdrop draws nothing, as on desktop. There is no ImGui pass to sit under, and `Panel.BackgroundBlur` waits for the GUI port. The web sample's **U** key shows a frosted panel at a 6 px and then a 32 px radius.

The blur runs only in frames that draw a backdrop. In headless Chrome at 1280 x 720 on an RTX 3060, its passes take 0.56 to 0.60 ms of GPU time at a 6 px radius (two full-size Gaussian passes) and 0.49 to 0.50 ms at 32 px (the Kawase pyramid). These are the medians of four runs from `?profile`, where `vulturedWeb.stats().timings` reports them as `Canvas2D backdrop`. The copy before them is not timed. The frame's CPU time showed no measurable change: 3.1 to 4.2 ms with a panel, against 2.7 to 3.7 ms after hiding it.

### CPU queries and kinematic controller

Assign a `BodySettings` to the nodes you want to query. `App.Physics.Raycast` returns the nearest node with distance in meters, point, normal, and UV for triangles. `OverlapSphere` returns the nodes that intersect a sphere. Both APIs accept a layer mask, a node to ignore and an option to include triggers.

The backend uses boxes, spheres, capsules and the triangles of the mesh the node's Mesh Renderer draws. As the desktop cooks a mesh collider once, the browser takes those triangles when a query first meets the body and keeps them, so later edits of a script's mesh reach the queries only after `App.RebuildMeshCollider(node)`. For `ConvexMesh` it uses the source triangles. An overlap with a mesh tests the triangulated surface. An overlap with non-uniformly scaled primitives uses a conservative radius. Skinning deforms the visible mesh, while queries use the rest geometry.

`App.GetCharacter(node)` returns a `Vultured.Physics.CharacterController` with the desktop's shape: `Move(velocity, seconds)` returns the distance moved, `Jump()` queues a jump, `IsGrounded`, `VerticalSpeed`, `Height` and `FootPosition` read the state, and assigning `FootPosition` teleports the character. With `Keyboard` on, the player uses WASD and Space. The controller uses the node's origin as the foot position and combines discrete steps, overlaps for obstacles and raycasts toward the ground (`WebCharacter`). It supports gravity, jumping, sliding along axes, and steps up to `StepOffset`, measured from the last floor. `Crouch()` shrinks the capsule to the desktop's default crouching height (the straight part at 40%) and keeps the feet in place, `TryStand()` restores the standing height only when the space it adds above the capsule is clear and returns whether it did, and `IsCrouching` and `Height` report the state; as on desktop, a crouched capsule steps no higher than it is tall. `Options` returns the `CharacterOptions` the desktop builds from the Character component. The browser honours its radius, height, slope limit, step offset, jump speed, slide and default crouching height; the air control, coyote time, jump buffer, maximum fall speed, ground snap and push options keep their values but do nothing. `Destroy()` stops the controller: the player no longer moves the node, `IsDestroyed` turns true and the moving members throw `ObjectDisposedException`, as on desktop. The overlaps behind the controller test a box collider exactly when its transform has no shear, so a flat scaled slab, such as a low ceiling, blocks only what touches it. The web sample's **H** key sends a walker crouching under a low beam, where `TryStand` fails, and walks it out until it stands. Crouching adds no work per frame; `TryStand` tests a few spheres over the added height. In Chrome on a desktop CPU the sample's median frame CPU was 3.55 ms with the walker standing and moved every frame and 3.5 ms once its controller was destroyed, so the controller's per-frame work is under the noise; frames that draw the walker's status line on the HUD measured about 4 to 4.2 ms. `App.GetBody(node)` returns a `PhysicsBody` that reads and writes the Body component's `IsTrigger` and `Layer`. PhysX simulation, joints, dynamic contacts, sweeps and forces stay outside the backend: the browser does not run PhysX. The Sandbox scene `web-queries` demonstrates the same CPU queries with desktop rendering.

### Audio and video

- `App.Audio`, `SoundBuffer` and `AudioSource` have the desktop's shape. `App.CreateSound(pcm)` and `App.PlaySound(sound, position, gain, loop)` create Web Audio voices with `Gain`, `Pitch`, `Loop`, `Position`, `ReferenceDistance`, `MaxDistance`, `RolloffFactor`, `Play`, `Pause`, `Stop` and `IsPlaying`. A voice with `Position` goes through an HRTF `PannerNode`. The player computes attenuation with OpenAL's clamped inverse law (`AudioAttenuation`), because the Web Audio inverse model does not stop at `MaxDistance`.
- `App.PlaySoundEffect` plays 16-bit PCM WAV files included in the assets. `Node.Components.Audio` starts a clip when the component enters the scene, with the same voices. Use a mono WAV for a spatial source.
- The browser keeps the page muted until a gesture: the first click or key press in the canvas, or **Enable audio**, starts the audio. Loops started earlier restart at that moment. One-shot sounds requested before the gesture are lost.
- Set `Node.Components.Video` on a mesh with UVs. When the scene loads, each Video component opens a player bound to its node, with the component's `Autoplay`, `Loop` and `Volume`, as on desktop; `App.GetVideo(node)` returns it. Editing the component while the scene runs does not change the player, as on desktop. Pick a format the browser plays, such as WebM VP8. Before **Enable audio**, videos play muted. The sample's WebM comes from the clip in the desktop `video` scene.
- `App.Videos` is the desktop's `VideoService` and its players are the desktop's `VideoPlayer`, so the same script code runs on both: `App.Videos.Open(App.AssetPath("clip.webm"))` and `Remove`, then `Play`, `Pause`, `Stop`, `Seek`, `Loop`, `Volume`, `PlaybackRate` (0.25 to 4, pitch included), `PrepareAsync`, `Position`, `Duration`, `PresentedTimestamp`, `PresentedFrames`, `DroppedFrames`, `IsPlaying`, `Error`, the `EndOfStream` event and `BindMaterial(node)`. In the browser `App.AssetPath` returns the package key, and `Open` also takes the key itself. The player's `Texture` is a `VideoTexture`, a `Texture` you can pass to `App.CreateMaterial`, `App.SetMaterialAlbedo` or `Canvas2D.DrawImage`, as on desktop. Name the video in a script string literal, a scene or `build.extraAssets` so the export packages it.
- Each player is an `HTMLVideoElement`, and the browser keeps the clock: `Position` and the counters follow the element once a frame, after the scripts, in one call for all the scene's players. Commands reach the element at once. Each element has one GPU texture at its size, shared by the meshes it plays on and its `VideoTexture`; the renderer copies the element's picture into it with `copyExternalImageToTexture` only when `requestVideoFrameCallback` reports a new picture, so a 30 fps clip costs 30 copies a second whatever the display rate.
- Differences from desktop: `BindImage` is missing until the GUI port, and projectors do not take videos. `UsesAudioClock` is always false, because the element times picture and sound together. `PresentedFrames` counts the pictures the browser presented and `DroppedFrames` comes from `getVideoPlaybackQuality`. `Duration` is 0 and `Texture` null until the element has loaded the video's metadata and first picture, a frame or more after `Open`. A looping element restarts by itself at its end and raises `EndOfStream` once per loop.
- The web sample's **V** key pauses the panel's video at 1.5 s, plays it at double speed and draws its texture on the HUD, then opens a second player of the clip from script and binds it to the metal sphere, and last removes it. Cost, as the median frame CPU time over 80 samples in headless Chrome on a desktop CPU: 1.80 ms with the panel's player, 2.30 ms with the second player bound to the sphere and its texture on the HUD, and 2.27 ms once the second player was removed. A player's per-frame work is under that drift of about 0.3 ms.

## Verify the site

The export uses .NET 11 with the local `wasm-tools` and `wasm-experimental` workloads. To publish the runtime without a project's content, run `dotnet publish src/Vultured.Web -c Release -warnaserror`. The output is in `src/Vultured.Web/bin/Release/net11.0/browser-wasm/publish/site`. To include the manifest, scenes and package, use `build_export`.

With the server running, run the Node smoke test again.

```powershell
node tools/test-web.mjs artifacts/web-ext http://localhost:8080/ --precompressed
```

The test runs Mono WASM and the `Behaviour` scripts for 900 frames. It checks uploads, fog, grading, ambient occlusion, rain, the authored and script-created particle emitters with their sort, batches and sprites (a loaded texture, a painted dynamic texture and the default), the authored and script-created trails with their width, colour, blend and texture, the material built from loaded textures, the material built from a material asset's map getters, the light cookies a script assigns (a painted window, a loaded image and a cube cookie), the Canvas2D image, the puddle with reflections and the clouds toggled from script, the ambient lighting bake, the world text rewritten from script, the meshes a script makes, edits once a frame and draws, picking, the animated palette, scene transitions, the media components, resource recreation and additive startup. With `--precompressed` it checks the HTTP representations and sums the Brotli bytes of the startup resources.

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
- Extend coverage of materials and terrain. Evaluate WebGL2 based on the devices to support.
