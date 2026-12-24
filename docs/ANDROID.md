# Android status

Vultured does not run on Android yet. The parts of the port that need no phone are done and tested on Windows. The rest needs a device or a cross-compiled library, listed in [What the next step needs](#what-the-next-step-needs).

Until then, a [web export](WEB.md) opens in Chrome on Android. It has touch and gamepad input, but nobody has tried it on a real phone.

## Parts of the port

Done, without a device:

- [x] **Shared player library.** `Vultured.PlayerCore` holds the asset pack, the project types and the app that plays them. The desktop player is its entry point only. See [Host a game on another platform](#host-a-game-on-another-platform).
- [x] **Swapchain.** The renderer asks the surface for its alpha mode, transform and format, and keeps a suboptimal swapchain that a new one would not improve. See [Swapchain](#swapchain).
- [x] **Startup checks.** The renderer names what a GPU lacks and stops before it creates anything. See [GPU requirements](#gpu-requirements).

Not started, or done only in part:

- [ ] **0. Web export on phones.** Touch, gamepads, a pixel ratio limit and a mobile preset are in the web player. Left: play it on two or three phones.
- [ ] **1. Android host, first frame and lifecycle.** Left: a `net11.0-android` project with an activity and a Vulkan surface, pause and resume, and a new surface when Android destroys the old one (`GraphicsDevice.Surface` cannot be replaced, and nothing handles `ErrorSurfaceLostKhr`).
- [ ] **2. Native libraries for android-arm64.** Left: PhysX with the vehicle shim, OpenAL Soft and SDL. All need 16 KB memory pages for Google Play. Video can wait.
- [ ] **3. Packaging, scripts and files.** The pack and `player.json` open through `IPackageFiles`, and exports compile the project's shader assets. Left: an implementation over the APK's assets, a bundled default font, and caches in the app's private folder.
- [ ] **4. Touch and mobile input.** Touch input, on-screen sticks and buttons, and input actions work, and `ScriptedInput` drives them on the desktop. `App.Window` has the safe area. Left: touches and the safe area from Android, and the soft keyboard.
- [ ] **5. Mobile render tier.** Quality tiers and render scale exist. Left: smaller material layouts and shader variants, starting with [what a phone lacks](#what-a-phone-lacks).
- [ ] **6. ASTC textures.** Left: an encoder in the editor and the format in `CookedTexture`. Without it, BC textures are decoded to RGBA8 when they load, at 4 times the memory of BC7.
- [ ] **7. Editor: build, sign, deploy, logcat.** Left: all of it.

## What the next step needs

The next step is a spike of part 1: one activity that draws one lit scene, without physics, audio or video. It answers two questions, whether phones accept the renderer's layouts and how long a frame takes.

It needs these tools. The machine that wrote this page had all but the phone on 2026-12-24.

| Tool | Found |
|---|---|
| .NET `android` workload | 37.2.31, for SDK 11.0.100 |
| Android SDK | build tools 35, 36 and 37, `adb`, the emulator |
| Android NDK | 27.1.12297006 |
| JDK | 17.0.2 (`JAVA_HOME`) |
| Phone | None connected |

- [ ] **Decide the window host.** SDL through Silk.NET is recommended first, because the packages in use already select it on Android. It adds the SDL library to the credits.
- [ ] **Get an arm64 phone with Vulkan 1.3.** An emulator draws with the PC's GPU, so it can test the lifecycle but not the limits or the speed. Phones from two GPU vendors are better than one.

## Host a game on another platform

`src/Vultured.PlayerCore` compiles every source in `src/Vultured.Player` except `Program.cs`. A host references it and does three things:

1. Implement `IPackageFiles`, which opens `player.json` and `game.pack` by name. A stream that cannot seek works too, but the pack is then read into memory, so store it uncompressed in an APK.
2. Open the game with `new GamePackage(files)`. The desktop player passes a `PackageFolder`.
3. Call `CreateApp` with a temporary folder, a save storage and a `PlayerRun`, then `Run` on the app it returns.

These types are internal. Add the host's assembly to `InternalsVisibleTo` in `Vultured.PlayerCore.csproj` and `Vultured.csproj`.

## Swapchain

- **Alpha.** The swapchain is opaque where the surface offers it. Android offers only `INHERIT`, which leaves the choice to the window.
- **Rotation.** The renderer always draws upright and asks for the identity transform, so the display turns the picture on a rotated phone. This costs the phone's compositor some work. Turning the picture in the renderer would save that work, but every pass that reads screen positions would have to know about it. If a display cannot turn pictures, the swapchain takes the transform the surface has, and the log warns that the game may show sideways.
- **Suboptimal results.** With the identity transform, a phone held sideways reports `SUBOPTIMAL` on every frame. The renderer then compares the swapchain with what the surface would get now. It creates a new one only when the size, image count, transform or alpha differ, so once per rotation.
- **Format.** The renderer takes a BGRA8 or RGBA8 sRGB format, whichever the surface has.

## GPU requirements

The renderer checks each GPU when it starts, picks a discrete GPU among those that pass, and otherwise stops with one message:

```text
This device's graphics hardware or driver is not supported.
Phone GPU lacks:
  - format D32Sfloat: needs SampledImage, DepthStencilAttachment, SampledImageFilterLinear, has no SampledImageFilterLinear
  - maxPerStageDescriptorSamplers: needs 68, has 32
Update the graphics driver, or use another GPU.
```

In code this is an `UnsupportedGpuException`. The checks run before any script does, so scripts have no control over them. The browser player has its own check, for WebGPU's limits, and shows a page instead.

| Requirement | Needs | Used for |
|---|---|---|
| Vulkan version | 1.3 | Dynamic rendering and synchronization2, which Vulkan 1.3 always has |
| Queue | Graphics, compute and presentation in one | The whole frame |
| `VK_KHR_swapchain` | Yes | The window |
| Window image usage | Color attachment, transfer source | Drawing, and screenshots |
| `imageCubeArray` | Yes | Cookies of point lights, reflection probes |
| Format `D32Sfloat` | Depth attachment, sampled, linear filtering | Depth, and soft edges of shadow maps |
| Format `R16G16B16A16Sfloat` | Blending, linear filtering, storage image | HDR color, fog, sky and ocean |
| `maxBoundDescriptorSets` | 4 | Frame, material, custom shader, mirror |
| `maxPerStageDescriptorSamplers` | 68 | Textures of a scene pass |
| `maxPerStageDescriptorSampledImages` | 68 | Textures of a scene pass |
| `maxPerStageDescriptorStorageBuffers` | 10 | Lights, clusters, decals, layers and 2D lights |
| `maxPerStageResources` | 81 | All of the above together |
| `maxFragmentCombinedOutputResources` | 10 | Storage buffers and outputs of the mesh prepass |
| `maxPushConstantsSize` | 128 | Values of one draw |
| `maxUniformBufferRange` | 16384 | Values of one frame |
| `maxComputeWorkGroupInvocations` | 128 | The ocean's Fourier transform |

- The layouts hold 68 textures, but no shader samples more than 61 of them. A GPU that allows 61 to 67, such as the many Windows GPUs that report 64, starts with a warning.
- To try a GPU that lacks something, set `VULTURED_ALLOW_UNSUPPORTED_GPU=1`. The message becomes a warning. The driver can still fail or crash.
- Ray queries, tessellation, BC textures, anisotropic filtering, wireframe and MSAA are optional.
- Images up to 4096 pixels, 256 array layers and the other formats in use are what every Vulkan driver has, so they are not checked.

The table lives in `DeviceRequirements.cs`. Tests compare it with this page and with every built-in shader.

### What a phone lacks

The Android 15 baseline profile (`VP_ANDROID_vulkan_profile_2025`) lists what every phone that follows it has at least. A phone with only that, and a Vulkan 1.3 driver, needs these changes in the engine:

| Lacks | Has | Change |
|---|---|---|
| Samplers and sampled images in a stage | 32 and 48 | Smaller material and frame layouts for the mobile tier: 32 textures at most |
| Storage buffers and outputs in a fragment shader | 8 | Merge buffers, or leave decals and layers out of the mobile shaders |
| Linear filtering of `D32Sfloat` | No | Compare without filtering, or use `D16Unorm` shadow maps |

Most phones allow more than the baseline. In the public reports on [gpuinfo.org](https://vulkan.gpuinfo.org/displaydevicelimit.php?name=maxPerStageDescriptorSamplers&platform=android), read on 2026-12-24, 99 of about 2,250 Android reports allow fewer than 67 samplers. Those reports cover phones of every age, not only those with Vulkan 1.3. So the layouts should fit most phones as they are, and speed remains the main unknown.

### Try the checks on a PC

The Khronos profiles layer of the Vulkan SDK makes a desktop GPU report a phone's limits. Write a `vk_layer_settings.txt`:

```text
khronos_profiles.profile_emulation = true
khronos_profiles.profile_dirs = <Vulkan SDK>\Config\VK_LAYER_KHRONOS_profiles
khronos_profiles.profile_name = VP_ANDROID_vulkan_profile_2025
khronos_profiles.simulate_capabilities = SIMULATE_API_VERSION_BIT,SIMULATE_FEATURES_BIT,SIMULATE_PROPERTIES_BIT,SIMULATE_FORMATS_BIT
khronos_profiles.emulate_portability = false
```

```powershell
$env:VK_LAYER_SETTINGS_PATH = '<folder of the file>'
$env:VK_INSTANCE_LAYERS = 'VK_LAYER_KHRONOS_profiles'
dotnet run --project samples/Sandbox -- --scene showcase --frames 30
```

The profile is for Vulkan 1.1, so the message also names the version.
