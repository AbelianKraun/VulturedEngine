# Vultured

Vultured is a C# 3D engine you can use as a library or through its scene editor. It uses Vulkan 1.3 on desktop, with PBR rendering, PhysX, and C# scripting. Browser exports run on .NET WebAssembly and WebGPU.

![Vultured Editor showing the Night Workshop scene and its material previews](site/media/editor.webp)

[Windows x64 Setup](https://github.com/AbelianKraun/VulturedEngine/releases/download/v0.3.0/Vultured-v0.3.0-win-x64-setup.exe) · [Web demos](https://abeliankraun.github.io/VulturedEngine/#showcases) · [C# guide](docs/ENGINE.md) · [Editor guide](docs/EDITOR.md) · [MIT license](LICENSE)

## Features

**Rendering (Vulkan 1.3)**
- Clustered forward shading with PBR materials: GGX, clear coat, anisotropy, sheen, iridescence and skin subsurface scattering.
- Cascaded sun shadows and contact-hardening shadows for point, spot and area lights, rectangular area lights (LTC), light cookies, IES lamp profiles, light channels, projected decals.
- Hardware ray tracing: ray-traced shadows and reflections, and DDGI global illumination with irradiance probes.
- Physical sky and aerial perspective, volumetric clouds with moving shadows, froxel volumetric fog with shadowed light beams, image-based lighting, baked lightmaps, and reflection probes with box projection.
- GTAO ambient occlusion, screen-space reflections and god rays.
- Spectral ocean (Tessendorf FFT with JONSWAP), Gerstner waves, rivers with flow maps and planar mirrors, and an underwater view with caustics, god rays and a waterline.
- Rain, snow, puddles and wet surfaces, with shelter maps; weather profiles, local weather regions, forecasts, lightning and electric arcs.
- Chunked terrain with geomipmapping, up to 16 height-blended PBR layers, holes for caves and tunnels, sculpting in the editor and at runtime, and GPU-generated grass fields.
- Terrain edit layers that never destroy the ground below, with roads and rivers along splines.
- Footprints, tyre tracks and grooves pressed into snow, mud and sand, which stay, fill in and are saved.
- Levels of detail for meshes, made at import and chosen by size in the picture.
- Order-independent transparency for panes that cross, beside sorting by distance.
- UV tiling, scrolling and triplanar projection, parallax occlusion mapping, adaptive tessellation, toon shading, and custom shaders as assets with parameters in the inspector and live reload.
- Material instances that follow a parent, and per-object overrides that keep instanced drawing.
- Dynamic layers: up to five mask-blended layers over any mesh, painted at runtime with world-space brushes that cross UV seams, on desktop and in the browser.
- Post-processing: ACES, AgX or neutral tone mapping, automatic exposure, bloom, FXAA, depth of field, motion blur, color grading with lookup tables, and volumes that blend them by place.
- Quality tiers for players to choose, with an automatic mode that holds a frame rate.
- KTX2 and BC7 compressed textures, with a C# BC7 encoder, and point filtering for pixel art.
- Texture streaming within a memory budget for each quality tier.
- Orthographic cameras with full lighting, for 2D and isometric views.
- Lit or unlit sprites with atlases, nine-slice and tiled modes, sorting layers and batching.
- 2D lights with soft shadows from sprites, tiles and drawn outlines, normal maps, and sprites that glow.
- 2D characters made of images on a skeleton of bones, with meshes that bend, IK and animator controllers.
- Tilemaps with auto-tiling, animated tiles and joined colliders, flipbook sprite clips with Aseprite import, and a pixel-perfect 2D camera with parallax.

**Simulation and animation**
- PhysX rigid bodies with continuous collision and axis locks, several shapes per body, automatic convex decomposition, joints, queries and a character controller.
- 2D physics: rigid bodies, joints, triggers and a platformer character, which also meet tilemaps, on desktop and in the browser.
- Breakable objects cut into pieces ahead of time, which shatter where they are hit and stand while something holds them.
- Force zones (wind, gravity wells, conveyors and drag), explosions, and bodies that float and drift on water.
- Raycast vehicles with Pacejka tyres, suspension, gearbox and limited-slip differential.
- Active ragdolls that blend between physics and animation, with a wizard for imported characters, hit reactions and getting up.
- XPBD cloth and soft bodies.
- Cables and ropes that swing, collide, pull bodies and can be wound, pinned and cut.
- Spring bones for hair, tails, straps and capes, with colliders and wind.
- One wind field with gusts and local wind zones for grass, cloth, particles, cables, fog and the ocean.
- Surface types that give each material its friction, footsteps, impact sounds, effects and marks.
- Position Based Fluids liquid that pours, splashes and floats bodies, drawn as a smooth refracting surface (screen-space fluid rendering).
- CPU particle emitters with cone or flat-fan emission, velocity-stretched streaks, sprites and soft fades near surfaces.
- glTF skinning and animation with crossfades, blend spaces, masked and additive layers, events and root motion.
- Animator controllers: state machines with blend spaces, layers and parameters, edited as a graph and watched live.
- Clips shared between humanoid characters with other bones and proportions.
- Morph targets with expressions, blinking and visemes, together with skinning.
- Two-bone IK, look-at and foot placement on uneven ground.
- Characters out of view stop posing and far ones pose less often, and bone hitboxes tell which part a shot hit.
- Animation curves and easing, splines, trails and ribbons.
- Virtual cameras that follow, orbit and ride on rails, with blends and camera shake.
- Navigation mesh baking.

**Content and scripting**
- C# `Behaviour` scripts that drive every feature through `Scene` and `App`, plus an ECS.
- State machines and behaviour trees with a blackboard, edited as a graph and watched live.
- Collision and trigger callbacks, fixed and late update, timers, `await` on game time and a time scale.
- Input actions for keyboard, mouse, gamepads and touch, with runtime rebinding and on-screen controls.
- Prefabs and nodes spawned and pooled at runtime, on desktop and in the browser.
- Rewind of the last minute of a scene, ghosts and instant replays, and recordings saved as animation clips.
- Recordings of play sessions that replay exactly and turn into tests of the game.
- Save slots that keep scenes and spawned prefabs, and player settings.
- Ready-made settings menu with volumes, key and gamepad rebinding, text size, high contrast, colour filters and rows of your own.
- Window control from scripts: fullscreen, resolution, monitor, VSync and frame-rate cap.
- Localization with string tables, plural forms and fallback fonts, from Greek and Cyrillic to Chinese, Japanese, Korean, Hebrew and Arabic.
- Dialogues with choices and variables, subtitles and cutscenes, edited as a graph.
- Scene serialization, shared assets and materials, runtime meshes.
- Signed-distance-field text in the world, a 2D GUI with nine-slice panels, and FFmpeg video.
- The same GUI on objects in the world, such as a computer screen or a keypad, used by looking, pointing or touching.
- Photo mode with filters, frames and large pictures, and video clips of the game with its sound.
- Audio mixer with buses, effects, ducking and snapshots, streaming music with crossfades, acoustic zones and occlusion.

**Editor**
- Scene editor with hierarchy, inspectors for every feature, transform and collider gizmos, play mode, and exports for Windows, Linux, macOS and the web.
- 2D scene view with pixel and tile snapping, a rect tool, sorting layers, a sprite slicer and a clip timeline.
- glTF import with a report before you import, settings per model, vertex colors and material variants, Draco, meshopt, KTX2 and WebP files, and glTF export of a scene, a selection or a prefab.
- Changes to the running game that you can keep when Play stops.
- Frame debugger that steps through the passes and draw calls of a frame and shows their images.
- Physics placement: drop objects until they settle, scatter copies and snap to surfaces.
- Prefabs edited on their own, with nested prefabs, variants and overrides to apply or revert one by one.
- Script fields edited per node, components edited on several objects at once, presets, and autosave with crash recovery.
- Tile palette, audio mixer, a face panel for morph targets, live camera preview and debug views of the scene, from wireframe to overdraw.
- Problems list that opens script errors in your code editor and selects the nodes and assets at fault.
- Tests that play your game without a window, compare pictures and run in CI, and captures of a scene from any side for people and AI agents.
- Launcher with recent projects, project templates in 3D and 2D or from a Git repository, and automatic updates.

**Web**
- Browser player on .NET WebAssembly and WebGPU, with most of the desktop lighting, toon, layered and surface graph materials, parallax relief, weather, water, decals, sprites with 2D lights, sprite rigs, tilemaps, 2D physics, baked reflection probes, the settings menu, the audio mixer, particles, trails, cameras rendered into textures and post-processing.
- Fits phones: touch, gamepads, safe areas, a held orientation, a mobile preset and installable exports.
- Exported packs are split into verified parts and resume interrupted downloads.

Every technique and its source is listed in [CREDITS.md](CREDITS.md).
