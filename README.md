# Vultured

Vultured is a C# 3D engine with a scene editor, a Vulkan 1.3 desktop renderer, and a separate WebGPU player for browser exports.

![The Vultured Editor showing the 3D Vultured logo scene in the viewport](docs/images/editor-logo.png)

[Website](https://abeliankraun.github.io/VulturedEngine/) · [Live WebGPU demos](https://abeliankraun.github.io/VulturedEngine/#showcases)

- The desktop renderer supports PBR materials, shadows, terrain, water, and volumetric effects. PhysX provides rigid-body simulation.
- Use C# `Behaviour` scripts to control scenes and components. Create scenes in the editor or automate editing and export through the CLI and MCP.
- Export supported scenes to a static site with .NET WebAssembly and WebGPU. The desktop and web renderers have different capabilities. See the [web player guide](docs/WEB.md#api-e-limiti-del-player).

## Use as a C# library

Add a project reference to [`src/Vultured/Vultured.csproj`](src/Vultured/Vultured.csproj) from your .NET 11 project. Use the [C# engine guide](docs/ENGINE.md) to set up a source checkout and run the Sandbox.

## Use the Editor

Run the [Windows x64 Setup](https://github.com/AbelianKraun/VulturedEngine/releases/download/v0.1.2/Vultured-v0.1.2-win-x64-setup.exe) or extract the [portable ZIP](https://github.com/AbelianKraun/VulturedEngine/releases/download/v0.1.2/Vultured-v0.1.2-win-x64.zip). Launch Vultured Editor and create a project from a template or open an existing project folder. Follow the [Editor guide](docs/EDITOR.md#apri-un-progetto) to build your first scene.

<a id="convenzioni"></a>

## Conventions

See the [engine conventions](docs/ENGINE.md#conventions) for coordinates, resource ownership, and scripting rules.

Vultured uses the [MIT license](LICENSE). See the [third-party notices](THIRD_PARTY_NOTICES.md) and [credits](CREDITS.md).
