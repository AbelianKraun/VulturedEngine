# What the engine still needs

Work list, in execution order within each section. Checked items are done and verified: on-screen rendering items with the validation layers enabled, the rest with tests.

## Foundations
- [x] Window, Vulkan 1.3 device, swapchain, dynamic rendering
- [x] Validation layers and debug messenger in Debug builds
- [x] Window resize, minimize and restore
- [x] GPU buffers with staging upload
- [x] Indexed meshes, depth buffer, perspective camera
- [x] Keyboard and mouse input, free camera
- [x] `Application` class with game loop and time (clamped delta, total time, FPS)
- [x] Logging instead of `Console.WriteLine`
- [x] Debug names on Vulkan objects (`VK_EXT_debug_utils`) for readable messages and RenderDoc (Renderer, PostProcess and DebugUi not named yet)
- [x] Deferred resource destruction queue (free when the GPU is done with them)
- [x] GPU memory allocator (sub-allocation instead of one allocation per resource)
- [x] Persistently mapped uniform buffers instead of mapping every frame

## Rendering
- [x] Vertices with normals and UV coordinates
- [x] Textures: loading from file, upload, sampler
- [x] Descriptor sets: per-frame and per-material data
- [x] Materials
- [x] Directional and ambient light
- [x] Mipmaps and anisotropic filtering
- [x] MSAA antialiasing
- [x] Point lights, up to 8 per scene
- [x] PBR materials (metallic-roughness), numeric factors only
- [x] Metallic-roughness, occlusion and emissive textures
- [x] Normal maps and tangents
- [x] Correct normal matrix for non-uniform scale
- [x] Spot lights and more than 8 lights (clustered forward, up to 1024)
- [x] Directional light shadows with shadow map and PCF filter
- [x] Cascaded shadows (4), with texel snapping
- [x] Blending between cascades and shimmer measurement (`tools/shadow-shimmer-test.ps1`)
- [x] Point light shadows
- [x] Light cookies (texture projected by spot and point lights)
- [x] Area lights (rectangular, LTC)
- [x] Textured area lights
- [x] Advanced materials: sheen (fabrics), clear coat (paint, lacquer), subsurface scattering for skin (separable SSS), anisotropy, transmission and thickness, iridescence
- [x] Video playback on textures (3D materials, screens) and in the GUI with FFmpeg (dynamically linked LGPL build, no GPL components; cross-platform), per-frame upload without stalls, audio synced through OpenAL, play/pause/loop/seek
- [x] HDR rendering to an intermediate target, ACES tone mapping with exposure
- [x] Procedural sky that lights the scene from every direction
- [x] Skybox from an HDR image and prefiltered image-based lighting (IBL), also from the procedural sky with clouds
- [x] Sorted transparency and alpha test
- [x] Correct shadows for alpha-tested materials
- [x] Frustum culling with bounding spheres, for the camera and the sun
- [x] Automatic instancing (205 → 107 draw calls in the Sandbox)
- [x] Bloom
- [x] FXAA and other post-processing effects (FXAA, color grading, vignetting, grain)
- [x] On-disk pipeline cache
- [x] `#include` between shaders and a single pipeline builder
- [x] Build-time shader compilation with a SPIR-V cache (ShaderBake)
- [x] God rays (screen-space sun light shafts)
- [x] Lens flare
- [x] Volumetric clouds
- [x] Clouds: GPU cost measured (1.1 ms in the default scene, 3.2 ms in the terrain: `docs/PERFORMANCE.md`)
- [x] Dynamic textures: paint on a texture at runtime (brush on the surface through raycast and UV, render target, partial update)
- [x] Dynamic layers: up to five mask-blended material layers per mesh, painted at runtime with world-space brushes, on desktop and web
- [x] Clouds: high cost (1.1 ms out of 2.25 in the base scene, 3.2 out of 5 in the terrain): a quarter of the pixels with temporal reconstruction
- [x] Screen-space ambient occlusion (GTAO)
- [x] Screen-space reflections (SSR) with IBL fallback
- [x] Hardware ray tracing (VK_KHR_ray_tracing_pipeline / ray query): shadows and reflections
- [x] Dynamic global illumination (DDGI probes updated with ray tracing)
- [x] Multiple cameras and views: split screen, multiple viewports, rendering a second camera to a texture (3D preview inside a menu, mirrors, monitors)
- [x] Volumetric flames with flickering light
- [x] Particle system (CPU, instanced billboards, additive and alpha)
- [x] Particles: soft particles, count in the ImGui window

- [x] Hardware tessellation with displacement maps: adaptive factors based on distance and screen size, crack-free edges, consistent shadows and prepass, per material
- [x] Parallax mapping: parallax occlusion mapping with self-shadowing and correct depth, falling back to simple parallax at a distance
- [x] Planar mirrors (planar reflection): reflected view with an oblique clip plane, adjustable resolution and update rate, roughness and normal map distortion, per-frame mirror budget

- [x] Bug: area lights (rect lights) do not seem to work on screen; redo the `area-lights` scene in the dark, lit only by area lights. The LTC shading was correct (same irradiance as an equivalent point light); in the daytime scene the sun drowned them out. The scene is now at night, with four switchable area lights and a floor of varying roughness
- [x] Bug: motion blur on individual moving objects does not seem to work (only camera blur?). The trail scaled with the frame time: at 165 Hz it was 60/165 as long as at 60 Hz. `ShutterAngle` is now relative to 1/60 s and the trail no longer depends on the frame rate; `post-static` reference with a still camera

- [x] Decals: projection of textures (albedo, normals, roughness) onto existing surfaces through box volumes, for bullet holes, dirt, writing and footprints. Deferred or clustered decals with sorting and per-layer mask, fade at grazing angles, pool with lifetime for dynamic decals. Node component, controllable from a `Behaviour` and from the editor, with a demo scene.
- [x] Projectors: a light that projects an image or a video (like a video projector or a stage gobo) with shadows, cone and attenuation, distinct from the existing light cookies. Node component, controllable from a `Behaviour` and from the editor, with a demo scene.

## Scene and content
- [x] Scene graph with hierarchical transforms
- [x] Draw call sorting by material and mesh
- [x] glTF 2.0 model loading (geometry, base color, PBR factors)
- [x] Built-in primitives: cube, plane, sphere
- [x] Cylinder, cone, capsule
- [x] World matrix cache
- [x] Asset manager with cache and reference counting
- [x] CPU skeletal animation (clip sampling, joint matrices)
- [x] GPU skinning
- [x] Scene save and load (JSON, meshes and materials by key)

## Sky, atmosphere and water
- [x] Physical sky: atmospheric scattering (Rayleigh, Mie, ozone), sun, sunrise and sunset
- [x] Day-night cycle with stars and moon, lighting and IBL that follow the time of day
- [x] Aerial perspective (aerosol haze in the distance)
- [x] Height fog and volumetric fog (froxels), volumetric lights from sun, spot and point lights
- [x] Ocean with waves (FFT or Gerstner sum), reflections, refraction, foam
- [x] River with flow map
- [x] Interactive ripples: an object that falls into the water makes waves (grid simulation) and splashes
- [x] Liquid simulation: Position Based Fluids on the CPU (Fluid component, taps, buoyancy) drawn with screen-space fluid rendering; tank station in the `water` scene

## Weather and effects
- [x] Weather system with ready-to-use presets (clear, rain, snow, thunderstorm) and gradual transitions between presets
- [x] Rain: streak drops around the camera, ground splashes, wet surfaces (reflections and puddles), occlusion under roofs
- [x] Snow: flakes with wind, accumulation on upward-facing surfaces
- [x] Thunderstorm: procedural (branching) lightning, a flash that lights the scene and clouds, thunder delayed by distance
- [x] Electric effects: arcs between two points, animated discharges, glow and flickering light
- [x] Electric arc as a node component, serialized and editable in the editor, instead of the `Scene.ElectricArcs` list. The path can follow a spline (Spline component on the same node or on a linked node) as well as the segment between two points, with discharges branching along the curve. Controllable from a `Behaviour` and shown in the demo scene.

## Splines and animation
- [x] Catmull-Rom, Bézier and linear splines with constant-speed parameterization and twist-free frames
- [x] Objects and cameras that follow a spline
- [x] Meshes generated at runtime along a spline (roads) with PhysX collision
- [x] Meshes deformed along a spline (guardrails)
- [x] Ribbon trails with width and color over time, textures, depth fade and an editor component
- [x] Value tweens (floats, vectors, rotations, colors), sequences, repeats, yoyo
- [x] Easing presets (ease in/out/in-out, back, elastic, bounce, cubic-bezier, steps)
- [x] Animation curves with editable keyframes and tangents

## Terrain
- [x] Heightmap with LOD (chunked geomipmapping with skirts); collision data ready (`Heightfield`, `PhysicsWorld.CreateHeightfield`)
- [x] Layered terrain painting (splat map) with height blending
- [x] GPU-instanced grass with wind
- [x] More grass techniques. The dense meadow uses GPU generation and Hi-Z culling, Bézier blades, simplified blades and distant cards. Maps modulate density, height, color and species. Sources on nodes bend the grass, which recovers over time. See the `grass-field` demo and the [technique comparison](docs/GRASS.md).
- [x] Vegetation (trees and bushes) scattered with rules and LOD
- [x] Terrain: smooth transition between LOD levels (geomorphing), painting without GPU stalls
- [x] Terrain: point lights on the terrain tested in the `point-shadows` scene

## Gameplay
- [x] Entities and components (ECS)
- [x] Physics and collisions with NVIDIA PhysX (MagicPhysX, DLL built from source with `tools/build-physx.ps1`)
- [x] Physics: terrain collision in the `--terrain` scene (PhysX heightfield from the `Heightfield`), character controller
- [x] PhysX joints and constraints: fixed, hinge, prismatic, spherical, distance, D6, with limits, motors and breaking
- [x] Ragdoll (PhysX bodies and joints mapped onto the skeleton, animation → ragdoll transition)
- [x] Character controller: moving platforms, pushing dynamic bodies, crouching, third-person camera
- [x] Query utilities: ScreenPointToRay and camera/viewport/world conversions, multiple raycasts with layers, sweeps, overlaps, mesh raycasts with UV, debug draw
- [x] Demo scenes for joints, GUI, splines, animation, queries, dynamic textures and skinning
- [x] Cloth demo scene
- [x] Soft bodies and cloth (XPBD on the CPU, collisions with PhysX bodies)
- [x] Runtime collider editing (selection, gizmo, ImGui window) in the `joints` and `colliders` scenes. Gizmo and undo in Vultured Editor.
- [x] Gamepad (joypad) support: camera, action mapping, ImGui navigation
- [x] Audio (OpenAL Soft, 3D sources)
- [x] Immediate-mode debug UI (ImGui) with frame statistics
- [x] ImGui: UI clicks ignored by the camera, full key map, DPI scaling (scales other than 1 not tested)
- [x] Text and 2D UI (Canvas2D, system fonts)
- [x] Text: GPOS kerning, DPI scaling (scales other than 1 not tested)
- [x] Component-based GUI system: button, checkbox, select, text field, slider, 9-slice panels, layout, keyboard and gamepad focus, themes (`gui` scene, gamepad adapter still to add)
- [x] 3D text in the world (billboard and oriented flat text)

- [x] Vehicles: PhysX chassis with suspension (spring, damper, travel, anti-roll bar), tires with a friction model (longitudinal and lateral slip, Pacejka-style curves, different surfaces), drivetrain (torque curve, gearbox, clutch, differential), steering, brakes and handbrake, keyboard and gamepad controller, chase camera, engine audio, drivable from scripts

## Project quality
- [x] Complete scripting API for Behaviours: per-scene rendering settings (volumetric fog, SSR/GTAO, toon outlines, post-processing with DOF, motion blur and bloom, custom passes) live in `Scene.Rendering`, serialized and editable in the editor; `AppServices` creates materials, custom passes and sounds. The Sandbox `scripting` scene has a script for cameras, sky and clouds, time of day, weather, ocean, lights, physics and GUI. Ray tracing and DDGI are not in the engine yet: when they arrive, their settings go in `Scene.Rendering`
- [x] Sandbox split into test scenes, one per feature (--scene <name> and ImGui menu)
- [x] Rare Sandbox crash with an access violation (0xC0000005): 1 in 5 runs in the fence scene of render-test, possibly the same cause as the input test crash. 30-frame `showcase` test with a GUI mutex: 0 crashes in 50 exits without the change, 0 crashes in 150 exits with the change. One run with the change timed out after the scene loaded and had to be repeated. Destroying the window frees the GLFW callbacks.
- [x] Flaky input test: 2 failures in 6 runs and a heap corruption crash (0xC0000374), cause not found in the previous test. The current test uses `ScriptedInput` for keyboard, mouse and gamepad.
- [x] Automated resize test (`tools/resize-test.ps1`)
- [x] Automated keyboard and mouse input test (`tools/input-test.ps1`)
- [x] Unit tests for camera, scene graph, mesh generators, tangents and frustum
- [x] README with build instructions and project structure
- [x] Rendering tests with image comparison (`tools/render-test.ps1`, `--deterministic` mode, swapchain readback)
- [x] glTF loader test without a GPU
- [x] Release build and performance measurements (`tools/perf.ps1`, per-pass GPU timestamps, `docs/PERFORMANCE.md`)

## Style and advanced post-processing
- [x] Realistic ocean (multi-cascade Tessendorf FFT, Jacobian foam, subsurface on the crests) and stylized ocean (flat colors, foam lines at intersections, cartoon waves), chosen with a preset
- [x] Cel shading: stepped lighting (ramp), rim light, stepped specular, outlines (inverted hull and screen-space edge detection)
- [x] Reusable blur (Gaussian/Kawase, also for GUI backgrounds) and depth of field (bokeh)
- [x] Camera and per-object motion blur (velocity buffer)
- [x] Custom shaders: materials with a user-written GLSL surface function, their own parameters and textures, hot reload; custom post-processing passes

## Editor (what is missing)

Current state: ImGui shell with docking (hierarchy, Object/Scene/Project inspector, toolbar, status bar), Move/Rotate/Scale gizmo with local or world axes and snapping, multi-selection and group editing, orthographic camera with bookmarks, undo/redo through JSON snapshots of the whole scene, Play on a copy of the scene with pause and step, C# scripts compiled with Roslyn on save, player export, asset browser, prefabs, shared materials and additive scenes, components editable from the inspector, CLI and MCP, tools for terrain, splines, texture painting and physics queries.

### Layout and workflow
- [x] ImGui docking with resizable and floating panels in the editor window. Per-project layout in `.editor-layout.ini`.
- [x] Console with level filters and search. The existing console sits beside stderr and can now be docked.
- [x] Profiler window with `GpuProfiler` timings, CPU timings and allocation counters.
- [x] Per-project preferences with theme, shortcuts and automatic compilation.
- [x] Visible undo history; command-based or diff-based undo instead of full scene snapshots (memory on large scenes)

### Viewport and gizmos
- [x] Rotation and scale gizmos, local/world toggle, grid and angle snapping
- [x] Multi-selection (Shift/Ctrl, rectangle) with group editing in the inspector
- [x] Icons and wireframes for lights, cameras, audio sources, colliders and joints
- [x] View axis gizmo, orthographic view, scene camera bookmarks
- [x] Scene view and game view side by side during Play, with a resizable splitter.

### Hierarchy and assets
- [x] Common internal asset format: meshes, textures, materials and animations imported into a single engine format, so that importers for more formats (glTF, FBX, OBJ, PNG, JPG, TGA, HDR, EXR…) can be added without touching the runtime.
- [x] Project-based management instead of single-scene: open, create and recent projects, project settings. Solution generation for Visual Studio and VS Code (.slnx and .csproj with engine references) for script IntelliSense, compilation and debugging.
- [x] Duplicate, copy/paste and rename in the hierarchy with configurable shortcuts.
- [x] Search and filtering in the hierarchy, assets and scripts.
- [x] Asset browser with folders, thumbnails, previews, drag-and-drop import, import settings and reimport.
- [x] Prefabs, nested prefabs and variants. Instances keep their references and support Apply, Revert and Unpack.
- [x] Multiple open scenes and additive loading in the editor, Play and export. The active scene provides the global configuration.
- [x] Materials as shared assets with previews and access from a `Behaviour` through `App.Materials`.

### Play mode and scripts
- [x] Pause and single-frame simulation step.
- [x] Automatic recompilation on save with `FileSystemWatcher`. The updated code takes effect on the next Play.
- [x] Build settings window with included scenes, window icon, configuration and RID saved in the project.

### Engine features without editor tools
- [x] Colliders in **Physics body**. Box, sphere, capsule and mesh with an outline in the viewport and handles for the primitive shapes.
- [x] **Animator** with clip selection and pose preview. Timeline and dope sheet of the glTF channels for scrubbing. Editable graph and dope sheet for tween and trail curves.
- [x] **Camera** on a node with viewport, order, mask and texture output. A mesh node can show the output as a monitor.
- [x] Volumetric fog already exposed in **Scene → Image and post-processing** and serialized. Added editing of local box and sphere volumes.
- [x] `TimeOfDay` already exposed in **Scene → Sun, sky and clouds** and serialized.
- [x] **River water** and **Ripple emitter** serialized. The river uses the node's mesh or a plane. The emitter sends periodic impulses.
- [x] **Cloth** and **Soft body** serialized. In Play they create the simulation and update the dynamic meshes.
- [x] **3D text** with a preview in the scene view. **Trail emitter** already serialized and active in Play.
- [x] **GUI layout** with a preview of the rectangles computed by the game layout, selection on the canvas and editing of size, margins and anchors.
- [x] WAV preview in the Assets browser and in **Audio source**, with playback stop.
- [x] Audit. SSR, GTAO, depth of field and motion blur are already in **Scene → Image and post-processing**. Textured rectangular lights are in **Scene → Local lights**.

### Unity-style overhaul
- [x] Unity-style shortcuts: Q/W/E/R/T/Y for the tools, F to frame the selection (Shift+F to follow it), Z pivot/center, X local/world, Ctrl+D duplicate, Ctrl+Shift+N empty node, Alt+Shift+A toggle active, Ctrl+P/Ctrl+Shift+P/Ctrl+Alt+P for Play/Pause/Step, Ctrl+Shift+F align with view, Ctrl+Alt+F move to view. Unity-style navigation, even without holding the right button: arrows to move on the plane, middle button (or Q hand + left) to pan the view, Alt + left to orbit around the pivot, Alt + right and the wheel to zoom, double-click in the hierarchy to frame. Right button + WASD/QE is still fly mode, with Shift to run and the wheel for speed.
- [x] Snapping: hold Ctrl for configurable move, rotate and scale increments, V for vertex snap (vertex under the cursor onto a vertex of another mesh), Ctrl+Shift for surface snap with normal alignment, a command to align the selection to the grid, a visible grid in the view.
- [x] Dragging from the asset browser: a model into the scene view (placed on the surface under the cursor, with a preview while you drag) or into the hierarchy (as a child), a material onto an object, prefabs, a script onto a node, audio and textures with the matching component or material.
- [x] Rect tool (T) and combined tool (Y); plane handles on the move gizmo.

### Later
- [x] Layer and tag names in **Project**. Nodes save tags and rendering mask. Bodies save the PhysX layer. The symmetric matrix filters shape pairs through the PhysX simulation data.
- [x] Bake: lightmaps, occlusion, navmesh
- [x] Version control integration

## Build and distribution
- [x] Scene list in the build and `App.Scenes` API with replacement, additive loading, unloading and a loading screen.
- [x] `game.pack` asset package, read per entry through the archive index.
- [x] Exclusion of assets not reachable from the included scenes. `extraAssets` declares assets requested by name at runtime.
- [x] Cooking with KTX2 textures, binary meshes and scenes, incremental SHA-256 cache.
- [x] BC7 encoder and direct GPU upload of block-compressed textures.
- [x] Separate `Vultured.Player` executable. It uses compiled scripts. The export excludes ImGui, the editor and the compiler.
- [x] Export for Linux and macOS RIDs, PhysX and FFmpeg build layout and scripts. Startup verified on Windows x64.
- [ ] Test the player and the native libraries on Linux and macOS.
- [x] More complete builds: icon embedded in the executable, exe name, version and company information in the Windows resources, splash screen, name and icon for Linux (.desktop) and macOS (.app bundle with Info.plist).
- [x] First web export with .NET WASM, WebGPU, input, Web Audio and `game.pack` loading. [Guide and architecture](docs/WEB.md).
- [x] Extend the web player to additive scenes, advanced materials and passes, video playback and geometric queries. [Plan](docs/WEB.md#plan-for-the-next-phases).
- [x] Slim down the web player. Build the CPU runtime into `Vultured.Browser`, apply IL trimming and publish precompressed Brotli and gzip files. Initial transfer of `samples/Web` with Brotli from 11.84 MB to 2.05 MB.
- [x] Build settings window with scenes, window icon, name, version and Debug/Release configuration.

## Final step (after merging the work in progress)
- [x] Engine name: Vultured.
- [x] Editor UI/UX review. The panels and the launcher share theme, typography and widgets. The dock keeps native dragging and adopts the SqlCraft tabs. See the [visual system](docs/EDITOR_DESIGN.md).
- [x] Scripting API for games and applications with `AppServices`, `Behaviour.App`, `EditorApp`, `PlayerApp`, the `Scripts` namespace and the **Main camera** and **UI widget** labels.

## Showcase (repo D:\Projects\VulturedShowcase)
- [x] Move After the Storm, Cistern at Dawn and Night Workshop into editor projects in the showcase repo.
- [x] AAA quality in all demos (first step: RT shadows, DDGI, RT reflections where they hold up, post-processing): ray tracing enabled (reflections, shadows, GI where available) and advanced lighting (volumetrics, area lights, tuned exposure and tone mapping).
- [x] Cistern at Dawn: remove the light flicker in the fog. Spot lights in the fog use two fixed samples per froxel instead of the jittered point: temporal variance in the beam from 30.2 to 2.4.
- [x] After the Storm: real puddles in the woods. Ten pools dug into the terrain, wet edges and ripples, a water level that follows the rain, SSR reflections.
- [x] Night Workshop: dynamic ray tracing scene, with moving objects and lights. A swinging pendant lamp, a turntable with a chrome sphere, a flickering neon; RT ON enables reflections, shadows and GI.
- [ ] RT reflections on the After the Storm puddles: black blotches and noise at the edges. Cause unknown; it is not the alpha test, because all the woodland materials are opaque. For now the demo uses SSR.
- [ ] Replace the primitives with Quixel Megascans assets (downloaded by the user into D:\Projects\Megascans).

## Components and editor review
- [x] Mesh Renderer as a component: `NodeComponents.MeshRenderer` (keys and `RayMask`) plus the runtime `MeshRenderer` from `App.GetMeshRenderer`; cloth, soft body and river drive its mesh without hidden children; format 2 scenes migrated with `tools/migrate-mesh-renderer.cs`.
- [x] Full editor review: immediate Add component with search, groups and unavailability reasons, rotations in degrees, consistent masks and colors, Edit menu and Delete key, light gizmos only on the selection, empty states; results and leftovers in [docs/EDITOR_REVIEW.md](docs/EDITOR_REVIEW.md).
- [x] Live component editing: every field writes to the node with one undo step per drag, invalid values stay red on the field and the panel reflects undo, CLI and scripts; the leftovers of the review in [docs/EDITOR_REVIEW.md](docs/EDITOR_REVIEW.md) are closed too.
- [x] Unity-style entities: lights (Point, Spot, Area, Directional) and the camera (Main) are components on nodes in the hierarchy, posed by the transform; removed `Scene.PointLights/SpotLights/RectLights`, `Scene.Camera` and the sun in `Lighting`; runtime decals, projectors and electric arcs go through the components (`App.GetLight`, `GetCamera`, `GetDecal`, `GetProjector`); scene format v3 with `tools/migrate-entities.cs`.
- [x] Meshes created and modified at runtime from scripts: `App.CreateMesh` with static or dynamic `MeshUsage`, `SetGeometry`/`SetVertices`/`SetIndices`/`Edit` with any number of vertices and triangles, normals and tangents on request, updated bounds, BLAS (refit or rebuild) and picking, `App.RebuildMeshCollider` and `App.SaveMeshAsset` (.glb in `Assets/`); `runtime-meshes` scene.
- [x] Water unified as a component: `Water` on a node with Infinite/Rectangle/Circle/Mesh shape, Ocean/Flow/Still waves and a level from the node's Y (`App.GetWater(node).Level`); ripples from the Ripple component, from `App.SplashWater`, from rain (with shelter) and from dynamic bodies that cross the surface; `Scene.Ocean` and River removed, scene format v4 with `tools/migrate-water.cs`; `water-shapes` scene.
- [x] Puddles with `Water`: `ShoreBlend` from opaque depth, `WetShore` as a wet decal, `ScreenReflections`, `Roughness`, procedural rain rings and a sun reflection in shadow.
- [x] Water reflections with the quality of material SSR: water with `ScreenReflections` enters the prepass and the SSR pass traces it (Hi-Z, mips of the previous HDR frame, temporal history); ripples bend the lookup. The AfterTheStorm puddles are `Water` components, without `puddle.glsl`, `soaked-ground.glsl` and `basin-map.png`.
- [x] Fog volumes that thin out: `FogVolume.ClearBox`/`ClearSphere` remove a fraction of all fog inside them (`FogVolumeBlend.Clear`), with public read access to the volumes, editor editing, saving and a `fog-clearing` scene. Used in the Vesper Lane interiors.

## Feature backlog

Candidates from a read of the code at v0.1.8, each checked against the code by a second reader. Effort in brackets is an estimate: S is days, M is one to two weeks, L is about a month, XL is more. Items are ordered by impact, then effort, within each group.

### Build first: gameplay foundations

- [x] Script fields in the inspector (L)
- [x] Spawn prefabs and full nodes at runtime (L)
- [x] Collision and trigger callbacks on scripts (M)
- [x] Async gameplay code: waits, timers, time scale, late and fixed update (M)
- [x] Save games and checkpoints (M)
- [x] Pose layer with crossfades, blend spaces, masks and additive clips (M)
- [x] Animation events and root motion (M)
- [x] Autosave and crash recovery (S)
- [x] Continuous collision, axis locks and the missing body settings (S)

### Rendering and lighting

- [x] Shadows for spot and area lights, with contact-hardening softness (M)
- [x] Reflection probes with box projection (M)
- [x] Automatic exposure, and colour grading with tint, lift, gamma, gain and colour tables (M)
- [x] A modern tone-mapping curve beside ACES and neutral (S)
- [x] Quality tiers with an automatic frame-time budget (M)
- [x] Visual frame debugger and render debug views (L)
- [ ] Temporal anti-aliasing with upscaling and dynamic resolution (XL)
- [ ] Global illumination everywhere: scrolling probe cascades plus baked probes (XL)
- [ ] GPU-driven rendering for meshes, with automatic LODs (XL)
- [x] Post-process volumes (M)
- [x] Cloud shadows and moving light on the landscape (M)
- [x] Shadowed light beams in volumetric fog: point and spot lights scatter in the fog through walls and objects
- [x] Light channels and IES profiles: let each point, spot and area light choose which layers it affects, as projectors and decals already do with ReceiveMask, and load real lamp photometric files to shape the beam
- [x] Order-independent transparency: transparent objects are sorted only by the distance of their bounding centre (Renderer.cs line 750), so intersecting or large glass panes can blend in the wrong order
- [ ] Path-traced reference view and final-quality render (XL)
- [ ] Ray tracing that sees leaves, glass and terrain foliage (XL)

### Materials, shaders and assets

- [x] Custom GLSL shaders as material assets (M)
- [x] UV tiling, texture transforms and triplanar mapping (M)
- [x] Model import settings and pre-import report (M)
- [x] Material instances and per-object overrides (L)
- [x] Automatic mesh LODs at import (L)
- [x] Texture streaming with a memory budget (L)
- [ ] Visual shader graph on a node canvas (XL)
- [x] Compressed glTF import: read Draco and meshopt geometry and KTX2 or WebP textures inside .glb files, which many downloaded models use
- [x] Shader cooking for exports: compile surface graphs and custom GLSL to SPIR-V during the build, so shader errors stop the export and the shipped game does not compile them at load
- [x] Export a selection or scene as glTF: write nodes, materials, textures and skins to a .glb for Blender or other tools
- [x] Vertex colors and wider glTF material support (L)
- [ ] Compressed HDR and mobile texture formats (L)
- [ ] High-poly to low-poly map baker (L)
- [ ] Gaussian splat import and rendering (XL)

### Animation and characters

- [x] IK and procedural constraints: feet, hands, look-at (M)
- [x] Visual animation state machine with live debugging (L)
- [x] Morph targets and a face panel (L)
- [x] Humanoid retargeting and shared animation library (L)
- [ ] Cinematic sequencer (XL)
- [x] Spring bones for hair, tails, straps and capes (M)
- [x] Camera director with virtual cameras and shake (M)
- [x] Animation culling and update rate by distance: every Animator advances and resamples its skeleton every frame (SceneRuntime.Update), even off screen, so skipping or slowing distant characters would allow far more of them on desktop and web
- [x] Motion recorder: capture moving nodes, vehicles or ragdolls during Play and save them as a sequence or animation clip for replays and cutscenes
- [x] Bone hitboxes and posed picking: attach simple shapes to joints and return the bone name on a raycast
- [ ] GPU animated crowds (L)

### Physics and simulation

- [x] Buoyancy and boats on the Water component (M)
- [x] Cables and ropes as a component (M)
- [x] Force zones: wind, explosions, gravity wells and conveyors (M)
- [x] Breakable objects: pre-fractured meshes that shatter on impact (L)
- [x] Several colliders per object, with automatic convex decomposition (L)
- [x] Ragdoll wizard for imported characters, with hit reactions (L)
- [x] Surface types that link physics, sound and effects (L)
- [ ] Navigation upgrade: crowd avoidance, moving obstacles, area costs and jump links (XL)
- [x] Physics placement in the editor: select props and let them fall and settle onto the scene in Edit mode, then keep the resting poses as one undo step
- [ ] Cloth for real garments: any mesh, painted pins, tearing (XL)
- [ ] Liquid on the GPU, plus sand and snow (XL)

### World and environment

- [x] Underwater view and caustics (M)
- [x] Persistent ground marks in snow, mud and sand (M)
- [x] One wind field with local wind zones (M)
- [x] Terrain sculpting in the viewport and from script (L)
- [x] Non-destructive terrain layers with spline roads and rivers (L)
- [ ] Custom foliage, automatic mesh LODs and octahedral impostors (XL)
- [ ] Large worlds: tiled terrain, distant proxies and origin shifting (XL)
- [ ] GPU particle effects with a visual effect editor (XL)
- [x] Weather profiles, local weather regions and forecasts (M)
- [ ] Terrain in ray tracing, global illumination and baking: ray-traced shadows, reflections and DDGI are built only from mesh render items (Renderer.RayTracing.cs), and the navmesh and lightmap bakers have no terrain input, so adding the landscape would let outdoor scenes use the engine's best lighting and let AI characters walk on the ground
- [x] Full PBR terrain materials with more than four layers: terrain is limited to exactly four layers (LandscapeEditing.cs), each with one colour-plus-height image and a single roughness number, so adding normal and roughness maps and eight or more layers would bring the ground up to the quality of ordinary materials
- [x] Terrain holes for caves, tunnels and cellars: a paintable hole mask that removes ground from drawing, shadows, raycasts and the PhysX heightfield would let interiors and cave meshes open into the landscape, which the solid heightfield cannot do today
- [ ] Spreading fire that burns the world (L)

### Gameplay framework and runtime

- [x] Input actions with gamepad, touch, rebinding and rumble (M)
- [x] Audio mixer, streaming music and acoustic zones (L)
- [x] Time rewind and replay (L)
- [x] Accessibility and player settings menu (M)
- [x] Interactive GUI on objects in the world: put the game's buttons, sliders and text fields on a computer screen or door keypad and click them by looking at them
- [x] State machine and behaviour tree graphs with a live debugger (L)
- [x] Localization with wide font support (L)
- [x] Dialogue and cutscene kit with subtitles (L)
- [ ] Multiplayer sessions with replicated nodes (XL)

### Editor

- [x] Edit components on many objects, copy values and save presets (M)
- [x] Inspect and tune the running game, then keep the changes (L)
- [ ] Live agent session: MCP attached to the open editor (L)
- [ ] Review agent and Git changes in the 3D view (L)
- [x] Prefab editing mode with per-property overrides (L)
- [ ] Editor extensions in C# (L)
- [x] Clickable errors and a Problems list (M)
- [x] Camera preview and game view while editing: selecting a camera shows its live picture in a corner of the Scene view, and the App view can be opened without Play at fixed resolutions such as 16:9, ultrawide or phone portrait (today the editor draws only the camera outline, and the game view exists only during Play)
- [x] Scene view display modes: switch the viewport to wireframe, unlit, normals, roughness, lightmap density, shadow cascades or overdraw to find lighting and performance problems (the View menu has only grid, overlays, collider handles and bookmarks, and the mesh pipeline has only a fill mode)
- [x] Agent camera for captures: let render_capture take a camera position and target, a node to frame, or several angles in one call, with object names drawn on the image, so an AI agent can inspect its work from any side (today it accepts only scene, frame count and an editor flag, so the agent must move the main camera)

### Platforms, web and tooling

- [x] Phone and gamepad support in the web player (M)
- [ ] Play in browser and on phone from the editor (M)
- [ ] Self-contained builds and one-click publishing to itch.io and Steam (M)
- [ ] Crash and bug reports from shipped games (M)
- [x] Session recorder: replay any play session exactly (L)
- [ ] Profile the real game: remote connection, script timings and trace export (L)
- [ ] Extension packages: share components, editor panels and shaders between projects (XL)
- [x] Game test runner for user projects (M)
- [x] Window and display API for games: let scripts switch fullscreen, resolution, monitor and VSync, and quit the game
- [ ] VR and AR: OpenXR on desktop, WebXR in the browser (XL)

### Cross-cutting

- [ ] AI playtester: let MCP play the game, not just edit it (M)
- [x] Photo mode and in-game clip capture as a drop-in component (M)
- [ ] CC0 asset library inside the editor (M)
- [ ] Live agent co-editing with ghost preview and accept or reject (L)
- [x] Bug replay: record a play session and turn it into a test (L)
- [ ] Playable templates and interactive lessons (L)
- [ ] Hot reload during Play that keeps the game state (L)
- [ ] Procedural building kit: rules that stay editable (XL)
- [ ] Share a playable link in one click (M)

### 2D games

- [x] Orthographic lighting for the main game camera: clustered lights and sun cascades treat it as perspective today (S)
- [x] Texture import for pixel art: point filtering, no mipmaps, and no forced downsizing in web exports (M)
- [x] Atlas padding for pixel art, with the sprite atlases (S)
- [x] Neutral tone-mapping choice, so authored colours reach the screen unchanged (S)
- [x] Sprite renderer with atlases, sorting layers and batching (L)
- [x] Sprite animation with flipbook clips (M)
- [x] 2D bones for sprites (L)
- [x] Tilemaps with editor painter and auto-tiling (L)
- [x] 2D camera: pixel-perfect, follow, bounds and parallax (M)
- [x] 2D lighting with soft shadows (L)
- [ ] Optional 2D global illumination (radiance cascades) (L)
- [x] 2D physics world, with a solver of its own for desktop and browser (XL)
- [x] 2D editor workflow (L)
- [x] Orthographic soft particles (S)
- [x] 2D starter template and demo scene (M)

### Android

- [ ] Stopgap: web export on Android Chrome (M)
- [ ] Android host, first frame and lifecycle (L)
- [ ] Native libraries for android-arm64 (L)
- [ ] Packaging, scripts and files (M)
- [ ] Touch, on-screen controls and mobile input (M)
- [ ] Mobile render tier (XL)
- [ ] ASTC textures (M)
- [ ] Editor: build, sign, deploy, logcat (L)
- [x] Swapchain on Android: query composite alpha and pre-transform, no recreate loop on SUBOPTIMAL (S)
- [x] Startup limit checks with a clear message on unsupported devices (S)
- [x] Move the player's asset pack and app types into a library shared with the Android host (M)

### Project templates

- [x] Template format and "create from template" in the launcher, CLI and MCP (M)
- [x] Save the open project as a template (S)
- [x] Templates from a user folder or zip (S)
- [x] Templates from a Git URL (S)
- [x] First templates: first-person walk, third-person character, driving, web toy (L)
