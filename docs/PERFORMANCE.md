# Performance

Where a frame's time goes, measured with `tools/perf.ps1`. The script builds the Sandbox, runs it without vsync and prints the median and 95th percentile of every GPU pass and every CPU phase. The first 60 frames are not counted. By default it runs `showcase`, `lighting`, `terrain`, `animation` and `weather`. Use `-Scene animation` to measure only the scene with toon outlines. The historical measurements further down use the scene names of the time, before the scenes were merged.

```powershell
tools/perf.ps1                          # Release, 3000 frames per scene
tools/perf.ps1 -Configuration Debug     # with the validation layers
tools/perf.ps1 -Markdown                # tables for this file
```

The same numbers, as a moving average, are in the "Vultured" window under "Timings (ms)", and the Sandbox writes them on exit (`timing:` lines).

## How it is measured

- **GPU**: timestamp queries (`GpuProfiler`) around every pass, read when the frame's slot comes back into use, after the wait on its fence, so the read never blocks. `Frame` runs from the first to the last command of the command buffer; `Sum of passes` is the sum of the passes. The difference is the cost of the barriers between one pass and the next.
- **CPU**: `Stopwatch` around the phases of `Application.Run` and `Renderer.DrawFrame`. `Frame (wall)` is the time between the start of two frames, that is the inverse of the FPS. `Wait for GPU` is the wait on the fence of the frame from two frames earlier. If it is large, the GPU is the limit.
- The timestamps use the `ALL_COMMANDS` stage: each one waits for the previous commands to finish, but does not stop the following ones from starting. At the boundary between two passes some time can land on the earlier pass (see the clouds below). The reliable cost of a pass is the difference in the GPU `Frame` with the pass on and off.

## Measurement after the integration

The measurement after the seven merges, on 6 December 2026, uses `pwsh tools/perf.ps1 -Markdown` in Release on an NVIDIA GeForce RTX 3060 and an Intel Core i5-13600KF, with .NET SDK 11.0.100. The present mode was `PresentModeImmediateKhr`, with vsync off. All five scenes completed 3000 frames with exit code 0. The table lists the median and p95 in milliseconds for one run per scene. The script discards the first 60 frames and collects 2938 GPU samples for the passes that run every frame.

| Entry | `showcase` | `lights` | `terrain` | `toon` | `weather` |
|---|---:|---:|---:|---:|---:|
| CPU Frame (wall) | 0.873 / 2.140 | 1.147 / 2.850 | 3.515 / 5.074 | 1.801 / 3.295 | 1.662 / 3.891 |
| CPU Wait for GPU | 0.231 / 0.997 | 0.233 / 1.173 | 1.605 / 3.016 | 0.627 / 1.761 | 0.552 / 1.597 |
| CPU Uniforms, light clusters | 0.093 / 0.264 | 0.142 / 0.646 | 0.060 / 0.132 | 0.106 / 0.306 | 0.060 / 0.197 |
| CPU Terrain prepare | 0.001 / 0.002 | 0.001 / 0.002 | 0.290 / 0.451 | 0.003 / 0.015 | 0.003 / 0.016 |
| GPU Frame | 0.726 / 1.740 | 0.850 / 1.727 | 3.494 / 4.618 | 1.789 / 2.688 | 1.418 / 2.566 |
| GPU Opaque | 0.290 / 0.951 | 0.413 / 1.094 | 0.005 / 0.005 | 0.260 / 0.904 | 0.157 / 0.402 |
| GPU Terrain |  |  | 0.735 / 1.551 | 0.402 / 1.092 | 0.396 / 1.029 |
| GPU Grass |  |  | 0.371 / 1.044 | 0.000 / 0.000 | 0.000 / 0.000 |
| GPU Vegetation |  |  | 0.253 / 0.882 | 0.000 / 0.000 | 0.000 / 0.000 |
| GPU Cloud march | 0.102 / 0.138 | 0.098 / 0.104 | 0.148 / 0.161 |  | 0.171 / 0.183 |
| GPU Cloud temporal | 0.013 / 0.018 | 0.012 / 0.215 | 0.016 / 0.602 |  | 0.014 / 0.642 |
| GPU Sky composite | 0.011 / 0.015 | 0.011 / 0.015 | 0.017 / 0.025 | 0.008 / 0.010 | 0.026 / 0.036 |
| GPU Fog scattering |  |  |  | 0.179 / 0.691 | 0.129 / 0.144 |
| GPU Fog integration |  |  |  | 0.028 / 0.044 | 0.028 / 0.043 |
| GPU Screen surface prepass |  |  |  | 0.074 / 0.083 |  |
| GPU Inverted hull outlines |  |  |  | 0.004 / 0.361 |  |
| GPU Screen outlines |  |  |  | 0.050 / 0.056 |  |
| GPU Weather occlusion |  |  |  |  | 0.023 / 0.027 |
| GPU Precipitation and electric arcs |  |  |  |  | 0.019 / 0.022 |
| GPU Bloom | 0.095 / 0.322 | 0.097 / 0.100 | 0.097 / 0.112 | 0.095 / 0.324 | 0.095 / 0.096 |

The median of `Frame (wall)` exceeds that of `GPU Frame` in every scene. The median of `Wait for GPU` ranges from 0.231 ms in `showcase` to 1.605 ms in `terrain`. In `toon` both inverted hull and Sobel were active. In `weather` fog, precipitation and arcs were active.

## Sandbox after the editor merges

`pwsh tools/perf.ps1 -Markdown` completed 3000 frames per scene in Release on an RTX 3060 with .NET SDK 11.0.100. The five runs use `PresentModeImmediateKhr` and a resolution of 1280×720. The values are in milliseconds, as median and p95.

| Scene | CPU frame, median / p95 | GPU frame, median / p95 |
|---|---:|---:|
| `showcase` | 0.721 / 0.985 | 0.699 / 0.955 |
| `lights` | 0.830 / 1.405 | 0.804 / 1.058 |
| `terrain` | 2.493 / 3.413 | 2.446 / 2.992 |
| `toon` | 1.365 / 1.790 | 1.347 / 1.726 |
| `weather` | 1.364 / 2.020 | 1.346 / 1.702 |

## Scene and App side by side

Use the sample project created by `init` and start the editor with `--play-on-start --frames 300 --validation`. The runs alternate between the three builds. They use the same scene, 1440×880, MSAA 4× and `PresentModeFifoKhr`. Each run completes 300 frames of Play with zero Vulkan errors and keeps 238 GPU samples after warm-up.

| Editor build | Runs | Median of `Views` (ms) | Minimum and maximum of the medians (ms) |
|---|---:|---:|---:|
| `edlayout` only, Debug | 5 | 0.534 | 0.531–0.592 |
| Final integration, Debug | 5 | 0.543 | 0.538–0.659 |
| Final integration, Release | 5 | 0.620 | 0.514–0.638 |

The historical value of 64.6 ms in Debug did not reproduce on the `edlayout` commit. The 1.06 ms reported by `edcomponents` comes from a separate measurement. The `Views` GPU phase is bounded by timestamps in the same command buffer, and ImGui composition has its own entry. `Wait for GPU` measures a wait on the CPU thread. In typical Debug runs the full frame takes about 6 ms with FIFO presentation.

`ViewTexture.Resize` reuses the target when the size stays the same. The renderer reuses the view's depth and post-processing when the extent stays the same. The two-view Debug run counted 152–153 total GPU allocations over 300 frames on `edlayout`, including the startup ones. The historical value still has no proven cause.

## Ray tracing and DDGI

```powershell
pwsh tools/perf.ps1 -Scene raytracing -Frames 3000 -Markdown
```

Two Release measurements from 6 December 2026 on an NVIDIA GeForce RTX 3060, at 1280×720 with MSAA 4× and `PresentModeImmediateKhr` (vsync off). The camera was still and the two objects were animated. RT shadows from the sun and the point light, RT reflections with SSR fallback and 196 DDGI probes with 64 rays per probe were active. Each run completed 3000 frames with exit code 0.

| GPU pass | Run 1, median / p95 (ms) | Run 2, median / p95 (ms) |
|---|---:|---:|
| BLAS build (startup) | 0.018 / 0.292 | 0.017 / 0.297 |
| BLAS compaction (startup) | 0.029 / 0.029 | 0.029 / 0.029 |
| BLAS refit | 0.018 / 0.021 | 0.012 / 0.022 |
| TLAS build | 0.050 / 0.056 | 0.051 / 0.057 |
| Depth and normals prepass | 0.045 / 0.051 | 0.045 / 0.050 |
| RT shadow rays | 0.250 / 1.514 | 0.246 / 1.514 |
| RT shadow filter | 0.185 / 1.453 | 0.181 / 1.442 |
| RT reflection tracing and shading | 0.168 / 1.427 | 0.168 / 1.431 |
| DDGI probe tracing and update | 0.037 / 0.046 | 0.030 / 0.043 |
| Opaque surface lighting | 0.507 / 1.824 | 0.525 / 1.839 |
| GPU frame | 3.189 / 4.534 | 3.217 / 4.573 |

The startup BLAS rows have two build samples and one compaction sample per run, respectively. The steady-state phases exclude the first 60 samples, and the GPU frame has 2938 samples per run. Probe sampling and the composition of shadows and reflections fall under the opaque surface row. The CPU frame medians in the two runs are 3.375 and 3.473 ms, with 2.703 and 2.671 ms spent waiting for the GPU. The p95 values of shadows and reflections repeated in both runs.

The Debug scene also completed 300 frames with the validation layers and zero errors. The `skinning` and `cloth` scenes, started with `--rt-geometry`, exercised BLAS refit with the same result.

## Water frame rate

The Release comparison alternates five 600-frame runs per scene and present mode. The script discards the first 60 frames. Every run completed the requested frames with exit code 0. The table lists the median of the medians and the minimum and maximum across runs, in milliseconds. The estimated FPS is the reciprocal of the frame time.

| Scene | Present mode | CPU frame (ms) | GPU frame (ms) | Water, opaque inputs (ms) | Estimated FPS |
|---|---|---:|---:|---:|---:|
| `water` | FIFO | 6.064 (3.835–9.768) | 1.086 (0.775–1.159) | 0.329 (0.234–0.353) | 165 |
| `water` | Immediate | 0.685 (0.651–0.823) | 0.673 (0.640–0.692) | 0.199 (0.197–0.210) | 1460 |
| `showcase` | FIFO | 6.053 (3.986–8.389) | 0.892 (0.786–1.609) |  | 165 |
| `showcase` | Immediate | 0.754 (0.691–0.779) | 0.687 (0.679–0.714) |  | 1326 |

With FIFO the median of `water` is close to 165 FPS, like `showcase`. With Immediate both scenes exceed 1000 FPS and the median GPU time of `water` stays under 1 ms. The extra time with FIFO comes from waiting on presentation. The earlier value of 60 FPS did not reproduce.

## Machine and conditions for the historical measurements

- 5 December 2026, Windows 11 Pro 10.0.26300
- NVIDIA GeForce RTX 3060, driver 32.0.16.2140; Intel Core i5-13600KF; 40 GB of RAM
- .NET SDK 11.0.100
- 1280x720 window (system DPI 96, so a 1280x720 framebuffer), MSAA 4x, default Sandbox camera and animations
- Release: validation layers off (the Sandbox turns them on only under `#if DEBUG`). Debug: validation layers on, unoptimized .NET code
- 3000 frames per scene (2940 counted). Release repeated 3 times: the GPU `Frame` varies by less than 0.04 ms between runs.

## Historical results (median, ms)

| Entry | Default Release | Default Debug | Terrain Release | Terrain Debug |
|---|---:|---:|---:|---:|
| **CPU Frame (wall)** | **2.41** | **3.72** | **5.05** | **5.05** |
| CPU Wait for GPU | 1.73 | 0.04 | 4.52 | 3.16 |
| CPU Update, UI | 0.04 | 0.08 | 0.04 | 0.04 |
| CPU Uniforms, light clusters | 0.29 | 2.32 | 0.01 | 0.04 |
| CPU Cull, batch, particles | 0.03 | 0.08 | 0.00 | 0.00 |
| CPU Terrain prepare | 0.00 | 0.00 | 0.10 | 0.72 |
| CPU Record commands | 0.10 | 0.89 | 0.14 | 0.80 |
| CPU Submit + Present | 0.12 | 0.20 | 0.19 | 0.20 |
| **GPU Frame** | **2.25** | **2.23** | **4.99** | **5.01** |
| GPU Shadow 0 / 1 / 2 / 3 | 0.04 / 0.02 / 0.01 / 0.01 | same | 0.14 / 0.21 / 0.23 / 0.18 | same |
| GPU Opaque | 0.44 | 0.43 | 0.01 | 0.01 |
| GPU Terrain | | | 0.52 | 0.54 |
| GPU Grass | | | 0.24 | 0.24 |
| GPU Vegetation | | | 0.41 | 0.41 |
| GPU Sky, clouds | 1.12 | 1.11 | 2.53 | 2.50 |
| GPU Transparent | 0.38 | 0.38 | 0 | 0 |
| GPU Flames | 0.04 | 0.04 | 0 | 0 |
| GPU Particles, MSAA resolve | 0.06 | 0.06 | 0.04 | 0.04 |
| GPU Bloom | 0.10 | 0.10 | 0.10 | 0.10 |
| GPU Tone map | 0.02 | 0.02 | 0.02 | 0.02 |
| GPU Canvas 2D + ImGui | 0.00 | 0.00 | 0.00 | 0.00 |
| GPU Sum of passes | 2.25 | 2.22 | 4.99 | 5.00 |

IBL is 0 at the median because it regenerates only occasionally. God rays and lens flare do not appear because with the default camera the sun is off screen and those passes are skipped. The p95 values are in the script output.

## What limits each scene

- **Default, Release: GPU** (~415 FPS). The frame takes 2.41 ms, the GPU 2.25 ms, and the CPU spends 1.73 ms waiting for it. The actual CPU work is about 0.7 ms.
- **Default, Debug: CPU** (~270 FPS). The GPU works as in Release (2.23 ms) but the CPU almost never waits (0.04 ms). The cost lies in assigning the 104 lights to clusters (2.32 ms against 0.29 in Release, from unoptimized code) and in command recording (0.89 ms against 0.10, because the validation layers check every call).
- **Terrain, Release and Debug: GPU** (~200 FPS). The frame takes as long as the GPU `Frame` (5.05 against 4.99 ms). In Debug the CPU cost rises (terrain preparation 0.72 ms, recording 0.80 ms) but stays below the GPU.

## Clouds before the optimization

In the historical measurements the clouds were the most expensive pass in both scenes. The run with `CloudCoverage = 0` used 1500 frames in Release. The "with clouds" column gives the median of the three runs above.

| | GPU Frame with clouds | without | difference | Sky without clouds |
|---|---:|---:|---:|---:|
| Default | 2.25 | 1.11 | 1.14 | 0.01 |
| Terrain | 4.99 | 1.84 | 3.15 | 0.01 |

On the terrain the clouds therefore cost about 63% of the GPU frame. The difference exceeds the drop in `Sky, clouds` (2.51 ms) because `Vegetation` also falls from 0.41 to 0.12 ms, even though it does not read the clouds. The sky starts while the vegetation finishes and stretches its tail (see "How it is measured"; a hypothesis, not proven with a barrier).

The old `clouds.glsl` took 24 steps per sky pixel at full resolution, each with up to five octaves of value noise and four samples toward the sun at three octaves.

## Clouds at a quarter of the pixels

The march runs at 640×360 with a 1280×720 framebuffer. It writes radiance and transmittance to RGBA16F and a representative distance to R32F. The temporal pass reprojects using the previous frame's matrix and the wind offset, discards incompatible samples and clamps colors to the current neighborhood. Compositing uses the opaque depth to rebuild the sky along silhouettes, MSAA included.

The 3D Perlin-Worley (128³) and Worley (32³) textures are generated on the CPU at startup and reused for the lifetime of the process. The march doubles its step in empty space, stops when transmittance drops below 0.02 and uses two samples in a cone toward the sun. The IBL cubemap uses the same textures and 16 steps, with a fixed spatial offset for its six faces.

At 1280×720 the cloud targets take 7.03 MiB of data, plus 2.03 MiB for the two R8 volumes on the GPU, not counting Vulkan alignment.

The comparison uses `pwsh tools/perf.ps1 -Markdown` in Release, on an RTX 3060, at 1280×720 with MSAA 4× and without vsync. Both versions use the same PhysX DLL and the same scenes. The script excludes the first 60 of the 3000 frames per scene. The cost of the updated sky is the sum of the medians of `Cloud march`, `Cloud temporal` and `Sky composite`. Texture generation at startup is outside the measurement.

Three pairs of alternating runs. Each cell gives the median of the three medians and, where available, the median of the three p95 values, in milliseconds.

| GPU pass | Default before | Default after | Terrain before | Terrain after |
|---|---:|---:|---:|---:|
| Frame | 3.547 / 4.188 | 2.849 / 3.353 | 4.915 / 5.654 | 2.296 / 2.709 |
| Opaque | 1.754 / 2.143 | 1.755 / 2.087 | 0.005 / 0.005 | 0.004 / 0.005 |
| Vegetation | | | 0.389 / 0.462 | 0.215 / 0.223 |
| Sky, clouds | 0.892 / 1.155 | | 2.585 / 3.077 | |
| Cloud march | | 0.102 / 0.109 | | 0.134 / 0.151 |
| Cloud temporal | | 0.012 / 0.013 | | 0.016 / 0.017 |
| Sky composite | | 0.012 / 0.025 | | 0.017 / 0.018 |
| **Total sky and clouds** | **0.892** | **0.126** | **2.585** | **0.167** |
| IBL | 0.000 / 0.000 | 0.000 / 0.000 | 0.000 / 0.000 | 0.000 / 0.000 |

Sky and cloud time drops by **7.1×** in the default scene and by **15.5×** on the terrain. Across the three runs the total ranges from 0.890 to 0.893 ms before and from 0.126 to 0.127 ms after in the default scene, and from 2.558 to 2.591 ms before and from 0.163 to 0.168 ms after on the terrain. The overlap between passes described above may explain part of the drop in `Vegetation`. The `Frame` time also includes the transitions added to read depth. IBL cubemap updates are sporadic and their cost falls outside the median and p95.

## Spot and area light shadows

The soft shadow station of the `lighting` scene (key **V** six times): one spot and one area light with 1024-texel maps, both lighting most of the picture. Release, RTX 3060, 1280×720, MSAA 4×, no vsync, six interleaved runs of 4000 frames. Each cell is the median of the six medians, in milliseconds. Other programs used the GPU during the runs.

| GPU | Shadows off | Softness 0 | Low | Medium | High |
|---|---:|---:|---:|---:|---:|
| Opaque | 0.667 | 1.337 | 1.782 | 2.563 | 3.913 |
| Frame | 1.314 | 2.322 | 2.646 | 3.373 | 4.728 |

The cost is the sampling in the `Opaque` pass and grows with the pixels a shadowed light reaches. `Spot and area shadows`, the pass that draws the maps, takes 0.000 ms while nothing moves, because the maps are kept. The cost of redrawing a map was not measured. The atlas takes 32 MB, and 64 MB when many large maps are in use; the six-face point shadow maps it replaces took 24 MB.

## Animated characters

500 mannequins of 12 bones that walk, in rows from 3 to 170 m from the camera, on the CPU alone: one call of `SceneRuntime.Update` without a window, on an Intel Core i5-13600KF in Release, 24 December 2026. The time is the thread's own processor cycles at 3.45 GHz, so that other programs on the machine count less. Each number is the best of 30 blocks of 30 frames over two to eight runs. Between runs the best varied by up to 40 %, so read small differences as none. About 2 ms of each number is the rest of the frame, with 500 characters that nothing animates.

The second row gives each character two layers, a look-at, a two-bone IK and a chain of spring bones.

| ms per frame | Out of view, before culling | Out of view | In view, before culling | In view | In view, with update rates | In view, rates and `HoldPose` |
|---|---:|---:|---:|---:|---:|---:|
| One clip | 4.3 | 2.6 | 3.6 | 3.2 | 3.7 | 3.3 |
| Layers, constraints, springs | 10.3 | 3.3 | 8.4 | 8.9 | 6.0 | 5.0 |

The rates were 20 poses a second from 20 m and 8 from 60 m, which leaves 111 poses in a frame and 468 characters at a lower rate. Blending two poses costs about as much as sampling one clip, so update rates save time only for characters with more to do than that. Culling helps both.

## Other observations

- `Transparent` costs 0.38 ms for two panes of glass, almost as much as all the opaque geometry (0.44 ms). Hypothesis: they cover many pixels near the camera, and every pixel runs full shading (100+ clustered lights, IBL) with blending on MSAA 4x. Not verified.
- `Particles, MSAA resolve` has a p95 of about 0.43 ms even on the terrain, where there are zero particles. The spike comes from the end of rendering (MSAA resolve) about one frame in 20. Cause not investigated.
- `Uniforms, light clusters` in Release has a p95 of 1.4 ms in two runs out of three (0.35 in the third). Hypothesis: JIT code not yet optimized (tiered compilation) in the first few seconds. Not verified.

## What is not measured

- Only one resolution (1280x720) and one camera per scene. On the terrain the camera moves, so shadows and terrain vary from frame to frame (p95 up to 0.6 and 0.9 ms).
- GPU clock frequencies are not locked. Without vsync the card stays in boost; with vsync per-pass times can be longer.
- No comparison with an external profiler (Nsight, RenderDoc).
