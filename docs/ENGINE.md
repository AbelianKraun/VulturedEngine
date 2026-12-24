# Use Vultured from C#

## Run the Sandbox

Install the .NET 11 SDK and a Vulkan 1.3 graphics driver. [GPU requirements](ANDROID.md#gpu-requirements) lists what the renderer needs. On Windows, prepare the pinned FFmpeg dependency before building from source. For Linux and macOS native dependencies, see the [native target setup](EDITOR.md#prepare-the-targets-native-libraries).

From the repository root, run these commands on Windows.

```powershell
pwsh tools/fetch-ffmpeg.ps1
dotnet run --project samples/Sandbox
```

Use `WASD` to move, `Space` and `Ctrl` to move up and down, and `Shift` to move faster. Hold the right mouse button to look around. Press `Esc` to exit. Choose a scene in the Sandbox window or pass a name after `--scene`.

## Add the library to a project

Add a project reference to [`src/Vultured/Vultured.csproj`](../src/Vultured/Vultured.csproj) from your .NET 11 project. If you have a project under `MyGame/`, run this command from the repository root.

```powershell
dotnet add MyGame/MyGame.csproj reference src/Vultured/Vultured.csproj
```

Derive your game from `Application` and override `OnLoad` and `OnUpdate`. `Application` owns the window, graphics device, renderer, and scene. For a runnable example, see the [Sandbox entry point](../samples/Sandbox/Program.cs). For feature examples, see the [Sandbox scenes](../samples/Sandbox/Scenes). The `scripting` and `entities` scenes show how `Behaviour` scripts create and control a scene.

## Conventions

- Use a right-handed coordinate system with Y up. A camera at rest looks along −Z. Front-face vertices wind counterclockwise.
- Use `System.Numerics.Matrix4x4` with row vectors. Transform a point with `model * view * projection`.
- Use linear space for color and lighting calculations. Color textures use sRGB, and the GPU handles conversion.
- The code that creates a GPU resource owns it. Call `Dispose` after the renderer finishes using the resource. `Material` also returns its descriptor set. `Application.Own` disposes of registered resources on shutdown.
- Lights and cameras are nodes. A light uses its node transform for position and direction and emits along local −Z. The light component stores color, intensity, range, angles, shadows, and cookies. Its emitted light is `Color × Intensity`. [Light channels and IES profiles](LIGHT_CHANNELS.md) choose what it lights and the shape of its light.
- Every feature must be scriptable. A `Behaviour` must be able to create, read, modify, and remove it at runtime through `Scene` or `App` (`AppServices`), without calling `Application` or `Renderer`. Include an example behaviour and a test that verifies the engine applies a state change from the script.

## Verify engine changes

```powershell
dotnet build Vultured.slnx -warnaserror
dotnet test Vultured.slnx
dotnet run --project samples/Sandbox -- --scene showcase --frames 300 --validation
```

The Sandbox should report `validation errors: 0`. Install the optional [Vulkan SDK](https://vulkan.lunarg.com/sdk/home) to use the validation layers. Build [the native PhysX library](../tools/build-physx.ps1) before running physics tests on Windows.

On Windows, `pwsh tools/render-test.ps1 -Scene showcase` compares a deterministic swapchain capture with its [reference image](../tests/render-references). The defaults are 8 levels per RGB channel, at most 0.2% differing pixels, and PSNR of at least 35 dB. Run `pwsh tools/render-test.ps1 -Update -Scene showcase` to regenerate a reference after an intentional rendering change. Review the image before committing it.

Without `-Scene` it runs every test. One Sandbox plays them all, one after another, from a list that the script writes (`--batch <file>`), and each test starts with the clock, input, settings and GUI of a new process. A test that fails there runs again in a process of its own:

- If it passes alone, something of the tests before it stayed behind. The report lists it under `STATE LEAK` with the test that ran before it, and the run fails. Fix what the engine or the scene keeps; a game that changes scenes meets the same bug. The cause can be older than the test before, so shorten the list with `-Scene a,b,c`, which runs in the order you give.
- If it fails alone too, the picture or the log of that test is wrong.

The output folder (`-OutDir`) has the picture and the log of each test, the ones of a leak as `<name>.batch.png` and `<name>.batch.log`, and the times of each test in `batch-results.jsonl`. `-Separate` starts a Sandbox for every test, as `-Update` always does. A test that cannot share a process goes in the script's `$isolated` table with its reason; there are none now.

See the [renderer performance guide](PERFORMANCE.md) for profiling and the [previous engine reference](https://github.com/AbelianKraun/VulturedEngine/blob/3715706/README.md#scripting) for detailed subsystem and scripting notes.
