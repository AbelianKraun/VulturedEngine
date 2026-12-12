# Web parity

Progress of porting the desktop script APIs that the web player lacks, so the same `Behaviour` code runs on desktop and in the browser without `#if`. The source list is [Desktop APIs missing in the browser](WEB.md#desktop-apis-missing-in-the-browser). An item is ticked only after it passes the full check: build with no warnings, all tests, `tools/test-web.mjs`, a fresh browser export shown working in headless Chrome, and the Sandbox showcase with zero validation errors. Each ticked item names its commit.

## Small

- [x] 1. `Light.Cookie` from a script texture. `Light.Cookie` takes any `Texture` (package image, script pixels, `DynamicTexture`) for spot cookies and area light images, and `Light.CubeCookie` a `CubeTexture`; point cube cookies are now drawn in the browser, from keys or script, on surfaces and in the fog. Limits: as on desktop, a cookie copies its texture once; cube faces are sampled per face from the 2D light image array (4 cube slots); filling a 256 px layer costs about 11 ms of CPU in the frame a light first uses it. Commit 0e4f5d3.
- [x] 2. `Material.Albedo` / `NormalMap` getters. `Material.Albedo`, `NormalMap` and `HeightMap` return a `Texture` in the browser: the script's texture, else the asset's package image (created once, owned by the material), else white for `Albedo` and null for the others. Limits: an asset map drawn by its material and by a material built from the getter uploads twice; `HeightMap` is not drawn; no per-frame cost.
- [ ] 3. `Canvas2D.DrawBlurredBackground`

## Medium

- [ ] 4. Crouch on the web character controller
- [ ] 5. `SetAnimator`
- [ ] 6. Videos API
- [ ] 7. Runtime `Mesh` / `MeshRenderer` (script-created geometry)
- [ ] 8. `TrailEmitter`

## Large

- [ ] 9. Decals and projectors
- [ ] 10. Toon shading, material layers (clear coat and sheen lobes), displacement
- [ ] 11. `ViewTexture` and multiple views
- [ ] 12. Graph materials and custom post-processing
- [ ] 13. Gui (the immediate-mode GUI)
- [ ] 14. PhysX dynamics, ragdoll, vehicles, soft bodies (feasibility study)
