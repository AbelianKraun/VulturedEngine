# Project rules

Read the "Conventions" section of [docs/ENGINE.md](docs/ENGINE.md) before you start: it applies to every change.

- **Every feature can be driven from script.** A `Behaviour` must be able to create, read, modify and remove it at runtime through `Scene` or `App` (`AppServices`), without going through `Application` or `Renderer`. Per-scene settings live in `Scene` (serialized and editable in the editor). Every new feature has an example `Behaviour` script and a test that changes its state from script and checks the effect.
- Every feature has a station in a demo scene in `samples/Sandbox/Scenes`: add it to the scene of its group (materials, surfaces, lighting, reflections, post, atmosphere, weather, water, terrain, physics, actors, vehicles, animation, ui, scripting) and create a new scene only if it does not fit. The scene is registered in `SceneRegistry` and included in `tools/render-test.ps1` with its reference image. Scene text, descriptions and logs are in English.
- Every feature's settings also appear in the editor (`src/Vultured.Editor`), following the existing inspectors.
- Changelog: every change visible to engine users goes in `CHANGELOG.md` under **Unreleased**. Before you create a tag, rename that section to the version and date: the `release` job publishes it as the release notes (`tools/release-notes.sh`) and stops if it is missing.
- Licences and credits: every dependency or native binary goes in CREDITS.md and in the notes of `tools/update-notices.ps1`; techniques taken from articles go in "Techniques and references".
- Documentation is in English.
- Verify before you finish: `dotnet build Vultured.slnx` with no warnings, `dotnet test Vultured.slnx` all green, and the scene for 300 frames with "validation errors: 0".

## Announcing a feature or demo

When the user asks to update the sites and social accounts for a new feature or demo, do all three steps in this order and report the links at the end.

1. **itch.io.** If the work includes a playable demo, publish it on the `abeliankraun.itch.io` account, or upload a new build to its existing page when the demo was improved. Export the web build and upload a zip with `index.html` at the root and without the `.br` and `.gz` files ([docs/WEB.md](docs/WEB.md)). Open the published page and check that the demo loads and plays.
2. **GitHub Pages.** Update `site/` (feature text, media, the demo's card and its itch.io link, download links for a new release), push master, then run the manual `Vultured Pages` workflow (`gh workflow run vultured-pages.yml --ref master`). When it finishes, check on the live site that the new content is there and that every changed link answers.
3. **X.** Post from the **Vultured Engine (@vulturedengine)** profile, never from a personal account, driving the user's browser with Claude in Chrome. Check which account is active before posting. The post says what is new in one or two sentences, attaches a screenshot or short clip of the feature, and links the demo or the site. Update the profile's bio or pinned post when the announcement replaces what they say.

Never type a password: if a site asks for a sign-in, ask the user to sign in and continue afterwards.
