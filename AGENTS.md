# Project rules

Read the "Conventions" section of [docs/ENGINE.md](docs/ENGINE.md) before you start: it applies to every change.

- **Every feature can be driven from script.** A `Behaviour` must be able to create, read, modify and remove it at runtime through `Scene` or `App` (`AppServices`), without going through `Application` or `Renderer`. Per-scene settings live in `Scene` (serialized and editable in the editor). Every new feature has an example `Behaviour` script and a test that changes its state from script and checks the effect.
- Every feature has a station in a demo scene in `samples/Sandbox/Scenes`: add it to the scene of its group (materials, surfaces, lighting, reflections, post, atmosphere, weather, water, terrain, physics, actors, vehicles, animation, ui, scripting) and create a new scene only if it does not fit. The scene is registered in `SceneRegistry` and included in `tools/render-test.ps1` with its reference image. Scene text, descriptions and logs are in English.
- Every feature's settings also appear in the editor (`src/Vultured.Editor`), following the existing inspectors.
- Changelog: every change visible to engine users goes in `CHANGELOG.md` under **Unreleased**. Before you create a tag, rename that section to the version and date: the `release` job publishes it as the release notes (`tools/release-notes.sh`) and stops if it is missing.
- Licences and credits: every dependency or native binary goes in CREDITS.md and in the notes of `tools/update-notices.ps1`; techniques taken from articles go in "Techniques and references".
- Documentation is in English.
- Verify before you finish: `dotnet build Vultured.slnx` with no warnings, `dotnet test Vultured.slnx` all green, and the scene for 300 frames with "validation errors: 0".
