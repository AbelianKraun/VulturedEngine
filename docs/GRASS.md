# Grass on terrain

| Technique | Cost and result |
| --- | --- |
| Ghost of Tsushima | Generates the blades per tile in compute and builds the blade shape with Bézier curves. The geometry keeps parallax and silhouette, at a cost that grows with the vertex count. [Eric Wohllaib, GDC 2021](https://gdcvault.com/play/1027033/) |
| Horizon Zero Dawn | Generates placement around the player from rules and terrain data. Maps let it distribute and color species without storing every instance. [Jaap van Muijden, GDC 2017](https://www.gdcvault.com/play/1024700/) |
| Shells and fins | Shells sample layers parallel to the terrain. Fins give volume to the grazing silhouette. More shells increase overdraw and need care on slopes. [Lengyel et al., I3D 2001](https://doi.org/10.1145/364338.364407) |
| Cards and billboards | A cutout card can represent several blades with two triangles. Up close, the card's plane becomes visible as the camera moves. [Kurt Pelzer, GPU Gems](https://developer.nvidia.com/gpugems/gpugems/part-i-natural-effects/chapter-7-rendering-countless-blades-waving-grass) |
| Impostor fields | A bidirectional texture function and a depth map sample a tuft from several views and light directions. They keep part of the silhouette and the light response at a distance, at the cost of memory for the samples. [Real-time Rendering of Realistic-looking Grass, Eurographics 2005](https://static.aminer.org/pdf/PDF/000/236/343/real_time_rendering_of_realistic_looking_grass.pdf) |

The dense renderer uses per-tile placement rules and three representations. Near blades are Bézier curves sampled in four sections. At medium distance, two segments approximate the curve. Far away, a view-facing card cuts out several blades. A stable random threshold per candidate spreads the LOD switch across a transition band. Cards share color and lighting with the geometric blades.

The compute shader culls tiles outside the frustum, beyond the set distance or behind the opaque depth of the current frame. The Hi-Z pyramid keeps the maximum depth and tests the tile's whole projection. In planar reflections the renderer uses distance and frustum. The GPU compacts the instances per LOD and writes the three indirect commands. Each distant card represents three blades. The counter in the UI reports the instances per LOD, read from the indirect commands when the frame ends.

The trampling grid is shared across views. Each cell accumulates the strongest bend along the path a source travels and recovers with exponential decay. Density and colors depend on maps and deterministic hashes. When the instance budget is reached, the execution order of the GPU groups decides which candidates enter the budget.

## Measurement on RTX 3060

`pwsh tools/perf.ps1 -Scene grass-field -Width 1920 -Height 1080 -Frames 600` (the `grass-field` scene is now the meadow station in the `terrain` scene) recorded 538 usable GPU samples in Release, with VSync off. The scene sent 22,187 near blades, 84,508 medium blades and 141,893 cards to the indirect draws, for 248,588 instances after compute culling.

| GPU pass | Median (ms) | p95 (ms) |
| --- | ---: | ---: |
| Trampling | 0.025 | 0.046 |
| Occluder depth | 0.226 | 0.465 |
| Hi-Z reduction | 0.052 | 0.058 |
| Generation and culling | 0.245 | 0.460 |
| Grass draw | 0.947 | 1.394 |

The sum of the medians is 1.495 ms. The median of the whole GPU frame is 3.891 ms. At 1920×1080 the last Hi-Z sample culled zero tiles. The test at 1280×720 culled two tiles from the same view. The budget supports up to 1.8 million instances per view. The measurement covers the demo configuration.
