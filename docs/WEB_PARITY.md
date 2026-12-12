# Web parity

Progress of porting the desktop script APIs that the web player lacks, so the same `Behaviour` code runs on desktop and in the browser without `#if`. The source list is [Desktop APIs missing in the browser](WEB.md#desktop-apis-missing-in-the-browser). An item is ticked only after it passes the full check: build with no warnings, all tests, `tools/test-web.mjs`, a fresh browser export shown working in headless Chrome, and the Sandbox showcase with zero validation errors. Each ticked item names its commit.

## Small

- [x] 1. `Light.Cookie` from a script texture. `Light.Cookie` takes any `Texture` (package image, script pixels, `DynamicTexture`) for spot cookies and area light images, and `Light.CubeCookie` a `CubeTexture`; point cube cookies are now drawn in the browser, from keys or script, on surfaces and in the fog. Limits: as on desktop, a cookie copies its texture once; cube faces are sampled per face from the 2D light image array (4 cube slots); filling a 256 px layer costs about 11 ms of CPU in the frame a light first uses it. Commit 0e4f5d3.
- [x] 2. `Material.Albedo` / `NormalMap` getters. `Material.Albedo`, `NormalMap` and `HeightMap` return a `Texture` in the browser: the script's texture, else the asset's package image (created once, owned by the material), else white for `Albedo` and null for the others. Limits: an asset map drawn by its material and by a material built from the getter uploads twice; `HeightMap` is not drawn; no per-frame cost. Commit f9b1dc9.
- [x] 3. `Canvas2D.DrawBlurredBackground`. The browser copies the post-processed picture before the Canvas2D pass and blurs it once per frame by the scene's `BackgroundBlurRadius` with the desktop's Gaussian (up to 8 px) or Dual Kawase passes; every rectangle samples it at its screen position with its opacity and clip, and a radius of 0 draws nothing, as on desktop. Limits: no ImGui pass to sit under, `Panel.BackgroundBlur` waits for the GUI port. Cost only in frames with a backdrop: 0.49 to 0.60 ms of GPU time at 1280 x 720 (RTX 3060), no measurable CPU change. Commit 4ebac02.

## Medium

- [x] 4. Crouch on the web character controller. `CharacterController.Crouch`, `TryStand`, `IsCrouching`, `Height`, `Options`, `IsDestroyed` and `Destroy` work in the browser: crouching keeps the feet in place at the desktop's default crouching height, `TryStand` fails while the space above is blocked, and a crouched capsule steps no higher than it is tall. Box overlaps are now exact on unsheared scaled nodes, so a flat ceiling blocks only what touches it. Limits: `Options` is read from the Character component, so `CrouchingHeight` is always the default (as for desktop scene characters), and the air control, coyote, jump buffer, fall speed, ground snap and push options are not used. No measurable per-frame cost. Commit 1246ef1.
- [x] 5. `SetAnimator`. `App.GetAnimator` returns the desktop's `Animator` in the browser and `App.SetAnimator`, `AnimatorSettings.Create` and `ModelInstance.Bind` work as on desktop (clip, start time, speed, loop, play); the browser now shares `Animator`, `ModelInstance`, `Skeleton` and `SkinPose` with the desktop and `WebModelPose` is gone. Limits: as on desktop, components create their animators once when the scene loads, so editing `Node.Components.Animator` at runtime no longer re-poses; the desktop has no blending or state machine to port. No measurable per-frame cost. Commit 46c81fa.
- [x] 6. Videos API. `App.Videos` (`Open`, `Remove`) and `App.GetVideo` return the desktop's `VideoService` and `VideoPlayer` in the browser, backed by `HTMLVideoElement`: play, pause, stop, seek, loop, volume, playback rate, position, duration, frame counters, errors, `EndOfStream`, `PrepareAsync` and `BindMaterial`, and `Texture` is a `VideoTexture` usable on materials and Canvas2D. One call a frame reads all players' state; the renderer copies a picture only when `requestVideoFrameCallback` reports a new one. Video components now open their players when the scene loads, as on desktop. Limits: `BindImage` waits for the GUI port, no projector videos, `UsesAudioClock` is always false, `Duration` and `Texture` arrive a frame or more after `Open`. Per-frame cost under the 0.3 ms noise of the CPU median.
- [ ] 7. Runtime `Mesh` / `MeshRenderer` (script-created geometry)
- [ ] 8. `TrailEmitter`

## Large

- [ ] 9. Decals and projectors
- [ ] 10. Toon shading, material layers (clear coat and sheen lobes), displacement
- [ ] 11. `ViewTexture` and multiple views
- [ ] 12. Graph materials and custom post-processing
- [ ] 13. Gui (the immediate-mode GUI)
- [ ] 14. PhysX dynamics, ragdoll, vehicles, soft bodies (feasibility study)
