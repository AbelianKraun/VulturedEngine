# Create and publish a game with Vultured Editor

## Open a project

From the repository root, run:

```powershell
dotnet run --project src/Vultured.Editor
```

With no arguments, Vultured Editor shows the launcher. The project editor always opens maximized, with its title bar; the width and height of the project window become its size when you restore it down. An automated run with `--frames` or `--size` uses the requested size instead, so captures stay the same on every monitor.
- Press **Ctrl+F** to search recent projects by name or folder. Click a row to open it, or press **Enter** when the search has one result. A missing folder is marked in red. The **X** removes the entry from the list and leaves its files on disk.
- **Open folder** accepts a project directory or a `.vulturedproj` path, including a quoted path copied from a file manager. If the file cannot be opened, the launcher shows the error and keeps the form available. **New project** asks for a template, a name and a destination.
- **Templates:** each card shows a preview, a description, whether the project runs in the web player, and tags. See [Project templates](#project-templates).
- **Suggested folder:** the one next to the last opened project, or Documents.
- **First run:** with no recent projects, the launcher opens **New project** right away.
- **Updates:** in the portable ZIP and in the Setup installation, the launcher checks GitHub Releases at startup and shows the result in the status bar at the bottom only when a newer stable version exists. The download shows a bar with MB, speed and time remaining; **Cancel** stops it and leaves the current editor as it is. In the portable ZIP, **Install and open** extracts the new version next to the current one and opens it. With Setup, **Install** verifies the new Setup, starts it and closes Vultured; the Setup waits for the editor to close and, when it finishes, offers to reopen it. The update icon repeats the check by hand.

The list of recent projects is saved in the user profile.

To choose the folder of a new project, build the editor and use the executable:

```powershell
dotnet build src/Vultured.Editor
$editor = ".\src\Vultured.Editor\bin\Debug\net11.0\Vultured.Editor.exe"
$project = ".\artifacts\MyGame"
& $editor init $project "My game" --template first-person-walk
& $editor edit $project Main
```

Without `--template`, `init` uses `starter-3d`. The project contains a JSON file `<name>.vulturedproj`, the `Scenes/` folder for scenes, `Assets/` for assets and C# sources, and `Tests/` for [tests of the game](TESTING.md). A new project, created with `init` or from the launcher, has its template's scripts in `Assets/Scripts/`. As in Unity, a script can live in any folder under `Assets/`, even next to the model and materials it uses, for example `Assets/Enemies/Zombie/Zombie.cs`. A `.cs` file outside `Assets/` is not part of the game.

Scenes use format version 4: a node's mesh, material and ray tracing mask live in the `meshRenderer` component, and lights and cameras are nodes with the `pointLight`, `spotLight`, `areaLight`, `directionalLight` and `camera` components. The editor does not open scenes in version 1 or 2. To convert a version 1 scene, run `dotnet run tools/migrate-mesh-renderer.cs -- <project folder>` from the engine folder; it updates prefabs too. Then, to go from version 2 to 3, run `dotnet run tools/migrate-entities.cs -- <project folder>`: the scene camera becomes the "Main Camera" node, the sun the "Sun" node, and the light lists the nodes "Point light 1", "Spot light 1", "Area light 1" and so on, with the same rendering. Prefabs do not change. Finally, to go from version 3 to 4, run `dotnet run tools/migrate-water.cs -- <project folder>`: the scene ocean becomes the "Ocean" node with an infinite **Water** component, every **River water** becomes **Water** with Mesh shape and Flow waves, and the **River node** of a Ripple emitter becomes **Water node**; it updates prefabs too. Convert a project with the old top-level `Scripts/` folder with `dotnet run tools/migrate-scripts-to-assets.cs -- <project folder>`: it moves the scripts to `Assets/Scripts/` keeping their subfolders (with `git mv` if the project is in a git repository), deletes `Scripts/` and updates `Scripts.csproj`, the solution and `.vscode`. Classes and namespaces do not change, so scenes stay valid. You can rerun every script with no effect. The `model` component (Linked glTF model) no longer exists: a scene that contains it does not open, and you must recreate it by instantiating the model, which becomes nodes with a Mesh Renderer and, if animated, an Animator.

### Project templates

| Template | What it contains | Web player |
| --- | --- | --- |
| **Empty** (`empty`) | A camera, a sun and a `Rotate` script to attach. | Yes |
| **2D empty** (`2d-empty`) | An orthographic 2D camera, a sprite turned by a script and four sorting layers. | Yes |
| **2D platformer** (`2d-platformer`) | A small level to run, jump and push crates through: auto-tiled ground with slopes and one-way planks, embers to collect, thorns, checkpoints, a goal, parallax, 2D lights with shadows and the settings menu. Keyboard, gamepad and touch. | Yes |
| **Starter 3D** (`starter-3d`) | A ground, three shapes and a cube turned by a script. | Yes |
| **First-person walk** (`first-person-walk`) | A walking and jumping player, coins spawned from a prefab, a timer and a best time. | Yes |
| **Third-person character** (`third-person-character`) | An animated character with an orbiting camera, a blend of idle, walk and run, and a save slot. | No |
| **Driving** (`driving`) | A car on a circuit with a chase camera, checkpoints, lap times and a best lap. | No |
| **Web toy** (`web-toy`) | A mouse game about popping bubbles, set to build for the web. | Yes |

The third-person camera rig and the vehicle physics exist only on the desktop, so those two templates do not run in the browser.

**To save a project as a template,** choose **File → Save project as template…**. The template goes to your templates and appears in **New project**. To share it, type the path of a new `.zip` file in **Save to**. A relative path starts in the folder that holds the project. The editor can render the startup scene for the card. It copies the files on disk, so save the open scenes first.

**To add a template someone sent you,** open **New project**, press **+** next to **Template** and enter the path of the `.zip` file. The folder button opens your templates folder, `%LOCALAPPDATA%\Vultured Editor\Templates` on Windows. To delete a template, delete its folder there. A template contains C# scripts that run on your computer when you play the project, so add only templates you trust.

**To use a template from a Git repository,** open **New project**, press the branch button next to **Template** and enter an `https` address or the path of a repository on this computer. A branch, a tag or a whole commit hash is optional, and so is the subfolder that holds the template. **Add** reads the repository and gives the template a card. See [Templates from Git](#templates-from-git).

A template is an ordinary project folder with a `template.json`:

```json
{
  "name": "Puzzle",
  "description": "A board, pieces to drag and a score.",
  "preview": "preview.png",
  "tags": ["Puzzle"],
  "minimumEngine": "0.1.9",
  "web": true,
  "order": 100,
  "version": 1
}
```

Only `name` and `version` are required. `preview` is an image next to `template.json`, best at 16:9. An editor older than `minimumEngine` shows the card but does not create the project. Cards are sorted by `order`, then by name.

A new project is a copy of the template with these changes:

- The project and its `.vulturedproj` file take the new name. The version goes back to 1.0.0, and the product name and bundle ID of the build settings are cleared, so two games never share a save folder.
- The scripts move to a namespace made from the name, such as `MyGame` for "My game". The scripts assembly has the same name. Scenes and prefabs follow. The project file keeps it as `scriptNamespace`; a project without that field uses `Scripts`.
- Every asset gets a new GUID, and the references to it change with it.
- Build outputs, caches, exported players, Git and IDE folders, the editor layout and the generated `Scripts.csproj` and `.slnx` stay out, both here and when you save a template. A saved template also forgets the paths its assets were imported from.

The same operations from the command line, where `--template` and `template` accept an identifier, a display name, a template folder, a `.zip` file or a [Git repository](#templates-from-git):

```powershell
& $editor templates
& $editor init .\artifacts\Walk "My walk" --template first-person-walk
& $editor call . project_create '{"name":"My walk","directory":"D:/Games/Walk","template":"first-person-walk"}'
& $editor call .\artifacts\Walk project_save_template '{"name":"Walk base","tags":["3D"],"capture":true}'
```

MCP has the same `template_list`, `project_create` and `project_save_template` operations. `capture` renders the card and needs a Vulkan display; `preview` takes an image you already have, and `output` writes to another folder or `.zip`.

#### Templates from Git

```powershell
& $editor init .\artifacts\Walk "My walk" --template https://github.com/owner/kits --ref v1.2 --folder templates/walk
& $editor call . project_create '{"name":"My walk","directory":"D:/Games/Walk","template":"https://github.com/owner/kits","ref":"v1.2","folder":"templates/walk"}'
& $editor call . template_source_add '{"address":"https://github.com/owner/kits","folder":"templates/walk"}'
& $editor call . template_source_refresh '{"source":"walk-1a2b3c4d"}'
& $editor call . template_source_remove '{"source":"walk-1a2b3c4d"}'
```

The editor runs the `git` program on your PATH and downloads only the newest commit of what you asked for, and only the files of the template if the server can select them, as GitHub does. `--ref` takes a branch, a tag or a commit with all its digits; without it, the default branch counts. A path to a repository whose root is already a template is copied as a folder, with its uncommitted changes, unless you give `--ref` or `--folder`.

- **Remembered sources.** The editor keeps each source in `%LOCALAPPDATA%\Vultured Editor\TemplateSources` on Windows. The branch button lists them: the arrow reads one again, and the **X** forgets it and deletes its copy. `template_list` has them under `sources`. A refresh that fails leaves the copy as it was.
- **Offline.** A card, or its identifier in `--template`, always uses the copy. An address in `--template` reads the repository again, and uses the copy, with a warning, when Git or the network is missing. A source with a commit hash is read once.
- **Untrusted code.** Nothing of the template runs while the project is created: Git's hooks are off. The C# scripts of the project are another matter. The editor compiles and loads them when it opens the project, and they run with your permissions in Play and in tests. The form shows this before you press **Create project**, `init` prints it and `project_create` returns it as `warning`. Use only sources you trust.
- **What is refused.** A template with a symbolic link, or with a path that leaves its folder or is not a valid file name on every system. The limits are 20,000 files and 2 GB. Submodules are left out, with a warning in the log.
- **Private repositories.** The editor never asks for a password or stores one, and refuses an address that contains one. Git's own credential helper signs in. If the editor says that a sign-in is needed, run `git ls-remote <address>` in a terminal once.
- **Git LFS.** Files in Git LFS are downloaded when Git LFS is installed. Otherwise the project gets their small pointer files.

The templates of the editor are in [`templates/`](../templates), and the build copies them next to the executable. You can open one in the editor to change it: what the editor generates there is ignored by Git. The character of the third-person template comes from `tools/gen-template-character.py`, and `tools/gen-2d-templates.py` draws the art and lays out the level of the two 2D templates. `pwsh tools/template-test.ps1` makes a project from each 2D template, plays it, compares its first screen with a reference image and exports it.

Use **File → New project** or **File → Open project** to switch projects. If an open scene has changes, or the Sprite slicer has regions you did not apply, the editor asks whether to save or discard them. Closing the editor asks the same. When something cannot be saved, the question stays open and names it, and everything else is saved. If you cancel after **New project** created a project, the status bar says where it is. Use **File → Open scene** and **File → New scene** to work on the scenes of the current project.

Use **Commands** or press **Ctrl+K** to find an action by name or current shortcut. Type `rotate` to find the rotation tool. Move through the results with **↑** and **↓**, press **Enter** to run the highlighted command or **Esc** to close the list. A hint explains why a command is unavailable.

In the **Project** tab of the inspector you can set the name, version, startup scene, window, layers, tags and input bindings. **Build settings** contains the ordered list of scenes to export and the player settings. The JSON field `version` identifies the manifest format. `projectVersion` is the game version, used as the initial value for export.

## Terrain and scene authoring

In **Inspector → Scene**, search for `terrain`, then choose **Add terrain**. Change a field and press **Enter**, move focus or release the drag to rebuild the terrain. Each gesture adds one undo step. Invalid values stay in the form with an explanation and leave the scene unchanged. **Remove terrain** asks for confirmation before removing the terrain and painted layers.

The Terrain section also holds the list of up to 16 material layers, the brush that paints them, the brush that cuts holes and the brushes that sculpt the ground, with resizing and the export of a heightmap. **Edit layers** keeps sculpting, noise, stamps, roads and rivers apart, so that each can be changed or turned off later. See [Terrain layers, holes, sculpting, roads and rivers](TERRAIN.md).

In the Scene inspector, enable erosion to route runoff and move loose sediment down the terrain. Use the snow line and maximum slope to control accumulation. Import heightfields with up to 2049 samples per side. For large production scenes, apply erosion in the bake tool and import the baked result. The public CPU entry point is `TerrainErosion.Apply(Heightfield, ErosionSettings)`. Enable **Alpine materials** in the Terrain section to favor snow in hollows, widen the transition through scree and retain broad rock detail at a distance. From a behaviour, set `Scene.Landscape.Options.AlpineMaterials` by replacing the options record.

Enable terrain painting and choose a foliage or prefab scatter source. Adjust spacing, density, slope, scale and alignment in the Terrain section. Paint with the left mouse button and hold Ctrl to erase placements from the same source. Scripts use `Scene.PaintScatter` and `Scene.EraseScatter`.

Use **Timeline and streaming** in the Scene inspector to record selected node transforms at specific times, key the weights of a face from the [Face panel](ANIMATION.md#in-the-editor), scrub the tracks, and place distance-based zones for additive scenes. Include the streamed scenes in Build Settings. Scripts can manage tracks and zones through `Scene.Timeline` and `Scene.StreamingZones`.

Open an asset material in the inspector to edit its surface graph. Nodes read earlier nodes and the two outputs drive base color and roughness. Save the material and assign it to a visible node to check the result.

To write a surface in GLSL instead, choose **New → Shader** in the asset browser and pick it as **Custom shader** in a material. See [Custom shaders](SHADERS.md).

## Build and debug scripts

Open **File → Open in IDE**. The editor opens the `<name>.slnx` solution in Visual Studio if it finds it. Otherwise it opens the folder in VS Code, or the solution in Rider. To choose another code editor, see [Choose the code editor](#choose-the-code-editor). In VS Code, use C# Dev Kit to load the solution. Both IDEs use `Scripts.csproj` for IntelliSense and to compile the C# files under `Assets/`. A `.cs` file outside `Assets/` is not part of the game. If the project has a `Scripts.csproj` generated by an earlier version, **Open in IDE** updates it.

```powershell
& $editor ide $project
dotnet build "$project\My-game.slnx"
```

The `ide` command and **Open in IDE** update the generated files with the paths of the current installation. If you customize a file, remove the leading `Generated by Vultured Editor` comment to keep it on the next update. The project uses a `ProjectReference` if it finds the engine sources in the checkout. Otherwise it uses `Vultured.dll` and the references of the editor installation. Rebuild the editor when you update the engine sources.

Play and the player started by `play` compile a copy of the sources with Roslyn through the SDK. The IDE build uses the same C# settings and the default Debug configuration. The game process loads the assembly compiled by the editor. The embedded symbols point to the original files in `Assets/`.

- In VS Code, open **Run and Debug** and choose **Vultured: Launch editor** or **Vultured: Launch player**. The **Vultured: Build scripts** task runs the build before starting the process. In the editor, press **Play** to run the scripts.
- To attach to a process that is already running, choose **Vultured: Attach** in VS Code or **Debug → Attach to Process** in Visual Studio. Select the editor or player process and set a breakpoint in a `Behaviour`.

### Read an input binding

For actions with gamepads, touch and rebinding, use an [input actions asset](INPUT.md). For a plain key by name, add `Jump=Space` in **Project → Input bindings** and save. When Play starts, the name `Jump` maps to the Space key. The same manifest initializes the bindings in the exported player.

```csharp
using Vultured;

public sealed class JumpIndicator : Behaviour
{
    public override void Update(Vultured.Time time)
    {
        Node.Visible = App.InputBindings.IsDown("Jump");
    }
}
```

Attach `JumpIndicator` to a node to make it visible while you hold the key down. Use `Get`, `Set` and `Remove` to read, change or remove a binding during the session.

## Edit the scene

- Click an object's geometry or icon in the 3D view. You can also select it from the hierarchy. Press **F** to frame the selection and **G** to show or hide the grid. To move the camera, see [Navigate the 3D view](#navigate-the-3d-view).
- Add an object with **+ Add**. Drag it in the hierarchy to change its parent. Dragging one of several selected objects moves all of them, in one undo step. Reparenting keeps the local transform.
- Select two or more siblings and press **Ctrl+Shift+G** or choose **Edit → Group selection**. The editor places a new parent at the average of their positions. The children keep their order and world transforms. **Ctrl+Z** undoes the group in one step.
- Lights and cameras are hierarchy objects, with their own icon. **+ Add → Light** creates a Point, Spot, Area or Directional light, and **+ Add → Camera** creates a camera (the first one in a scene with no main camera becomes **Main**). Move and rotate the node with the gizmos to move and aim the light: it shines along the local −Z axis. You edit color, intensity, range, angles, shadows and cookie live in the component's tab. The sun is the first visible Directional light; the tab of the others says so. The camera marked **Main** is the game view and the Play view.
- Press **Ctrl+D** to duplicate the selected objects with all their children. The copy appears right after the original with the name `Name (1)`, new IDs and the same components, behaviours, meshes and materials. References between nodes of the copy, such as the bodies of a joint or the spline a follower follows, point to the copied nodes. References to outside nodes stay unchanged.
- **Ctrl+C** copies the selection and its children to the system clipboard as scene JSON. **Ctrl+V** pastes them as children of the active object, or of the root if nothing is selected, with new IDs on every paste. You can also paste into another scene or another editor instance.
- Selecting a node reveals it in the hierarchy and selects **Object** in the Inspector. Press **Ctrl+I** to bring the Inspector to the front, even when it shares a dock with the hierarchy. Rename it in the name field or press **F2** to rename it in the tree. **Enter** or clicking away confirms the edit, **Esc** cancels it and **Ctrl+Z** undoes it. A name that cannot be used is outlined in red, and **Enter** keeps the field open to correct it. The eye on each row toggles visibility. Double-click a node to frame it.
- Right-clicking a node opens the menu with **Rename**, **Duplicate**, **Copy**, **Paste as child** and **Delete**. The same commands, with **Undo**, **Redo**, **Select all** (Ctrl+A), **Parent to active** (Ctrl+G), **Frame selection**, **Follow selection**, **New empty node**, **Toggle active**, **Align with view**, **Move to view**, **Snap selection to grid**, **Snap to surface** and **Drop with physics**, are in the **Edit** menu. **Parent to active** moves the selected nodes under the last one selected, like dragging them onto it in the hierarchy. The menus show the shortcuts set in **Preferences**. **Delete** deletes the selection after confirmation.
- Press **Ctrl+F** to filter the hierarchy by name, component or script (`t:mesh`, `t:Rotate`), or tag (`tag:enemy`). Matches ignore case. Press **Enter** to select a single result. The tree expands the paths to results and dims ancestors that do not match. With the filtered tree focused, **Ctrl+A** selects the matching objects. Clear the query to restore the previous expansion state.
- Edit position, rotation, scale and visibility in the inspector. You enter rotation in degrees (X pitch, Y yaw, Z roll) and the scene saves it as a quaternion. **Render layers** lists the project layers by name.
- Select the **Main Camera** node and open **Inspector → Object → Camera** to change the projection and clipping planes. Use the node transform for framing.
- Import a glTF, GLB or OBJ model from the **Assets** panel. A dialog shows what the file holds and its import settings first, see [Models](MODELS.md). Double-click the asset to add it to the scene. The editor creates a node for every node in the file and a **Mesh Renderer** for every primitive, with mesh and material `glb:<file>#<path>`. For animated or skinned models it adds an **Animator** that names the file to the root node: the clips move the nodes and the skins deform the Mesh Renderers under it. You edit, move and delete these nodes like any other.
- Save with **Ctrl+S**, also while you type in a field: what you typed is saved too. **Save all** also saves the other open scenes. When one of them cannot be saved, the others still are. Use **Ctrl+Z** and **Ctrl+Y** to undo and redo a change.

CLI and MCP changes are saved right away. The window reloads a scene changed on disk when there are no local changes. If the scene is open with local changes, the editor reports the conflict and blocks saving until you reload. Reloading clears the undo history of the scene. When the new file cannot be read, such as after a merge with conflicts or while it names an asset that is missing, the editor says so once, keeps the scene it has and tries again when the file or the assets change. **Inspector → Project** takes in settings and layers changed on disk and keeps what you edited there, so saving writes only your own changes over them.

When the file of an open scene is removed, the scene stays open and counts as unsaved. Save it to write the file again. To let it go, open another scene, then right-click this one in the scene menu and choose **Close scene**. **Discard and close** also lets it go when you close the editor.

## Arrange the panels and configure the editor

Use **View** to reopen a panel and the **X** on its tab to close it. The initial layout puts **Hierarchy** on the left, **Scene View** in the center and **Inspector**, **Bake** and **History** on the right. **Assets** shares the lower dock with **Source control**. Below 760 logical pixels, the initial layout combines **Hierarchy** and **Inspector** in one tab group and moves **Bake** and **History** into the lower dock. When the dock has less than 350 logical pixels of height, **Assets** shares the center with **Scene View** so files and scene objects stay reachable. Resizing keeps a customized layout in place. See the [editor visual system](EDITOR_DESIGN.md).

A navigation, occlusion or lightmap bake that you start in the **Bake** panel goes on while you play. If it finishes during Play, its result is applied when you return to editing, unless the scene changed. Play stops a bake of the reflection probes.

Drag the border between two panels to resize them. Drag a tab out of the dock to make it float inside the editor window. To dock it, drag it onto one of the docking indicators. The layout is saved in `.editor-layout.ini` in the project folder. Use **View → Reset layout** to restore the initial arrangement. It also closes the tool windows, such as **Animator** and **Tile palette**.

Open **Preferences** with the gear in the toolbar or from **View**. **General** offers the default **Vultured** theme alongside Charcoal, Dark, Ocean, Forest, Amethyst and Midnight. Existing projects keep their saved theme.

In **Shortcuts**, search by command or key combination. Click an assignment and press the new chord, or press **Esc** to cancel. A conflict names the command that already uses the shortcut. Bindings live in `.editor-preferences.json` in the project folder. If the editor cannot read that file or a value in it, it uses the defaults for what it cannot read and keeps the old file as `.editor-preferences.json.bak`. If an existing custom binding uses a new command's default shortcut, check **Shortcuts** for the alternate key assigned to the new command.

### Shortcuts

**Scene** commands work only when the 3D view or the hierarchy has focus; the others work everywhere. While you type in a text field, keys go to the field. Hovering a command in **Preferences → Shortcuts** shows its scope.

| Key | Command | Scope |
| --- | --- | --- |
| **Q** / **W** / **E** / **R** / **T** / **Y** | View (hand), Move, Rotate, Scale, Rect, Transform tool | Scene |
| **F** | Frame the selection | Scene |
| **Shift+F** | Follow the selection while it moves (any other camera gesture stops it) | Scene |
| **Z** | Pivot on the active object's pivot or on the selection center | Scene |
| **X** | Local or global axes | Scene |
| **V** (hold) | Vertex snapping while moving | Scene |
| **G** | Show or hide the grid | Scene |
| **2** | Turn the 2D mode on or off | Scene |
| **Ctrl+PageUp** / **Ctrl+PageDown** | Bring the selected sprites forward or send them backward | Scene |
| **Ctrl+Shift+PageUp** / **Ctrl+Shift+PageDown** | Bring the selected sprites to the front of their sorting layer or send them to its back | Scene |
| **Ctrl+D** | Duplicate | Scene |
| **Ctrl+C** / **Ctrl+V** | Copy and paste nodes | Scene |
| **Ctrl+A** | Select all | Scene |
| **Ctrl+G** | Move the selection under the active object | Scene |
| **Ctrl+Shift+G** | Group selected siblings | Scene |
| **F2** | Rename | Scene |
| **Delete** | Delete the selection, after confirmation | Scene |
| **Ctrl+Shift+N** | New empty node | Global |
| **Alt+Shift+A** | Activate or deactivate the selection | Global |
| **Ctrl+Shift+F** | Move the selection to the scene camera's position and orientation | Global |
| **Ctrl+Alt+F** | Move the selection to the view pivot, without rotating it | Global |
| **Ctrl+\\** | Snap the selection to the snap grid | Global |
| **Ctrl+K** | Find commands | Global |
| **Ctrl+F** / **Ctrl+L** | Find in hierarchy or Assets | Global |
| **Ctrl+I** | Open the Inspector and bring its tab to the front | Global |
| **Ctrl+N** / **Ctrl+Shift+S** | Create a scene or save all scenes | Global |
| **Ctrl+,** | Open Preferences | Global |
| **Ctrl+Shift+C** | Show the console | Global |
| **Ctrl+Shift+B** | Open Build settings | Global |
| **Ctrl+P** | Play / Stop | Global |
| **Ctrl+Shift+P** | Pause / Resume | Global |
| **Ctrl+Alt+P** | Step one frame while paused | Global |
| **Ctrl+Shift+Alt+P** | Step one fixed step while paused | Global |
| **F8** | Show the game through a free editor camera, or through its own again | Global |
| **Ctrl+S** / **Ctrl+Z** / **Ctrl+Y** | Save, undo, redo | Global |
| **Shift+F1** | Release the cursor during Play | Global |
| **F11** | Full-window game during Play | Global |

Open **Profiler** from **View**. The window shows FPS, drawn objects and draw calls, managed heap, bytes allocated per frame on the editor thread, and GPU allocations. The CPU and GPU sections report moving averages of the renderer timings in milliseconds. To see the passes and draw calls of a single frame and what each left in its targets, open the [Frame Debugger](FRAME_DEBUGGER.md).

## Use the gizmo and the scene camera

- Hold **Shift** to add objects or **Ctrl** to toggle their selection. Drag in the 3D view to select the objects whose projected bounds touch the rectangle. The modifiers apply to the rectangle too. The audio, collider and joint icons select the component's node.
- The bar at the top left of the 3D view is a semi-transparent pill with icon groups separated by a thin line: the tools, then **Pivot** / **Center**, **Global** / **Local** and the projection, then snapping and the **View** menu. Every icon has a tooltip with its name and shortcut. If the view is narrow, the bar wraps onto two rows and the axis cross moves below it.
- Choose the tool in the first group of the bar, where the active one is highlighted, or with **Q W E R T Y**, as in Unity. **View** (Q) shows no gizmo: the left button drags the view. **Move** (W) has arrows for the axes and squares for the XY, YZ and XZ planes, always on the side facing the camera. **Rotate** (E) has one ring per axis. **Scale** (R) has a small cube per axis and a central one for uniform scale. **Rect** (T) draws the rectangle that contains the selection on the plane that faces the camera most: drag a corner or an edge to resize the selection with the opposite edge fixed, or the inside to move it on the plane. A click inside that does not move the pointer selects what is under it. **Transform** (Y) combines arrows, planes, rings and uniform scale.
- **Pivot** / **Center** (Z) puts the gizmo on the active object's origin or at the center of the bounds of the selected subtrees, or of their origins when they draw nothing. **Global** / **Local** (X) uses the axes of the scene or of the active object. The icon shows the current state (crosshair for Pivot, square with a dot for Center, globe for Global, cube for Local) and a click switches to the other.
- The **Object** inspector shows the local values of the active object. With several objects selected, dragging a field applies the same change of local position, rotation or scale to all of them, and a typed number becomes the value of that axis on all of them. See [Edit several objects at once](#edit-several-objects-at-once). A single **Ctrl+Z** undoes a drag of the gizmo or of an inspector field. **Esc** cancels a drag in progress of the gizmo or of a collider, hitbox, ragdoll, outline, spline or cable handle.
- Open **View → Component overlays** to show or hide icons and wireframes. Turn on **View → Collider handles** or **Collider gizmo** in the body's inspector to use the handles of the selected collider. A body with several shapes has an **Edited shape** list, see [Compound colliders](COLLIDERS.md#in-the-editor).
- Click a signed axis to orient the camera and switch to the orthographic view. The projection icon, a pyramid in perspective and a square in orthographic, switches projection on click. In orthographic you can adjust the view size with **View → Ortho half height**.
- Use **View → Camera bookmarks** to save, recall or clear one of the four slots. Each slot keeps the position, orientation, projection and pivot of the scene camera. The editor saves the project's slots in `.editor-views/<scene>.json`.

### Navigate the 3D view

Navigation follows Unity and does not require you to hold the right button. Gestures work with the pointer over the view; keys work when the view has focus, which any click gives it.

- **Middle button** drag, or **left button** with the **View** tool (Q): pans the view.
- **Alt + left button**: orbits around the view pivot.
- **Wheel**, or **Alt + right button** drag: zooms in and out from the pivot.
- **Arrows**: forward, back and sideways on the horizontal plane. **Shift** speeds up.
- **Right button** held: looks around. Meanwhile **WASD** moves, **E** and **Q** go up and down, **Shift** speeds up and the wheel changes the flight speed.
- **F** frames the selection and moves the pivot there; **Shift+F** follows it until you move the camera.

The view opens where the game camera stands, without its roll. It has clip planes of its own, at least 1000 m deep and deeper as you zoom out, so it can show more than the game camera does.

### Work in 2D

The picture button of the view bar, or key **2**, turns on the **2D mode**: an orthographic view locked to the XY plane. Projects made from a 2D template open in it. **Project → Layers, tags, collision matrix and sprite sorting → Scene view starts in 2D** sets that for a project, and the button overrides it for your checkout.

- **Move the view.** Drag with the right or middle button, or use the arrows. The wheel zooms towards the pointer in steps at which an image pixel covers a whole number of screen pixels. **F** frames the selection at such a step.
- **Select.** A click takes the sprite drawn on top, by sorting layer and order. Click again in the same place for the one below, and so on. Drag from an empty spot to select everything a rectangle touches; a backdrop that surrounds the rectangle stays out.
- **Rect tool** (**T**). Drag a side or corner of a sprite to resize it, the inside to move it, just outside a corner to turn it, and the round handle to move its pivot. Resizing scales a simple sprite and changes the size of a sliced or tiled one. A new pivot leaves the picture, the children, the 2D colliders and the outlines where they are.
- **Snap.** The arrow beside the button opens the 2D menu. **Snap to** makes moves, sizes, pivots and the points of 2D outlines land on image pixels or on the cells of the tilemap. Hold **Ctrl** to place freely.
- **Grids.** The menu shows or hides the pixel grid, which appears when you are close enough, and the tile grid. Pixels follow the **Pixels per unit** most sprites of the scene use, unless you set **Fixed pixels/unit**.
- **Sorting layers.** The eye in the menu hides a sorting layer in the scene view and the lock keeps clicks from selecting its sprites. The scene and the game do not change.
- **Sorting in hierarchy** shows the order of every sprite beside its name, with the layer when it is not `Default`. Click it to change both. **Sprite order** in the node's menu, and the shortcuts below, bring the selection forward, send it back, or move it to the front or back of its layer.
- **2D physics** outlines the colliders of all bodies and tilemaps, and during Play also the joints and contacts.

Polygon and edge colliders, freeform lights and polygon shadow casters have handles for their points when you turn on **Collider gizmo** or **Edit in the scene view** in their component. **Esc** during a drag puts the point back, and choosing a tool such as **Move** (**W**) ends the editing of points. See [2D lights and shadows](LIGHTS2D.md) and [2D physics](PHYSICS_2D.md). To cut images and animate sprites, see [Sprites](SPRITES.md#cut-an-image-into-regions).

The same work from the command line:

```powershell
& $editor call $project scene_view '{"mode2D":"On","snap2D":"Pixel","lockedLayers":["Background"],"physics2D":true}'
& $editor call $project sprite_pick '{"scene":"Main","point":[4,2]}'
& $editor call $project sprite_order '{"scene":"Main","nodeId":"<id>","move":"Forward"}'
& $editor call $project sprite_rect '{"scene":"Main","nodeId":"<id>","handle":"Right","to":[6,0],"snap":"Tile"}'
& $editor call $project outline_2d_edit '{"scene":"Main","nodeId":"<id>","component":"rigidBody2D","action":"Insert","index":2,"point":[1,1]}'
```

### Choose what the scene view shows

The palette button of the scene view's toolbar lists the [debug views](DEBUG_VIEWS.md): unlit, wireframe, normals, overdraw, light complexity and so on. A line at the bottom left names the current one and says what its colours mean. Only the scene view changes, also in Play; the App view keeps what the game sets.

Select a camera to see its live picture in the bottom right corner of the scene view. Drag the picture's top left corner to resize it. The pin keeps that camera on screen when you select something else; with a pinned camera the preview does not follow the selection. The **View** menu (the eye) turns the preview off, and its **App view while editing** opens the main camera's picture beside the scene view, as in Play. While editing, the App view draws the main camera only, without the game's own views or its UI.

These choices are saved in `Library/SceneView.json`, for each checkout. `scene_view` reads and changes them from the command line, and an open editor follows. Runs with `--frames`, such as `render_capture`, start from the defaults instead, and `--debug-view` is never saved:

```powershell
& $editor call $project scene_view '{"debugView":"Overdraw","appView":true}'
& $editor call $project scene_view '{"pinnedCamera":"<camera node id>","previewWidth":480}'
& $editor call $project scene_view '{"debugView":"Lit","pinnedCamera":""}'
```

### Use snapping

- Hold **Ctrl** while you drag the gizmo to move in increments: movement in meters, rotation in degrees, scale as a factor. The magnet in the view bar is **Always snap**: when on, it applies the increments without **Ctrl**. The arrow next to it opens the step menu; the magnet's tooltip shows the current steps. With **Global** axes, moving aligns the pivot to the grid; with **Local** axes it moves in increments from the drag origin.
- Hold **V** with **Move** or **Transform**: the vertex of the selected meshes closest to the cursor is highlighted. Drag it and the selection moves until that vertex coincides with the vertex of another mesh closest to the cursor. Snapping uses the CPU geometry of the meshes, including those generated at runtime.
- Hold **Ctrl+Shift** while you drag an arrow or a plane of the move gizmo: the selection's pivot slides on the surface under the cursor, the terrain included. With **Align to surface normal** in the snap step menu it also rotates, aligning its Y axis to the normal.
- **Edit → Snap selection to grid** (**Ctrl+\\**) rounds the world position of every selected object to the move step.
- The grid on the y = 0 plane changes step with the camera height, or with the size of an orthographic view, emphasizes one line in ten, and fades in the distance.

### Drop, scatter and snap objects onto surfaces

- **Drop with physics** (**Shift+End**) lets the selected objects fall and settle, in edit mode. They fall together and collide with each other, while the rest of the scene stands still, moving bodies included. The scene view shows the fall and its time. **Enter** keeps the objects where they are, **Esc** puts them back, and once everything rests the poses are kept on their own. **Undo** takes the whole drop back in one step.
- An object falls with its real colliders: **Body** and **Colliders**, compound shapes and convex pieces, its own and those of the nodes below it. Triggers do not count, and a mesh collider falls as convex pieces. An object without colliders falls as the convex pieces of its meshes and gets no component. An object with nothing below it goes back to where it was.
- **Edit → Physics placement…** sets the longest time, a random spin at the start, the seed that picks another result, and **Land on any mesh** to land on meshes without a collider too.
- **Scatter** in the same window drops copies of a prefab or model. Choose the asset, the radius and the number of copies, turn on **Click to scatter** and click a surface. Only one Scene View brush is on at a time, so turning on a terrain, texture or tile brush turns this one off. Copies that would overlap start above each other. A copy with nothing below it is removed.
- **Snap to surface** (**End**) puts the selected object on the surface under the pointer, resting on its lowest point with its up axis along the normal. With the pointer outside the scene view it goes straight down.

```powershell
& $editor call $project nodes_settle '{"scene":"Main","nodeIds":["<id>","<id>"],"spin":60}'
& $editor call $project nodes_scatter '{"scene":"Main","asset":"Props/Rock.prefab.json","center":[2,0,3],"radius":2,"count":20,"spin":120,"seed":4}'
& $editor call $project node_snap_surface '{"scene":"Main","nodeId":"<id>","origin":[1,10,0],"direction":[0,-1,0]}'
```

`nodes_settle` and `nodes_scatter` report for each object whether it `Settled`, was still `Moving` when the time ran out, or `Fell`.

## Import and reuse assets

Asset selectors in inspectors show a preview beside each file. Open the selector and type a file name or folder to narrow the results. Hover a row to see its complete asset key.


The **Assets** panel shows the folder tree beside a grid of files. Click a tree entry, double-click a folder tile or use the folder menu to move to a parent or child. Drag the divider to resize the tree. The zoom buttons or **Ctrl** + wheel change the tile size. Zoom out all the way to switch to a list. A short dock shrinks the tiles temporarily and preserves your preferred zoom.

Press **Ctrl+L** to search assets by name or folder. Press **Enter** to inspect a single result. Use **All types** to narrow the results. **This folder** searches the current folder and its descendants. **Project** searches all of `Assets/`. With filters active, matching files appear together. The **…** menu switches between list and grid and clears filters. On a narrow panel, it also holds actions that no longer fit in the toolbar.

Create a folder with **New → Folder** or right-click empty space in the grid. Drag files onto the window or choose **Import** and paste a path to copy them into the current folder. Keep glTF and OBJ dependencies beside the source or in a subfolder so the editor can copy buffers, MTL libraries and images. C# sources under `Assets/` appear with the other files. The editor compiles them directly and skips import metadata and baking.

Drag an asset from the **Assets** panel into the 3D view or the hierarchy, as in Unity. A single **Ctrl+Z** undoes each drop.

- **Model** or **prefab** in the view: while you drag, the object appears resting on the surface under the cursor, or on the y = 0 plane if there is nothing below, and follows it. On drop it becomes a node with its **Mesh Renderers** (a prefab becomes a linked instance) and stays selected. With **Ctrl** the position snaps to the snap step. If you leave the view or cancel, the preview disappears without a trace.
- **Model** or **prefab** on the hierarchy: the top quarter of a row inserts it before the node, the bottom quarter after it, and the center as a child.
- **Material**: it is assigned to the **Mesh Renderer** of the object under the cursor, which is highlighted during the drag.
- **Texture**: it creates `Materials/<name>.material.json` once, with the texture as albedo, and assigns it to the object under the cursor. Later drops of the same texture reuse that material. When another material has the name, a number follows it.
- **Script**: it is added as a behaviour to the object under the cursor, in the view or in the hierarchy.
- **Sound file**: it adds an **Audio Source** to the object under the cursor, or creates a node with the Audio Source at the point you drop it.

| Type | Sources and settings |
| --- | --- |
| Model | glTF, GLB, OBJ and MTL, with [import settings and a report](MODELS.md). |
| LDR texture | PNG, JPEG, TGA and BMP. **Color space** sets sRGB or linear. **Normal map** uses BC5 when the samples allow it. **Store RGBA8** keeps the channels without block compression. **Filter**, **Wrap**, **Mipmaps** and **Web size**: see [Pixel art and web size](#pixel-art-and-web-size). Slicing cuts the image into named regions: see [Sprites](SPRITES.md#cut-an-image-into-regions). |
| Sprite atlas | An `.atlas` file that packs a folder of images into one texture: see [Sprites](SPRITES.md#pack-a-folder-into-an-atlas). |
| Tileset | A `.tileset` file with the tiles that tilemaps paint with: see [Tilemaps](TILEMAPS.md#make-a-tileset). |
| Processed texture | KTX2 with formats the engine supports. Keeps mips, format and color space. |
| Environment | Radiance HDR with linear floating-point components. |
| Audio and terrain | 16-bit PCM WAV, mono or stereo, or OGG, MP3, FLAC, Opus and M4A, which stream: see [Audio](AUDIO.md). 16-bit PNG or RAW heightmap. |

OBJ supports simple polygonal faces, relative indices, UV coordinates, normals and smoothing groups. The MTL parser reads `Kd`, `d`, `Tr`, `Ns` and `map_Kd` with a relative path. FBX and EXR are future importers. They will need a native FBX reader and an OpenEXR library respectively.

Select a file to open **Inspector → Asset** with its preview, GUID and settings. Apply changes with **Save import settings**. The editor reprocesses the changed assets in `Assets/` in the background when you return to edit mode. Use **Reimport** to copy a new version from the source path, with the buffers, materials and textures a model names. A file that another model uses too and that differs is not replaced: the message names the model.

The **Save** button of an asset works once there are changes to save and they are valid; the reason why they are not is above it. The tab follows a file that changes on disk. If you have changes of your own, it says so and blocks saving until you press **Reload**, which takes the version on disk. A file that cannot be read stays selected and shows why.

### Pixel art and web size

- **Filter** sets how the renderer reads between texels: **Linear** blends them, **Point** keeps each one sharp. **Wrap** (**Repeat**, **Clamp**, **Mirror**) sets what lies outside the 0..1 UV range. Clear **Mipmaps** for images drawn at or above their own size.
- For pixel art choose **Point** and **Clamp**, clear **Mipmaps** and turn **Store RGBA8** on, because block compression changes the colours of small texels.
- **Web size** limits the image in a web export. **Automatic** keeps up to 512 px for colour images and 256 px for normal maps and linear data, and leaves images with the **Point** filter whole. **Full size** never shrinks the image, and a number is the longest side in texels.
- From the CLI and MCP: `asset_import_configure` with `filter`, `wrap`, `mipmaps` and `webMaxSize` (`-1` automatic, `0` full size).
- A script passes a `TextureSampling` to `App.LoadTexture(key, sampling: TextureSampling.PixelArt)` or to a `Texture` constructor. It replaces the import settings, and `Texture.Sampling` returns the one in use. `PixelArt` is point, clamp and no mipmaps.
- The settings apply to image assets. Images inside a model file stay linear. Light cookies, decals and Dynamic layers are copied into shared arrays, so they keep the sampling of the array.

The project saves a JSON file `<source>.meta` next to every imported asset. The migration creates the missing files and reads the settings of the old `.import.json` files. Existing scenes keep using their own paths. Keep the `.meta` files in version control. Move an asset together with its `.meta`, or use `asset_move` from the CLI or MCP. The GUID stays stable. If a scene uses the old path, update it after the move. Move the relative dependencies together with the models too.

Use **New → Material** to create a `.material.json` file. Edit the surface parameters in the asset inspector and save with **Save material**. On a node with a mesh, choose the asset in **Material** of the **Mesh renderer** component. Every node that uses it gets the saved changes. The **Surface material** component applies a local surface to the node.

A material places its textures with these fields, in the asset inspector, in the **Surface material** component and on a script's `Material`:

| Field | `Material` property | Effect |
| --- | --- | --- |
| **UV tiling**, **UV offset**, **UV rotation**, **UV scroll** | `Uv` (`UvTransform`) | Repeats, moves and turns the colour, normal, metallic roughness, occlusion, emissive and height maps together. Rotation is counter-clockwise, in degrees in the inspector and in radians from script. Scroll adds tiles per second to the offset and follows the time scale. |
| **Separate normal map UV** and the **Normal UV** fields | `NormalUv` (`UvTransform?`, null to follow the other maps) | Gives the normal map its own transform from the mesh's UVs, for example a fine grain over a large colour map. |
| **Texture projection** | `Projection` | **UV** uses the mesh's UVs. **Triplanar world** and **Triplanar object** project the maps along three axes, for rocks, terrain props and scaled walls without usable UVs. World stays still while the object moves. Object follows the node's position and rotation, and ignores its scale so tiles keep their size. |
| **Triplanar tile size** | `TriplanarScale` | Metres covered by one tile. The UV fields then apply on top. |
| **Triplanar sharpness** | `TriplanarSharpness` | From 1, a wide blend between the axes, to 64, an almost hard edge. |

```csharp
var material = App.Materials.Get("Materials/Rock.material.json")!;
material.Uv = material.Uv with { Tiling = new(4, 2), Scroll = new(0.25f, 0) };
material.Projection = TextureProjection.TriplanarWorld;
material.TriplanarScale = 2;
```

- Tiling needs a texture that repeats: set **Wrap** to Repeat or Mirror in its import settings. A `DynamicTexture` clamps to its edge.
- A glTF import reads `KHR_texture_transform` into these fields. The base colour's transform is used for every map, or the first textured map's when there is no base colour texture, and the normal map keeps its own when it differs. The import warns when another map asks for a different transform.
- Alpha-cutout shadows, outlines, the prepass and ray-traced hits use the same mapping. Lightmaps and Dynamic layers keep the mesh's UVs. Decals draw over a mapped surface as over any other, but a decal's own material always fills its box and ignores these fields.
- A **Texture paint** component reads its image at the mesh's UVs, where the brush paints, so the surface under it ignores the UV fields and the projection. A separate normal map keeps its transform.
- Triplanar surfaces draw without parallax or tessellation. Custom shaders and surface graphs receive the transformed mesh UVs, not the triplanar projection. On a skinned mesh the projected texture slides over the skin as it deforms.
- Nodes whose **Surface material** components hold equal settings share one `Material`, so a script that changes it changes all of them. In the browser such a node draws the component itself: change `Node.Components.Surface` there, or use a material asset, which works the same on both.

### Material instances

A material can follow another one and change only some of its settings. Open a material and choose **Create instance**, or pick a **Parent** in the inspector of any material. An instance has a checkbox on each setting:

- Ticked: the instance overrides the parent's value. Untick it to go back to the parent's.
- Unticked: the instance shows the parent's value and follows it. Save the parent and every instance changes.

An instance can be the parent of another, as deep as you need. The file of an instance stores only `parent` and the settings it overrides. A material that you give a parent keeps its look: the values that differ from the parent's become overrides. A parent that is missing, or that leads back to the same material, is an error in **Problems**.

From the CLI or MCP, `material_asset_write` with `"settings":{"parent":"Metal.material.json","roughness":0.8}` writes an instance that overrides the roughness, and `material_asset_revert` goes back to the parent for the `properties` you list, or for all of them.

### Overrides on one object

**Material overrides** in the **Mesh renderer** component changes a material on one object only, without a new asset: base and emissive colour, metallic, roughness, normal and occlusion strength, alpha cutoff, UV tiling, offset, rotation and scroll, and the five maps. Tick a value to change it and untick it to draw the material's. A model whose mesh has several materials has a child per part, `<name> part 0`, `<name> part 1` and so on, and each takes its own overrides. The settings are saved in the scene as `meshRenderer.overrides`.

A script reaches both through `App`:

```csharp
var red = App.CreateMaterialInstance(App.Materials.Get("Materials/Metal.material.json")!);
red.BaseColor = new(1, 0, 0, 1);              // overrides the parent's colour
red.Revert(MaterialProperties.BaseColor);     // follows it again

App.SetMaterialOverrides(Node, new() { Roughness = 0.2f, UvOffset = new(0.5f, 0) });
App.SetMaterialOverrides(Node, App.GetMaterialOverrides(Node)!.With(MaterialMap.Albedo, texture));
var drawn = App.GetMaterialValues(Node);      // after the parents and the overrides
App.ClearMaterialOverrides(Node);
```

- `Material.Parent` and `Material.Overridden` tell what an instance follows. `App.SetMaterialTexture(material, map, texture)` swaps one of the five maps on a material or an instance, and `App.GetMaterialSlots(node)` returns the nodes that draw the parts of a model.
- Objects with the same mesh and the same parent draw in one instanced call when only the values in the list above differ, whether they come from an instance or from the object. Objects that swap in the same textures share one more call. An instance that overrides anything else, such as the alpha mode, the shading model or the layers, draws in a call of its own.
- An object with a [custom shader](SHADERS.md) can override its parameters too. An object with a custom shader or a surface graph takes the overrides too, but each set of values is a call of its own. Sprites have no material: use their `Tint` and `Emission`. An instance of one keeps its parent's alpha mode from script; an instance asset that overrides the alpha mode or the graph gets a material of its own, which a script's changes to the parent do not reach.
- A script that sets one field of `NormalUv` or `Displacement` on an instance overrides the whole group.
- The parent has to live as long as its instances. An instance has nothing on the GPU of its own to free.

## Create prefabs and variants

Select a node with its children and use **Assets → New → Prefab from selection**. Double-click the `.prefab.json` file to add an instance. A prefab can itself contain linked instances. If you create an asset from the root of an instance, **Variant from selection** saves the changes as a variant of the source prefab.

**Refresh** in the browser rereads assets changed outside the editor. References between the prefab's nodes are remapped on every new instance.

### Edit a prefab on its own

Choose **Open prefab** in the inspector of an instance, in the menu of the asset or in the **Asset** tab. The scene view then shows only the prefab, and the hierarchy lists its nodes. The bar over the view leads back: click the scene or an outer prefab in it, or **Done** for the previous one.

- A prefab without a directional light is lit by a neutral one. It is a preview and is not saved. Scene settings, baking and Play belong to a scene, so they are off here.
- **Ctrl+S** saves the prefab, and every instance follows. If you leave with unsaved changes, the editor asks whether to save them.
- Each prefab has its own undo history. Recovery copies work as for a scene, and a problem in a prefab opens the prefab at the node.
- The CLI refuses scene settings, such as those of `presentation_set`, for the path of a prefab.
- A prefab has one root node. What you add beside it moves below it and stays where it stood in the world.

### Override properties on an instance

Edit an instance in the scene like any other nodes. The instance keeps what you change, and everything else follows the prefab. An override can be:

- a property of a node, a component or a script. A vector or a list counts as one value.
- a component or behaviour that the instance adds or removes.
- a node that the instance adds, removes or moves to another parent, and the order of the nodes.

The inspector marks overridden rows with a bar on the left, and the hierarchy marks added nodes with a plus. Right-click a marked row, or open the menu of a component, to choose **Revert to prefab** or **Apply to** the prefab. The root of the instance also lists all its overrides, with **Apply all** and **Revert all**.

- Apply writes the value to the asset. Instances that override the same property keep their own value.
- The name, position and rotation of the instance's root place it in the scene. **Apply all** and **Revert all** leave them alone. Apply or revert them from their own menu.
- For a variant or a nested prefab, the menu offers each prefab the node comes from. If a prefab in between overrides the same property, its value still wins.
- Undo after an apply restores the scene and not the asset file. Use source control to get the earlier asset back.
- **Unpack** turns the instance into plain nodes.

From the command line, a prefab's path works wherever an operation takes a `scene`. An open editor follows `prefab_open` and `prefab_close`:

```powershell
& $editor call $project prefab_open '{"asset":"Props/Crate.prefab.json"}'
& $editor call $project node_add '{"scene":"Props/Crate.prefab.json","primitive":"Sphere","name":"Knob"}'
& $editor call $project prefab_close '{"save":true}'
& $editor call $project prefab_overrides '{"scene":"Main","nodeId":"<instance-id>"}'
& $editor call $project prefab_apply '{"scene":"Main","nodeId":"<node-id>","path":"components/pointLight/intensity"}'
& $editor call $project prefab_revert '{"scene":"Main","nodeId":"<instance-id>"}'
```

`prefab_overrides` gives the node, the `path` and the prefabs to apply to (`applyTo`) for each override. Pass one of them as `asset` to `prefab_apply` to choose it. Without a `path`, `prefab_apply` and `prefab_revert` take every override of the instance except its placement, or those at and below another node. Without `save`, `prefab_close` lets the editor ask about unsaved changes.

### Spawn nodes at runtime

A script can add prefabs and nodes to the running scene and take them out again, on desktop and in the browser:

```csharp
public sealed class EnemySpawner : Behaviour
{
    [Asset(AssetKind.Prefab)] public string Enemy = "Enemies/Grunt.prefab.json";

    public override void Start() => App.Prefabs.Prewarm(Enemy, 20);

    public Node Spawn(Vector3 position) =>
        App.Prefabs.Spawn(Enemy, position, configure: node => node.SetBehaviourField<Grunt>("Health", 50));

    public void Kill(Node enemy) => App.Prefabs.Despawn(enemy);
}
```

- `App.Prefabs.Spawn(prefab, position, rotation, parent, configure)` returns the root node of a new instance. Its components are live and `Start` has run on its behaviours, with their script fields set. The name is the path under `Assets/`, with or without `.prefab.json`. Position and rotation are in world space; leave them out to keep the prefab's own. `configure` changes the instance before its components are created.
- `App.Destroy(node)` removes a node and its children: `Stop` runs on their behaviours, and their bodies, lights, sounds, particles and widgets go with them. While they stop, nothing can be spawned under them: give debris another parent.
- `App.Prefabs.Despawn(instance)` does the same and keeps the nodes for the next `Spawn`, which gets them back as the prefab describes them, with new behaviour objects. `Prewarm(prefab, count)` reads the prefab with its meshes and materials and fills the pool ahead of time; sounds and particle textures still load at the first `Spawn`. `Unload(prefab)` forgets both. `Count`, `Pooled` and `Instances` report what is live and what waits.
- `App.Instantiate(node, position, rotation, parent)` copies a node of the scene with its children, components and script fields. Behaviours added with `App.AddBehaviour` are not copied.
- `App.Spawn(node, parent)` makes a node built in code live. `App.Prefabs.Register(name, node)` lets `Spawn` copy such a node by name.
- Spawning and destroying is safe inside any callback, collision and animation events included. A despawned instance gets new node IDs. To keep spawned instances in a save, see [Save games](SAVES.md#prefabs-spawned-at-runtime).
- `node.PrefabSource` is the prefab a node is an instance of, as its path under `Assets/`, or null. `node.IsPrefabInstance` tells the two apart, and `node.PrefabRoot` finds the instance around any of its nodes, such as the one a ray hit. They work for instances placed in the editor, spawned ones and copies, in exported games too. Variants and instances spawn with their overrides.
- Adding a node with `Node.Add` alone draws its mesh and lights, but creates no body, particles or behaviours. Use `App.Spawn` for those.
- What a script creates with `App.CreateMesh`, `App.CreateMaterial` and similar calls lives until the scene ends, so share it between instances instead of creating it in each `Start`. Stop the tweens a behaviour started in its `Stop`.

An export ships the prefabs that scripts name in a string literal, that an `[Asset(AssetKind.Prefab)]` field holds, or that `build.extraAssets` lists, with every asset they use. A name built at runtime is not found: add that prefab to `build.extraAssets`.

## Open multiple scenes

Open the scene menu above the hierarchy. Choose a scene to make it active, **New scene** to create one or **Set current as startup** to change the project default. Other open scenes keep their selection, history and local changes. Right-click a scene and choose **Open additively**, or choose **Show alongside active scene** for an open scene. **Ctrl+S** saves the active scene. **Save all scenes** saves changes across all open scenes.

The viewport shows the nodes of the additive scenes, lights included. Play and the exported player also load their components and behaviours. The active scene provides the camera, the terrain and the global settings. The scene files stay separate in the project. To start the same group from the CLI, pass `--additive Props,Lighting` to `edit` or `play`.

## Recover unsaved scenes after a crash

While you edit, the editor writes a recovery copy of each open scene that has unsaved changes. It writes one every 60 seconds, after 20 edits and before Play starts. It never writes during Play and never touches the scene file. Saving a scene, undoing back to its saved state or closing the editor removes the copy, also when you close with **Discard and close**.

If the editor crashed or was killed, **Recovery copies** opens with the project and lists the copies newer than their scene file, with both times.

- **Restore** opens the copy as an unsaved change that you can undo. The scene file changes when you save.
- **Show changes** lists the nodes and settings that differ from the scene file.
- **Discard** deletes the copy.
- **Decide later** keeps the copies. Open them again with **File → Recovery copies…**, which also shows copies older than their scene file.

A copy that cannot be read is reported in **Console** and never restored.

In **Preferences → General → Autosave**, turn recovery copies on or off, set the interval (5 to 3600 seconds) and the number of edits, and choose the folder. Copies go to `Library/Recovery` in the project by default. For another folder, enter an absolute path or one relative to the project, outside `Assets` and `Scenes`. The editor creates a subfolder there for each project. Copies already in the previous folder stay there. Git ignores the copies in either place. Automated runs with `--frames` neither write copies nor open the dialog.

From the CLI or MCP, list the copies and restore one while no editor has those changes open.

```powershell
& $editor call $project scene_recovery_list '{"compare":true}'
& $editor call $project scene_recovery_restore '{"scene":"Main"}'
& $editor call $project scene_recovery_discard '{"copy":"<copy>"}'
```

`scene_recovery_restore` writes the newest offered copy to the scene file and removes the copy. Pass `copy` to choose another one. If the scene file changed after the edits began, the command stops. Pass `"overwrite":true` to replace the file. Copies with `openInEditor` belong to a running editor and cannot be restored or discarded from the CLI.

## Use Git in the editor

Open **Source control** from the status bar. You can also show or hide the panel from **Inspector → Project**. The editor looks for `git` in `PATH`. If the project is outside a repository, click **Init repository**.

The panel shows the branch and the commits ahead of and behind the upstream known to Git. **Staged** lists the changes ready to commit, **Unstaged** those on disk and **Untracked** the new files. The symbols in the **Assets** and **Scenes** lists show the two codes for the index and the file on disk. `[?]` marks an untracked file and `[!]` a conflict.

- Select a file to see its diff. For JSON scenes with stable IDs, the diff lists the added, removed or changed nodes and the changed properties. On a conflict, or if the scene format prevents the comparison, the editor shows Git's diff.
- Use **Stage** to add a change to the index and **Unstage** to remove it. To commit the whole repository index, write a message and click **Commit**.
- Use **Discard** to restore the file on disk from the version in the index. On an untracked file, **Discard** deletes the file. Confirm the operation in the dialog. To also discard a change that is already staged, use **Unstage** first. Save the open scenes before you discard.
- Use **Pull** to update the branch with a fast-forward and **Push** to send the commits. Configure the remote, the upstream and the credentials with Git. The editor uses Git's credential helpers and graphical prompts and shows the output in **Console**. Save the open scenes before you pull.
- Use **History** to read up to 20 commits of the file. You can also open it with **Source control history** from the context menu of an asset or a scene.

`init` creates the `.gitignore` and `.gitattributes` templates for the project. The first excludes build outputs, caches and the editor's local layout. The second marks binary assets and suggests how to choose Git LFS for large files. Git LFS is optional.

### Register the scene merge driver

The driver compares the base, our version and their version. It uses IDs to track nodes even when they change parent. It merges independent JSON properties and treats each array of values as one unit. Save legacy scenes in the editor to make their IDs persistent.

1. Add this line to the project's `.gitattributes` and share it through Git.

   ```gitattributes
   *.scene.json merge=vultured-scene
   ```

2. Run these commands in each clone. Replace the path with the absolute path of your executable.

   ```powershell
   git config merge.vultured-scene.name 'Vultured scene merge'
   git config merge.vultured-scene.driver '"C:/Vultured/bin/Vultured.Editor.exe" merge-scene "%O" "%A" "%B" "%A"'
   ```

The direct command is `Vultured.Editor merge-scene <base> <ours> <theirs> <out>`. Git passes the three temporary files and uses our version as the destination. The command exits with code 0 after a successful merge. On a conflict it exits with code 1, lists the nodes and properties to review on stderr, and keeps our version's values in the scene for the conflicting properties. If the two hierarchies cannot be merged, it keeps our version of the scene in full. Git keeps the three versions in the index until resolution. Open the scene, resolve the reported conflicts and use **Stage** to record the result.

## Find and fix problems

The status bar shows how many problems the project has, and **Play blocked** when one of them stops Play from starting. Click the count, or open **View → Problems**, to list them by source:

| Group | What it lists | When an entry goes away |
| --- | --- | --- |
| **Scripts** | C# errors and warnings | The next compile does not report it |
| **Play** | Exceptions of the scripts and warnings about nodes, with the stack trace | You save the script it is in, or start Play again |
| **Reported by scripts** | What scripts pass to `App.Problems` | The script clears it, you save the script, or you start Play again |
| **Missing references** | Assets and behaviour types that a scene, prefab or material names but the project does not have | You restore the asset or remove the reference |
| **Scenes** | Scenes that do not load and components with invalid settings | You save the corrected scene |
| **Assets** | Files that do not import, tilesets, sounds and colour tables that cannot be read, and prefabs that do not load or have components with invalid settings | The file imports or can be read, or you save the corrected prefab |
| **Shaders** | Errors of [custom shaders](SHADERS.md) and their browser twins by line, and surface graphs that do not compile | The shader or the graph compiles |
| **Renderer** | Vulkan validation messages, with `--validation` | You clear it |

Click an entry to go to its cause. An entry with a file opens it at the line in your code editor. Otherwise the editor selects the node, opening its scene or prefab if needed, or the asset. A problem reported by a script selects its node, or opens the script if that node is not in the open scene. The selected entry shows its stack trace, and each frame opens its own line. Right-click for the other choices.

The editor checks the saved files when it opens and when a script, a scene or an asset changes on disk, but not during Play. Unsaved edits are checked when you save. **Check again** repeats everything. **Clear** empties the list; a problem that is still there returns with the next check. The list is kept in `Library/problems.json`, where a standalone `play` run replaces the entries of its scripts and of the last run.

### Choose the code editor

**Preferences → General → Code editor** chooses the program that opens scripts. **Automatic** takes the first one installed among Visual Studio, VS Code and Rider. **Custom command** runs any program: `{file}`, `{line}`, `{column}` and `{project}` are replaced, and quotes keep a path with spaces together, as in `"C:/My Tools/edit.exe" {file}:{line}`. The choice belongs to the user, not to the project, so a project you download cannot choose what runs.

### Report a problem from a script

`App.Problems.Report(message, node)` lists a problem that only the game can notice, such as a door without a key. It also writes the message to the log.

```csharp
public sealed class Door : Behaviour
{
    public Node? Key;

    public override void Start()
    {
        if (Key is null) App.Problems.Report("The door has no key.", Node, LogLevel.Error);
    }
}
```

- Without a node, the problem is about the node of the script that is running. Reporting the same message about the same node again adds to its count, so a call in `Update` gives one entry.
- `Report` returns a `ReportedProblem`. Change its `Message` or `Level` while the situation develops, and call `Clear()` when it is over. `App.Problems.All` lists the open ones and `App.Problems.Clear()` removes them all.
- The desktop and browser players have no panel. There the calls keep the same list and write to the log.

`samples/Sandbox/Scenes/FallWatch.cs` reports a node that fell out of the scene and takes the problem back when it returns.

## Read logs in the console

Click **Console** in the status bar, or the status message, to open the **Console** panel. Click the error or warning count to show just that level. The console collects `Log` messages since startup, including script compilation errors, behaviour exceptions in Play with their stack trace, and status bar messages. Logs still go to stderr as well.

- The **Info**, **Warnings** and **Errors** checkboxes show or hide a level and show how many messages of it the console holds.
- **Search** filters messages by text, case-insensitive.
- **Collapse** groups identical messages at the position of the first one and shows their count in parentheses.
- **Auto-scroll** follows new messages as long as you stay at the bottom of the list. **Clear** empties the console.
- Clicking a row shows the full message. In it, a line that names a place in a file, such as a stack frame or a compiler error, opens the file at that line when you click it. Right-clicking the row offers **Open in code editor** and **Copy message**.

The console keeps the last 1000 messages.

## Use Vultured features in a scene

| Feature | ImGui | CLI and MCP |
| --- | --- | --- |
| Sky and volumetric clouds | **Scene → Sky and clouds** | `environment_set` |
| Physical sky with time of day | **Scene → Sky and clouds** | Not available |
| Sun direction from the node's rotation, color and intensity | **+ Add → Light → Directional** | `node_add` with `primitive` `Directional light`, `component_set` with `directionalLight` |
| Point, spot and area lights with textures | **+ Add → Light** (Point, Spot, Area), **Object → Add component → Lighting**. Clear **Show plane** on an Area light to keep the illumination and hide the glowing rectangle. | `node_add` with `primitive` `Point light`, `Spot light` or `Area light`, `component_set` with `pointLight`, `spotLight` or `areaLight` (including `showPlane`, default `true`), `asset_import_image` |
| Shadows of point, spot and area lights | **Cast shadows** in the light's tab, then resolution, bias, normal bias, softness and near plane. Softness is the radius of the lamp in metres for point and spot lights, where 0 keeps a narrow edge, and a multiple of the rectangle's size for area lights. The scene's **Point, spot and area shadows** section sets how many lights have a shadow map, the distance and the sample quality. An area light casts its shadow from the centre of the rectangle, up to 65° from its axis; the back of a two-sided one has none | `component_set` with `castShadows`, `shadowResolution`, `shadowBias`, `shadowNormalBias`, `shadowSoftness` and `shadowNearPlane` |
| Main camera and secondary cameras | **+ Add → Camera**, **Camera** component (`Main`) | `node_add` with `primitive` `Camera`, `component_set` with `camera`, `camera_set` |
| HDR skybox, exposure, bloom, god rays, lens flare, post-processing, volumetric fog, GTAO and SSR | **Scene → Image and post-processing** | `presentation_set` |
| Tone mapping: **ACES** compresses bright light, **Neutral** shows colours from 0 to 1 as authored and clips brighter ones, and **AgX** keeps hues in place and fades bright saturated colours towards white, with **AgXPunchy** (more contrast and colour) and **AgXGolden** (warm and muted) as its looks. For unchanged colours set exposure to 1 and bloom to 0 too. From script, `Scene.Rendering.PostProcessing.ToneMapping` | **Scene → Image and post-processing → Tone mapping** | `presentation_set` with `toneMapping` |
| Automatic exposure and colour grading: contrast, saturation, temperature and tint, lift, gamma and gain, colour table (LUT) | **Scene → Image and post-processing** | `presentation_set` with `autoExposure`, `metering`, `minEv`, `maxEv`, `lift`, `gamma`, `gain`, `lut` and the others |
| Outlines, subsurface scattering and 3D text fog | **Scene → Image and post-processing** | Not available, `scene_inspect` shows them in `rendering` |
| Resolution, MSAA and VSync | **Project** | `project_configure` |
| The 2D scene view, see [Work in 2D](#work-in-2d) | The 2D button of the view bar and its menu, **Sprite order** in a node's menu | `scene_view` with `mode2D`, `project_configure` with `sceneView2D`, `sprite_pick`, `sprite_order_list`, `sprite_order`, `sprite_rect`, `outline_2d_edit` |
| Slicing images and making sprites from them, see [Sprites](SPRITES.md#cut-an-image-into-regions) | **Open Sprite slicer** on an image, dragging images or regions into the scene view | `sprite_slice`, `sprite_region_set`, `sprite_create`, `sprite_clip_edit`, `sprite_clip_sample` |
| Sprite rigs: bones, meshes, weights and clips of a character made of images, see [Sprite rigs](SPRITE_RIGS.md) | **Make a sprite rig** on an image, **New → Sprite rig**, **Edit → Rig editor…**, **Sprite rig** component | `sprite_rig_read`, `sprite_rig_set`, `sprite_rig_bone`, `sprite_rig_part`, `sprite_rig_mesh`, `sprite_rig_key`, `sprite_rig_create`, `component_set` with `spriteRig` |
| Sprite clips and the 2D camera, see [Sprites](SPRITES.md#animate-a-sprite) | **Sprite animator** and **Camera 2D** components, **Clips** in an image's import settings | `component_set` with `spriteAnimator` or `camera2D`, `sprite_clip_strip`, `asset_import_configure` with `sprites` |
| Sprites, sprite atlases and sorting layers, see [Sprites](SPRITES.md) | **+ Add → Sprite**, **Sprite** component, **Scene → Sprites**, **Project → Layers, tags, collision matrix and sprite sorting** | `component_set` with `sprite`, `sprite_atlas_set`, `sprite_regions`, `project_layers_set` with `sortingLayers`, `presentation_set` with `spriteSort` |
| Light channels and IES profiles, see [Light channels and IES profiles](LIGHT_CHANNELS.md) | **Light channels**, **Casts shadows from** and **Light profile (IES)** of a light, **Own light channels** of a **Mesh renderer**, **Scene → Fog light channels**, importing an `.ies` file | `component_set` with a light or `meshRenderer`, `presentation_set` with `fogLightChannels`, `asset_import_light_profile`, `light_profile_read` |
| Light beams in volumetric fog, see [Light beams](LIGHT_BEAMS.md) | **Cast shadows** and **Scattering in fog** of a point or spot light, **Scene → Fog light beams** | `component_set` with `fogScattering` of `pointLight` or `spotLight`, `presentation_set` with `fogBeams` |
| 2D lights and shadow casters, see [2D lights and shadows](LIGHTS2D.md) | **+ Add → Light → 2D point** and the other types, **Light 2D** and **Shadow caster 2D** components, **Scene → Sprites → Lit by** | `node_add` with `2D point light` and the others, `component_set` with `light2D` or `shadowCaster2D`, `presentation_set` with `spriteLighting` |
| Tilemaps, tilesets with auto-tiling and tile collision, see [Tilemaps](TILEMAPS.md) | **+ Add → Tilemap**, **Tilemap** component, **View → Tile palette**, **New → Tileset** | `component_set` with `tilemap`, `tileset_read`, `tileset_set`, `tileset_tile_set`, `tilemap_read`, `tilemap_set`, `tilemap_fill`, `tilemap_clear`, `tilemap_layer_set` |
| A node's mesh and material | **Object → Add component → Mesh renderer** | `component_set` with `meshRenderer` |
| Lit and Toon materials, textures and inverted hull outline | **Object → Add component → Surface material** | `component_set` with `material` |
| Texture painting through UVs | **Paintable surface** and **Texture paint** | `component_set` with `paint`, `surface_paint`, `scene_raycast` |
| Material layers over a mesh that scripts change at runtime | **Dynamic layers** | `component_set` with `dynamicLayers` |
| Particles and volumetric flames | **Particle emitter**, **Volumetric flame** | `component_set` with `particles` or `flame` |
| Ribbon trails that follow a node in Play | **Trail emitter** | `component_set` with `trail` |
| Sounds, streaming, mixer bus, occlusion and preview, see [Audio](AUDIO.md) | **Audio source**, **Assets** | `asset_import_audio`, `component_set` with `audio` |
| What a new player finds in the settings menu | **Project → Player options** | `project_options`, `project_options_set` |
| [Texture streaming](TEXTURE_STREAMING.md) | **Streaming**, **Streaming priority** and **Minimum mip** of an image, **Scene → Wait for textures (s)** | `asset_import_configure` with `streaming`, `streamingPriority` and `minimumMip`, `presentation_set` with `textureWaitSeconds` |
| [Quality tiers](QUALITY.md) and the tier each platform starts with | **Project → Quality** | `project_quality`, `project_quality_set` |
| How a web export behaves on [phones and sharp screens](WEB.md#phones-and-gamepads) | **Build settings**, target **Web** | `project_web`, `project_web_set` |
| Mixer buses, effects, ducking and snapshots | **View → Mixer** | `project_audio`, `project_audio_set` |
| Reverb and treble inside a volume | **Acoustic zone** | `component_set` with `acousticZone` |
| Model import settings, report, levels of detail, vertex colors and material variants, see [Models](MODELS.md) | **Assets → Asset**, **Material variant** on the object, **Vertex colors** on a material | `asset_model_report`, `asset_model_configure`, `asset_import_file`, `model_variant` |
| [glTF export](MODELS.md#export) of a selection, a prefab or a scene | **File → Export as glTF…**, node and prefab menus | `model_export` |
| Drop, scatter and snap objects onto surfaces | **Edit → Physics placement…**, **Shift+End**, **End** | `nodes_settle`, `nodes_scatter`, `node_snap_surface` |
| glTF skinning and animations | **Mesh Renderer**, **Animator** | `asset_model_inspect`, `asset_instantiate`, `asset_animation_events`, `component_set` with `meshRenderer` or `animator` |
| Hair, tails, straps and capes that swing, see [Animation](ANIMATION.md#spring-bones) | **Object → Add component → Spring bones** | `component_set` with `springBones` |
| Animation states, transitions and their parameters, live in Play too, see [Animator controllers](ANIMATOR_CONTROLLER.md) | **Edit → Animator…**, **Controller** on the Animator | `animator_controller_read`, `animator_controller_set`, `component_set` with `animator` |
| Shapes on the bones that say where a shot hit, see [Hitboxes](HITBOXES.md) | **Object → Add component → Hitboxes** | `component_set` with `hitboxes`, `hitbox_fit` |
| Cameras, viewports, monitors | **Camera** | `component_set` with `camera` |
| 3D text | **3D text** | `component_set` with `worldText` |
| Sea, river, pool, puddle and ripples | **Water**, **Ripple emitter** | `component_set` with `water` or `ripple` |
| Fog, light and sound below the surface, and the sun's light patterns under water, see [Underwater](UNDERWATER.md) | **Water → Underwater view and caustics** | `component_set` with `water`, for example `{"underwater":{"caustics":1}}` |
| Cloth and soft bodies | **Cloth**, **Soft body** | `component_set` with `cloth` or `softBody` |
| Liquid that pours, splashes and floats bodies | **Fluid**, **Scene → Fluids** | `component_set` with `fluid` |
| Layer names, tags and collision matrix | **Project** and the node inspector | `project_layers_set`, `node_labels_set` |
| PhysX bodies, colliders, joints and controllers | **Physics body**, **Physics joint**, **Character controller** | `component_set` with `body`, `joint`, `character` |
| Characters that fall, get up and flinch, see [Ragdolls](RAGDOLLS.md) | **Object → Add component → Ragdoll**, **Create a ragdoll** | `ragdoll_bones`, `ragdoll_create`, `ragdoll_read`, `ragdoll_set`; `component_set` with `characterRagdoll` |
| Clips that play on any humanoid character, see [Humanoid characters](HUMANOID.md) | **Create avatar** in the inspector of a model, the inspector of a `.avatar`, **Clip** of an Animator | `avatar_create`, `avatar_read`, `avatar_set`, `animation_library`, `animation_bake`; `component_set` with `animator.clip` |
| Bodies of several shapes, and meshes split into convex hulls, see [Compound colliders](COLLIDERS.md) | **Colliders**, **Fit to mesh** | `component_set` with `colliders`; `collider_list`, `collider_fit`, `collider_split` |
| Bodies, joints and a platformer character in 2D, see [2D physics](PHYSICS_2D.md) | **Rigid body 2D**, **Joint 2D**, **Character 2D**, **Scene → 2D physics** | `component_set` with `rigidBody2D`, `joint2D`, `character2D`; `physics_2d_set` |
| Objects that break into pieces, see [Breakable objects](BREAKABLES.md) | **Object → Add component → Breakable**, **Fracture mesh**, **Scene → Debris** | `mesh_fracture`, `fracture_info`, `debris_budget_set`; `component_set` with `breakable` |
| Footsteps, impact and slide sounds, particles and marks by material, see [Surface types](SURFACES.md) | **Assets → Surface type**, **Surface type** on bodies, colliders, tiles and terrain layers, **Scene → Surface effects** | `surface_type_set`, `surface_type_read`, `surface_effects_set` |
| Footprints, tyre tracks and other marks in soft ground, see [Ground marks](GROUND_MARKS.md) | **Scene → Ground marks**, **Takes ground marks** in the surface type, **Ground marks** in the Mesh renderer | `ground_marks_set`, `surface_type_set` with `marks`, `component_set` with `meshRenderer` |
| Ropes that hold and pull bodies, and wires that only sag, see [Cables](CABLES.md) | **Object → Add component → Cable** | `component_set` with `cable` |
| Wind, explosions, gravity, conveyors and drag in a volume | **Object → Add component → Force zone** | `component_set` with `forceZone` |
| Global wind, gusts and wind arrows | **Scene → Wind** | `environment_set` |
| A fan, a blast or a whirlwind | **Object → Add component → Wind zone** | `component_set` with `windZone` |
| Transparent meshes that cross, see [Transparency](TRANSPARENCY.md) | **Scene → Transparency** | `presentation_set` with `transparency` |
| Weather, its changes over time and its forecast, see [Weather](WEATHER.md) | **Assets → Weather profile**, **Scene → Weather and electricity** | `weather_profile_set`, `weather_set`, `weather_forecast` |
| Rain in the valley, snow on the peak | **Object → Add component → Weather region** | `component_set` with `weatherRegion` |
| Shadows of the clouds on the ground | **Scene → Sky and clouds** | `environment_set` |
| Rooms that reflect themselves instead of the sky, see [Reflections](REFLECTIONS.md) | **Reflection probe**, **Bake → Reflection probes** | `component_set` with `reflectionProbe`, `reflections_bake` |
| A different look in one part of the scene | **Object → Add component → Post volume** | `component_set` with `postVolume` |
| Bodies that float on water | **Water → Buoyancy**, **Physics body → Buoyancy density** | `component_set` with `water` or `body` |
| Four-wheeled vehicles with suspension, tires, transmission and keyboard or gamepad driving | **Vehicle** | `component_set` with `vehicle` |
| PhysX raycast, sweep, overlap and closest point | **Scene → PhysX queries** | `physics_query_defaults`, `physics_query` |
| Heightmap, terrain with up to 16 layers, holes, sculpting, edit layers, roads and rivers, LOD, grass and vegetation, see [Terrain layers, holes, sculpting, roads and rivers](TERRAIN.md) | **Scene → Terrain** | `terrain_set`, `terrain_paint`, `terrain_hole`, `terrain_layers`, `terrain_layer_add`, `terrain_layer_replace`, `terrain_layer_move`, `terrain_layer_remove`, `terrain_sculpt`, `terrain_heights_get`, `terrain_heights_set`, `terrain_heights_reset`, `terrain_edit_layers`, `terrain_edit_layer_add`, `terrain_edit_layer_set`, `terrain_edit_layer_move`, `terrain_edit_layer_remove`, `terrain_road_create`, `terrain_river_create`, `terrain_resize`, `terrain_heightmap_export`, `terrain_sample`, `asset_import_heightmap` |
| Splines, extrusion, deformation and paths for nodes or cameras | **Spline path**, **Spline follower** | `component_set` with `path` or `follower`, `spline_sample`, `spline_point_set`, `spline_point_add`, `spline_point_remove` |
| Virtual cameras, blends and camera shake, see [Virtual cameras](CAMERAS.md) | **Virtual camera**, **Camera shake source**, **Scene → Cameras** | `component_set` with `virtualCamera` or `cameraShakeSource`, `cameras_set` |
| What characters and machines decide, live in Play too, see [State machines and behaviour trees](LOGIC_GRAPHS.md) | **View → Logic graph**, **Object → Add component → State machine** or **Behaviour tree** | `logic_nodes`, `logic_graph_read`, `logic_graph_set`, `component_set` with `stateMachine` or `behaviourTree` |
| Conversations, subtitles and cutscenes, see [Dialogue, subtitles and cutscenes](DIALOGUE.md) | **View → Dialogue**, **Object → Add component → Dialogue**, **Subtitles** or **Cutscene** | `dialogue_read`, `dialogue_set`, `dialogue_keys`, `subtitles_read`, `component_set` with `dialogue`, `subtitles` or `cutscene` |
| Photo mode for the player, see [Photo mode, pictures and clips](PHOTO_MODE.md) | **Object → Add component → Photo mode** | `component_set` with `photoMode` |
| Looking back at the game, going on from an earlier moment, and saving movement as a clip, see [Rewind](REWIND.md) | The circle in the toolbar during Play | |
| Transform tweens, repeats, easing and curves | **Transform tween** | `component_set` with `tween` |
| In-game 2D GUI and hierarchical layouts | **UI widget**, **GUI layout** | `component_set` with `widget` |
| Texts in several languages and fonts, see [Languages and fonts](LOCALIZATION.md) | **Strings**, **Project → Localization**, **Text key** of a UI widget or World text | `strings_set`, `strings_import`, `project_localization_set` |
| GUI on a screen, keypad or sign in the scene, see [GUI in the world](WORLD_CANVAS.md) | **World canvas** | `component_set` with `worldCanvas` |

**Add component** opens a menu split into groups (Rendering, Effects, Physics, Animation, Navigation, Audio and video, UI) with a search field. The chosen entry is added to the node right away with default values, or with those of the [preset](#save-component-presets) chosen for new components, in a single undo step, and its accordion opens. An added **Ripple emitter** ripples the water under the node; a **Spline follower** added to a node without a spline points to the first spline in the scene; a **Nav agent** starts with its destination at the node's position. Entries the node cannot receive stay disabled and the tooltip explains why: component already present, surface already driven by Cloth, Soft body or Water, missing mesh, model, water or spline, body in conflict with Vehicle or Character controller, or the validation error of the default values.

The tab edits the component live, like the Transform: every field writes to the node as soon as it changes, with no **Apply**. A drag or a typed value is a single undo step, closed when you release the field. An invalid value is not written: the field keeps a red border with the typed value and the reason appears below it, until you fix it or the component changes some other way. The tab reads the node every frame, so it shows undo, redo, `component_set` changes from the CLI or MCP and script changes right away. Angles are in degrees and quantities with a unit show it in parentheses, for example `Width (m)`, `Lifetime min (s)`, `Cone angle (°)`; enum values are in sentence case (`First column`). Each component is an accordion: click its header, with icon and name, to collapse or expand it. The editor remembers per type which accordions you collapsed, so a collapsed Mesh renderer stays collapsed on every node as long as the editor stays open. **Remove component**, in the **⋯** menu on the right of the header, removes the component. Accordions follow the group order and **Add component** sits below the last one. The CLI and MCP expose types, fields and default values through `component_types`. `component_set` accepts partial changes and `component_remove` removes a component; both take one `nodeId` or a list of `nodeIds`. Look up node IDs and light indices in `scene_inspect`.

For a point light cookie, assign six square images of the same size in the order **+X, −X, +Y, −Y, +Z, −Z**. For spatial audio, use a 16-bit mono PCM WAV or a compressed file. Create a procedural terrain with **Add terrain** or import a grayscale PNG or 16-bit RAW heightmap. Physics in Play and in the player uses the native DLL produced by `tools/build-physx.ps1`.

### Edit several objects at once

Select several objects to edit them together in the **Object** tab. It shows the values of the active object, the last one you selected, and the components and C# behaviours that every selected object has. A line below them names the ones that only some objects have.

- A field with a dash (—) holds different values. In a vector, each axis has its own dash.
- Any change writes to every selected object, and a whole drag is one undo step. Changing one axis of a vector leaves the other axes of each object as they were. A color or a rotation of a component is written whole.
- To give every object the value of the active one, right-click the field and choose **Use the value of …**. Typing or picking that same value works too, except in vectors. A list that differs, such as animation layers, shows one button for this instead of its editor.
- A value that one of the objects refuses is written to none of them. The message below the field names the object.
- **Add component**, **Remove component**, tags, render layers, **Baking**, behaviours and their fields apply to every selected object. **Add component** skips the objects that already have the component.
- The object name, animation preview, collider handles and texture painting need a single object.

### Copy and paste values

- **Copy values** and **Paste values** in the **⋯** menu of a component or a behaviour copy all its values onto the same component or behaviour of the selected objects. To attach it to objects without it, choose **Paste … as new** at the top of the **Add** menu.
- Right-click a field for **Copy value** and **Paste value**. A value fits any field of the same kind: a color fits other colors, a number other numbers. Text, assets and enums fit only the same kind of field.
- The **⋯** menu of **Transform** copies, pastes and resets the local position, rotation and scale. Right-click one of the three rows to copy or paste only that one.

The values go through the system clipboard as text, so you can paste them in another editor window. Each paste is one undo step.

### Save component presets

A preset keeps the values of one component under a name, as a `.preset.json` file in `Assets/Presets`. You can commit it, rename it and move it like any other asset. Moving an asset updates the presets that use it.

1. In the **⋯** menu of a component, choose **Save as preset…** and enter a name. A name that exists asks to replace that preset.
2. Select one or more objects and choose **Apply preset** in the same menu. You can also double-click the preset in **Assets**, or select it there and press **Apply to selection**. These two attach the component to the objects without it.
3. To start every new component of that type with a preset, turn on **Default for new ones** when you save it, or choose it under **New components start with**. **Built-in values** goes back to the engine's defaults.

Applying a preset copies its values: a later change to the preset does not reach the objects. References to other nodes are not saved in a preset, and an object keeps the ones it has. If the default preset does not fit an object, the component gets the built-in values and the log says why. The default also applies to `component_set` on a node without the component. Entries of the hierarchy's **Add** menu, such as **Point light**, use their own values.

```powershell
& $editor call $project component_set '{"scene":"Main","nodeIds":["<id>","<id>"],"component":"pointLight","settings":{"intensity":12}}'
& $editor call $project preset_save '{"scene":"Main","nodeId":"<id>","component":"pointLight","name":"Street lamp","default":true}'
& $editor call $project preset_list '{"component":"pointLight"}'
& $editor call $project preset_apply '{"scene":"Main","nodeIds":["<id>","<id>"],"preset":"Street lamp"}'
& $editor call $project preset_default '{"component":"pointLight"}'
```

`preset_save` refuses an existing name unless you pass `"overwrite":true`. `preset_default` without `preset` goes back to the built-in values. A command with `nodeIds` changes all the nodes or none.

### Work with components and previews

- On the root node of a glTF model, add **Animator**, choose the file in **Asset** and a name in **Clip**. In Edit mode the preview poses only the skins; animated nodes move in Play. Scrub the channel timeline or use **Play preview**. Blend spaces, layers with bone masks, animation events, root motion and constraints (inverse kinematics, look-at, foot placement) are on the same card: see [Animation](ANIMATION.md). The chosen clip and the settings are saved in the node as soon as they change. The **Transform tween** and **Trail emitter** graph lets you drag the keys. **Dope sheet** shows only their position in time.
- In **Camera**, set **Viewport** as `x, y, width, height` in normalized units. Leave the output size at zero for an on-screen view. For a monitor, assign two positive dimensions and a mesh node in **Monitor node**. Use **Play** to see the result.
- A node with a mesh has the **Mesh renderer** component. Choose a primitive in **Mesh** and a built-in material or a `.material.json` file in **Material**. Mesh and material show the asset name, for example `Cube (built-in)` or `Materials/brass`. **Ray mask** chooses the mesh's ray tracing groups: with **Nothing** the mesh is excluded from ray tracing effects. The scene uses the same groups in **Ray tracing → Ray visibility mask**. If Cloth, Soft body, Water with Mesh shape or a Spline path generates the mesh, the Mesh renderer header says so in parentheses. Double-click a material in **Assets** to assign it to the selected nodes; the status bar confirms the assignment or asks you to select a node. Primitives added from the hierarchy and glTF models already have the component. A **Spline path** with geometry adds an empty Mesh renderer and generates its mesh. In Play, if a script draws a mesh created with `App.CreateMesh`, the Mesh renderer tab shows its vertices, triangles and usage (static or dynamic). Meshes that scripts save with `App.SaveMeshAsset` appear in **Assets** when Play stops, and you assign them like any glTF model.
- Add **Water** to a node to give it water at the level of its Y. The **Ocean**, **River**, **Pool** and **Puddle** buttons of the tab set shape and waves in one step. **Shape** chooses Infinite (to the horizon), Rectangle, Circle or Mesh (the node's mesh, for example a spline's); **Wave model** chooses Ocean, Flow or Still, and the tab shows only the fields of the chosen model. **Flow along** makes flowing water on a mesh run along its V, as the river of a [terrain](TERRAIN.md#roads-and-rivers) does; without a flow map and a normal map it gets small ripples. In the view, rectangle and circle show the water outline and infinite water shows the ripple square; drag the node to move the water and raise its level. **Rain ripples** lets the scene's rain ripple still or flowing water wherever nothing shelters it. For still or flowing water, **Shore blend (m)** fades the water into the terrain where it is shallower than this value, **Wet shore (m)** wets the surrounding terrain up to this height above the level, **Screen reflections** mirrors the scene when the scene has screen space reflections on, and **Roughness** sets the sharpness of the reflection. The **Puddle** button sets all of them for a puddle. Add **Ripple emitter** on or above the water: with **Water node** set to "Water under this node" it ripples the water under the emitter, otherwise the water of the chosen node. The emitter's circle in the view shows the radius. **Underwater view and caustics** holds what a camera sees and hears below the surface, and the light patterns on what lies under it: see [Underwater](UNDERWATER.md).
- Add **Dynamic layers** (Rendering group) to a node with a mesh to stack up to five material layers over the material it already draws, each with its own texture that scripts change in Play through `App.GetDynamicLayers(node)`. **Resolution (texels)** sets the side of every layer texture (64–2048) and **UV set** chooses the texture coordinates they follow (**Auto** picks UV0 when it is a unique unwrap, otherwise the lightmap set). Open **Layers** to edit the list: each layer is a folding section with **Name**, **Color**, an optional **Texture** from Assets (**Tiling** appears once a texture is set), **Roughness**, **Metallic**, **Opacity** and **Coverage**, the share of the surface the layer covers at start. **Pattern** spreads that coverage evenly (**Uniform**) or in seeded patches (**Splotches**, which shows **Seed** and **Pattern scale**). **Move up** and **Move down** change the blend order (the last layer is on top), **Remove layer** deletes one and **Add layer** appends one. The view shows the starting coverage outside Play. The card refuses a resolution out of range, more than five layers, a colour that is not finite and nonnegative, and a texture that is not an image in Assets. What scripts change is not saved with the scene.
- Add **Fluid** (Physics group) to a node for liquid simulated as particles. With **Fill** set to Box the liquid starts as a block of **Size (m)** around the node: the editor shows it at rest outside Play, and in Play it falls, flows around the colliders of Physics bodies and pushes dynamic bodies, which float with **Buoyancy**. A positive **Emission rate (particles/s)** pours a stream along the node's local −Z, like a tap; **Emission radius** and **Emission speed** appear only then. **Particle radius (m)** sets the detail and the cost: halving it multiplies the particle count of a box by eight, and the card refuses a box that holds more than **Max particles**. Particles that leave the **Kill box (m)**, a half-size around the node, or live longer than **Lifetime (s)** are removed. **Tint**, **Absorption (1/m)**, **Refraction index**, **Roughness** and **Foam** set the look: the liquid darkens towards the tint as it gets deeper and foams where it is thin and fast. In the view, the Fill box and the pouring direction are outlined, and the selected node also shows its kill box. **Scene → Fluids** sets the simulation for the whole scene (**Simulate liquid**, **Substeps**, **Iterations**, **Gravity**, the scene-wide **Max particles**) and the drawn surface: **Surface smoothing (radii)** melts the particles into one surface (0 shows them as spheres) and **Smoothing passes** repeats the filter. Liquid is drawn in the scene view, the game view and camera views, not in mirrors or planar reflections, and not on the web.
- **Physics body** shows its motion settings when **Motion** is Dynamic or Kinematic. Set **Collision detection** to Continuous for bullets and thrown props that pass through thin walls; Speculative costs less and also works on kinematic bodies, but a body can react to a surface it only passes close to. **Lock position** and **Lock rotation** stop motion along or about the world's X, Y and Z axes: lock Z position and X and Y rotation to keep a body in a plane. **Gravity scale** 0 turns gravity off. **Max speed** and **Max spin** at 0 mean no limit. **Start asleep** leaves the body still until something touches it, and **Sleep threshold** at 0 keeps it from ever falling asleep. Turn on **Override centre of mass** or **Override inertia** to replace the values derived from the shape. `component_set` takes several locks in one string, such as `"lockedAxes": "PositionZ, RotationX"`. Scripts change the same settings on `App.GetBody(node)`.
- Add **Virtual camera** (Rendering group) to an empty node for a shot the main camera takes in Play. **Body** chooses where it stands: at its node, following a node, orbiting it, in its head or on a dolly. **Look at** and the two zones aim it. The enabled one with the highest **Priority** is live, and **Scene → Cameras** sets the blends and the size of shakes. Select the node to see the lens, the rig and the zones in the scene view. Add **Camera shake source** where an explosion or a landing should shake the picture.
- Add **Force zone** (Physics group) to a node for a volume that pushes what is inside it. **Shape** is a box, a sphere or a capsule along the node's Y axis; the viewport draws it with arrows for its direction. **Mode** picks the push: Wind along **Direction** and Radial away from the centre (towards it with a negative **Strength**) accelerate in m/s², up to **Max speed** when it is not 0; Gravity and Gravity well replace the scene's gravity; Drag slows movement and spin; Conveyor makes the static and kinematic bodies inside the zone carry what rests on them at **Strength** in m/s, so the zone has to enclose the belt's surface. **Falloff** scales the strength from the centre (0) to the edge (1). Untick bodies, characters or particles to leave them alone, and choose which bodies with **Body layers**. Zones that overlap add up. In Wind mode, **Follow the scene's wind** pushes along the wind of the place, up to its speed.
- Add **Cable** (Physics group) to a node for a rope or a wire between two points. The node is the start; drag the round handle in the viewport to move the end, or choose the nodes that hold them. The viewport shows the cable at rest. Its tube is drawn with the material of the Mesh renderer that comes with it. See [Cables](CABLES.md).
- Add **Wind zone** (Physics group) to a node for a fan, a blast or a whirlwind: air that bends grass and plants, blows cloth and carries particles inside a volume. **Mode** chooses a box that blows along **Direction**, a sphere that blows away from its centre or a cylinder that circles the node's Y axis; the viewport draws it with arrows. **Strength** is the speed in m/s. **Scene → Wind** sets the global wind, its gusts and turbulence, and **Show wind arrows** draws the wind while you edit and play. Cloth and particles feel the global wind too when you tick **Feel the global wind**. See [WIND.md](WIND.md).
- Add **Weather region** (Effects group) to a node for a place with a weather of its own while the scene has weather. **Weather profile** is a preset or a `.weather` asset; **Blend distance** fades it into the weather around it, and the viewport draws both. See [WEATHER.md](WEATHER.md).
- Add **Post volume** (Rendering group) to a node to change the scene's image settings while the camera is in or near it. **Shape** is Global (everywhere), a box or a sphere; a box follows the node's position, rotation and scale. The viewport draws the shape and, around it, the edge of the **Blend distance**, over which the look fades in. Tick a setting to override it: it starts from the scene's value, and the settings you leave unticked keep coming from the scene. Volumes apply from the lowest **Priority** to the highest, each one over the result of those before it, and **Weight** scales how much a volume counts. Numbers and colours blend; switches and choices such as tone mapping change at half weight. The Scene View shows the volumes around its own camera.
- **Automatic exposure** measures the picture and brings its brightness to middle grey, as an eye or a camera does. **Metering** counts the centre more or the whole picture alike. **Min EV** and **Max EV** limit the brightness it adapts to, where 0 is middle grey at exposure 1 and each step doubles the light; a higher Min EV keeps dark rooms dark. **Exposure compensation** adds stops on top, and the two speeds set how fast it follows a brighter or a darker picture. **Exposure** still multiplies the result.
- A **colour table** (LUT) is a PNG strip of N tiles of N × N pixels, up to 64: red grows to the right in a tile, green downwards and blue from tile to tile. Grade a neutral strip in an image editor together with a screenshot, then assign it. Import it with **Lossless**, because block compression changes its colours.
- Dynamic bodies float on **Water** while its **Buoyancy** is on, which is the default. A body sinks as deep as its mass over its volume compared to **Water density** says. An authored body weighs 1 kg unless you set **Mass**, so set **Buoyancy density (kg/m³)** on the Physics body to choose the waterline without changing the mass: 500 floats half under, above 1000 sinks. **Linear drag** and **Angular drag** calm the bobbing, and **Current speed** with **Current direction** carries what floats.
- Add **Cloth** or **Soft body** to an empty node. The node's world pose sets the initial state. Cloth starts on the local XZ plane. For a flag, rotate it and fix the edge with **Pin**. When PhysX bodies are present, the deformable world uses their shapes. In Play the simulated surface replaces the mesh of the node's **Mesh renderer** and uses its material; the node stays the same in the hierarchy. If the node has no Mesh renderer, Play adds an empty one and uses the component's color. The Mesh renderer inspector shows which component drives the mesh.
- Open **GUI layout** from the inspector of a node with **UI widget**, or from **View**. Change the test resolution and click a rectangle to select the widget. Edit sizes, margins and anchors. For the full look of the widgets, open the scene in **Play**.
- Add **World canvas** (UI group) to a node to draw the UI widgets below it on an object, such as a screen, a keypad or a sign. The viewport shows it with its widgets, its edge and, while it is selected, how far away the player can use it. See [GUI on objects in the world](WORLD_CANVAS.md).
- Select a sound in **Assets** or use **Preview audio** on the component. The component's preview uses the tab's volume and pitch and plays the sound without spatial attenuation.
- Open **Project → Layers, tags and collision matrix**. Name every slot you use, write one tag per line and configure the pairs in **Allowed pairs**. Save. Assign the tag and the rendering layers on the node, and the physics layer in **Physics body**. The saved matrix applies to the next **Play** and to the exported player.

## Add a C# behaviour

Scripts are `.cs` files in any folder under `Assets/`, and they appear in the **Assets** panel like the other files. In the **Assets** panel, open a folder, press **New** (or right-click an empty area), type `Rotate` and choose **C# behaviour**. The file `Rotate.cs` is created in the open folder and contains a `Rotate` class, in the [namespace of the project](#project-templates), that rotates the node it runs on. The editor compiles it right away. Double-click a script to open it in the IDE: Visual Studio if it is installed, otherwise VS Code with the project folder. The same command is in the script's right-click menu, together with **Rename**, **Delete** and **Source control history**. To move a script, drag it onto a folder in the tree: the class does not change, so the nodes that use it keep doing so. **Rename** also renames the class and its constructors in the file, and the type in every saved scene and prefab that uses it. Save an open scene that uses the script first: the rename reads it again. Other scripts that name the class keep the old name, and the status bar lists them. The file name is also the class name, so two scripts with the same name cannot exist in the project, not even in different folders. The CLI and MCP use paths relative to the project, such as `Assets/Scripts/Rotate.cs` or `Assets/Enemies/Zombie/Zombie.cs`: `script_create` accepts `folder` (for example `Assets/Enemies/Zombie`, default `Assets/Scripts`), `script_move` moves or renames, with the scripts that still have the old name in `namedIn`, and `script_delete` deletes.

To attach a script to a node, drag it from the **Assets** panel onto the node in the hierarchy or onto the **Add behaviour** button in the inspector. Alternatively, select the node, press **Add behaviour** in the **C# behaviours** section and choose `Rotate`: the menu lists the compiled types, with a search field, and disables those already on the node. You can also select the script and use **Attach to selection** in the **Asset** tab of the inspector or in the right-click menu. Dragging and **Attach to selection** use the class with the same name as the file, as in Unity. Each behaviour on the node is an accordion like the components: the class name, and below it the full type and the script file. The **⋯** menu offers **Edit script**, which opens the file in the IDE like double-clicking in the **Assets** panel, and **Remove behaviour**, which **Undo** reverts like **Remove component**. Double-clicking the header also opens the script. The editor finds the file from the class name; if no file under `Assets/` has that name, **Edit script** stays disabled. The collapsed or expanded state belongs to the type and applies to all nodes as long as the editor stays open. From a script or from MCP, `script_bind` with `attached: false` removes a behaviour with the same operation. **Compile**, at the bottom of the **Add behaviour** menu and in a script's **Asset** tab, shows the compilation errors or updates the available types. The editor also compiles when you save, rename or delete a C# file under `Assets/`. Changes to the other files in `Assets/` do not start a compilation. Turn off **Compile C# on save** in **Preferences** to compile only on demand. Errors and results appear in the console.

Press **Play** or **Ctrl+P** to compile the sources and start a copy of the scene. The editor camera appears in **Scene**, and the game camera and its interface appear in **App**. Drag the divider to resize the two views. Click **App** to give focus to the game. A game can capture the cursor only while **App** has focus. Press **Shift+F1** to release the cursor and return to the editor interface without stopping Play. Scripts cannot intercept this key. Click **App** again to give the cursor back to the game. While the game holds the cursor, the status bar reminds you of the key, and a click outside **App** stays with the game. **Stop** always gives the normal cursor back to the editor, whatever the script asked for. You can change the key in **Preferences → Shortcuts → Release cursor**. **Pause** or **Ctrl+Shift+P** suspends the simulation. While paused, **Step** or **Ctrl+Alt+P** runs one 1/60 s frame, and **Step fixed** or **Ctrl+Shift+Alt+P** runs one step of physics and `FixedUpdate`. **Stop** or **Ctrl+P** returns to the scene being edited. The circle beside **Step** records the game: drag in its timeline to look back, go on from an earlier moment, or save the selection as an animation clip. See [Rewind, replay and motion recording](REWIND.md#in-the-editor).

### Tune the running game

During Play, **Hierarchy** and **Inspector** show the running scene, with the nodes that scripts spawned and the values the game has right now. What you change applies to the game at once: transforms, with the fields or the gizmo, components, script fields, lights, and the environment, rendering and post-processing in the **Scene** tab. With several scenes running, choose one in the list at the top of the hierarchy. **Edit material** in a **Mesh renderer** opens the shared material, and every object that uses it follows.

The scene file does not change. The editor remembers what you changed, and a bar marks each field. What the game changed by itself is not in that list. When you press **Stop**, the editor lists your changes with the old and new values:

- Untick the ones you do not want and press **Keep**. They go into the edited scene as one undo step, and you save as usual. **Discard all** drops them.
- Nodes are found by their ID. A change on a prefab instance becomes an override of that instance.
- A node that a script spawned is offered whole, as a new node of the scene.
- Materials are written to their files at once. **Undo** does not bring those back.

To keep a value without the list, right-click the field and choose **Keep after Stop**. **Changes**, above the **App** view, shows the same list during Play: tick a line to keep it. Either way the editor keeps the value you set, not one the game writes later.

Above the **App** view you also find:

- **Time scale**, from 0 to 2. It is the `TimeScale` that scripts see, so a script can still change it.
- The camera button, or **F8**, which shows **App** through a free camera that starts where the game's camera is. Hold the right button and use **WASD**, **Q** and **E**, as in the scene view. The game goes on with its own camera. Press **F8** again to go back to it.

Limits to know about:

- A script, animation, tween or simulation that writes a value every frame overwrites your edit. Pause first, or change the setting that drives it.
- Changing the clip, controller or layers of an Animator starts it again.
- Another custom shader or graph on a material, or other maps than the albedo, show the next time you start Play.
- To add, delete or move objects in the hierarchy, attach scripts, or edit the terrain, the timeline and the project settings, stop Play.

From the command line, see [Tune a running game](#tune-a-running-game).

Press **F11**, or the button to the right of **Step fixed**, to make **App** fill the whole editor window during Play: the panels disappear and the **Scene** view is not drawn. The game receives keyboard, mouse and cursor capture as in **App**; **Shift+F1** releases the cursor here too. To return to the layout, press **F11** again or the button at the top right, which appears when the pointer is free and near the top edge. **Esc** stays with the game. **Stop** always exits full-window mode. You can change the key in **Preferences → Shortcuts → Game fullscreen**. To have the game on the whole monitor, maximize the editor window.

A behaviour derives from `Vultured.Behaviour` and has a public parameterless constructor. Every callback is optional: `Start()`, `Update(Vultured.Time)`, `Stop()` and those in [Lifecycle, collisions and timers](#lifecycle-collisions-and-timers). Use `Node` to access the object, `Scene` for the running scene and `Input` for keyboard, mouse and controllers through Silk.NET. The runtime loads a new assembly on every Play. To apply a code change during Play, stop and restart the simulation.

### Lifecycle, collisions and timers

Each frame runs in this order:

1. Timers that are due and methods that wait continue.
2. `Update(time)` runs on every script.
3. For each physics step (1/60 s, so none, one or several per frame): `FixedUpdate(time)` runs on every script, physics advances, and the collision and trigger callbacks run.
4. `LateUpdate(time)` runs on every script, when physics, animation and its constraints have moved the nodes. A camera that follows a node belongs here.

A node cannot be disabled, only hidden with `Visible`, and the scripts of a hidden node keep running. There is therefore no `OnEnable` or `OnDisable`.

**Collisions.** `OnCollisionEnter`, `OnCollisionStay` and `OnCollisionExit` receive a `Collision` with the `Other` node, the `Contacts`, and their total `Point`, `Normal` (towards this node) and `Impulse`. `OnTriggerEnter` and `OnTriggerExit` receive the other node; tick **Trigger** on the Physics body of the zone. The scripts of both nodes get the callbacks, at most once per pair and step, and every enter gets one exit, also when the other body is destroyed. [2D physics](PHYSICS_2D.md) calls the same methods.

**Post volumes and exposure.** `Scene.CreatePostVolume(name, position, settings)` adds a node with a volume, and `App.GetPostVolume(node)` returns it: assign its `Settings` to change the overrides or the weight, or `LutTexture` to use a colour table made at runtime with `ColorLut.Create`. A `null` setting is not overridden. `App.GetBlendedPost()` returns the settings the main camera sees after the blend, and `App.GetBlendedPost(position)` those of another place. `Scene.ExposureMeter` reads the measured `Ev` and the `Stops` applied; call its `Reset()` on a camera cut to skip the adaptation. The scene's own values are in `Scene.Rendering`.

```csharp
public override void Start()
{
    var cave = Scene.CreatePostVolume("Cave", new(0, 2, -20), new()
    {
        Shape = PostVolumeShape.Box, Size = new(12, 6, 12), BlendDistance = 3,
        AutoExposure = true, Saturation = 0.7f, Gain = new(0.9f, 1, 1.1f),
    });
    _volume = App.GetPostVolume(cave);
}

public void Flood() => _volume!.Settings = _volume.Settings with { FogDensity = 0.08f };
```

**Forces.** `App.GetForceZone(node)` returns the node's zone: assign its `Settings` to change it, or `Node.Components` to add and remove it. `App.Explode(position, radius, impulse)` pushes the dynamic bodies and characters around a point once, less towards the edge, and returns how many it reached. The impulse is in N·s, so light bodies fly further; pass `layerMask` to choose the bodies and `lineOfSight: true` to spare those behind a static or kinematic body. `CharacterController.Push(velocityChange)` throws one character. `App.GetWater(node)` changes the water's `Density`, drags and `CurrentSpeed`, and `PhysicsBody.BuoyancyDensity` how deep one body floats:

**Cables.** `Scene.CreateCable(name, start, end, settings, material)` hangs a cable and `App.GetCable(node)` returns it: `Length` winds it in or out, `Attach`, `AttachAt` and `Detach` change what holds its ends, `Cut` makes two of it, `Pin` holds a point, and `Tension` and `Points` read it. See [CABLES.md](CABLES.md).

**Wind.** `Scene.Wind.At(position)` returns the air's velocity in m/s, with the global wind, its gusts and every Wind zone. `Scene.Wind.Velocity` and `Scene.Wind.Settings` change the global wind, `Scene.CreateWindZone(name, position, settings)` adds a zone on a node and `App.GetWindZone(node)` returns it. See [WIND.md](WIND.md).

**GUI in the world.** `Scene.CreateWorldCanvas(name, position, settings)` adds a canvas and `App.GetWorldCanvas(node)` returns it: `Show` and `Gui` fill it, `Lock` and `Release` give it the keys and the gamepad, and `PointerEntered`, `Pressed` and `LockChanged` report what the player does. `App.WorldUi.Point(ray, pressed)` points at the canvases from a hand or a tool. See [WORLD_CANVAS.md](WORLD_CANVAS.md).

**Weather.** `Scene.Weather.SetProfile(name, seconds)` blends to a preset, a `.weather` asset or a registered profile, `Queue` adds the next one, `Schedule` and `Forecast(seconds)` plan ahead, and `Changing`, `Changed` and `RegionChanged` tell what happens. `Scene.CreateWeatherRegion(name, position, settings)` adds a region on a node and `App.GetWeatherRegion(node)` returns it. `Scene.Lighting.CloudShadowStrength` and `CloudShadowSoftness` set the shadows of the clouds. See [WEATHER.md](WEATHER.md).

```csharp
public override void FixedUpdate(Time time)
{
    var hull = App.GetBody(Node)!;
    var steer = App.Input.Vector("Steer");
    var forward = Vector3.Transform(-Vector3.UnitZ, hull.Rotation);
    var push = Vector3.Transform(forward, Quaternion.CreateFromAxisAngle(Vector3.UnitY, steer.X * 0.45f));
    // Three metres per second squared at the stern: throttle and rudder in one push.
    hull.ApplyImpulseAt(push * (steer.Y * 3 * hull.Mass * time.Delta), hull.Position - forward * 1.5f);
}
```

- One of the two must move: a dynamic body or a character for a collision, and a kinematic body too for a trigger.
- Bodies at rest stop reporting `OnCollisionStay` once they sleep.
- Contacts of a character carry no impulse, and two characters do not report each other.
- A body that a script creates belongs to no node until the script sets `body.Tag = node`. `Other` is null for such a body and for the terrain.

**Timers and waits.** They need no thread, and they end when the behaviour stops:

```csharp
public sealed class Door : Behaviour
{
    private bool _opened;

    public override async void Start()
    {
        await App.Until(() => _opened);
        for (var i = 0; i < 3; i++)
        {
            Node.Visible = !Node.Visible;
            await App.Delay(0.5);
        }
        App.After(5, () => Node.Visible = true);
    }

    public override void OnTriggerEnter(Node other) => _opened = true;
}
```

- `App.After(seconds, action)` calls once and `App.Every(seconds, action)` repeats. Both return a `GameTimer` with `Cancel()`.
- `await App.Delay(seconds)`, `await App.NextFrame()` and `await App.Until(condition)` continue in the game loop, before `Update`. Any other `await` in a script also continues there. When the behaviour stops, the wait throws `OperationCanceledException`, so `finally` blocks run and the method ends.
- Never block with `.Wait()` or `.Result`: the game loop would wait for itself.

**Time scale.** `App.Time.Scale` is 1 at normal speed, 0.25 in slow motion and 0 in a pause. It scales physics, `FixedUpdate`, animation, tweens, particles, trails, water, fluids, cloth, navigation, weather, the time of day and timers. `Update`, `LateUpdate`, the GUI, input, sound and video keep their pace. Use `time.UnscaledDelta` for what moves during a pause, and `unscaled: true` for a timer or a delay in real time. The scale stays across scene loads until a script changes it.

The **Launch sequence** station in the Sandbox `scripting` scene (`samples/Sandbox/Scenes/LifecycleStation.cs`) uses all of this. Press **Y** for slow motion and pause.

### Script fields

The inspector shows the public fields and properties of a behaviour under its name, so two nodes can use one script with different values. The values are saved in the scene and set before `Start()` in Play, in the desktop player and in the browser.

```csharp
public enum BladeStyle { Slats, Paddles }

public sealed class Pinwheel : Behaviour
{
    [Header("Look"), Color] public Vector3 Tint = new(1, 0.8f, 0.1f);
    [Range(2, 12)] public int Blades = 4;
    public BladeStyle Style;
    [Asset(AssetKind.Texture)] public string? Skin;
    [Header("Motion"), Tooltip("Degrees per second.")] public float Speed = 90;
    public Node? Facing;
    [SerializeField] private int _seed = 5;
    [HideInInspector] public float Angle;
}
```

- The supported types are `bool`, `int`, `float`, `double`, `string`, enums, `Vector2`, `Vector3`, `Vector4`, `Quaternion` (edited as degrees) and `Node`. Fields of other types, `readonly` fields and properties without a public getter and setter are not shown.
- `[Color]` edits a `Vector3` or `Vector4` as a colour. `[Asset(kind)]` gives a `string` a picker for textures, materials, models, audio or prefabs; the script receives the path under `Assets/`, and renaming the asset in the editor updates it. `[Range]`, `[Tooltip]` and `[Header]` change how a field looks, `[HideInInspector]` hides it and `[SerializeField]` adds a private field. The inspector and the CLI refuse a new value outside `[Range]`; a value the scene already holds, for example from before the range was added, stays in use until you edit it.
- The value in the script is the default. The scene saves only the values that differ, marked with a dot, so changing a default in the code reaches every node that did not override it. Right-click a label and choose **Reset to script default** to remove a saved value, or use **Reset fields to script defaults** in the behaviour's menu.
- When a field is renamed or changes to an incompatible type, the scene still loads. The old value stays in the file but is not applied, and the editor and the player log a warning. The inspector lists such values and removes them with **Remove unused values**. Restoring the old name brings the value back.
- A prefab instance overrides each field on its own, like the fields of a component.

From a script, `App.AddBehaviour<Pinwheel>(node, wheel => wheel.Speed = 200)` sets fields before `Start()`. `node.SetBehaviourField<Pinwheel>("Speed", 200f)` changes the value saved on the node, which applies the next time the behaviour starts, and `node.GetBehaviourField<Pinwheel>("Speed")` reads it. To change a running behaviour, set the field on `App.GetBehaviour<Pinwheel>(node)`.

### Input actions

`App.Input` reads named actions from the keyboard, mouse, gamepads and touch, and lets the player rebind them. See [Input actions](INPUT.md).

### Window and display

`App.Window` changes the game's window: fullscreen, size, monitor, VSync, frame-rate cap and title, and quits the game. The **Project** tab of the inspector sets the defaults. See [Window and display](WINDOW.md).

### Settings menu and accessibility

`App.SettingsMenu.Open()` shows a ready-made settings screen, and the UI widget kind **SettingsButton** opens it without a script. `App.Options` holds the player's text size, contrast, colour filter, quality and sensitivity. **Player options** in the **Project** tab sets the defaults. See [Settings menu and accessibility](PLAYER_SETTINGS.md). `App.Quality` chooses a [quality tier](QUALITY.md) and can hold a frame rate by itself.

### Virtual cameras and camera shake

`App.Cameras` blends between the scene's virtual cameras, `App.GetVirtualCamera(node)` changes one, `App.Shake` shakes the picture and `App.ShakeScale` lets the player turn that down. See [Virtual cameras and camera shake](CAMERAS.md).

### Languages

`App.Localization.Text("menu.play")` reads a text from the project's string tables, and `App.Localization.Language` changes the language. See [Languages and fonts](LOCALIZATION.md).

### Dialogue, subtitles and cutscenes

`App.Dialogue` holds conversations from `.dialogue` files, `App.Subtitles` shows text in time with sounds and `App.Cutscenes` plays a list of steps and fades the picture. See [Dialogue, subtitles and cutscenes](DIALOGUE.md).

### State machines and behaviour trees

`App.GetStateMachine(node)` and `App.GetBehaviourTree(node)` drive the logic graph of a node: start and stop it, send it events, and read and write its blackboard. `App.RegisterGraph` takes one built in code. See [State machines and behaviour trees](LOGIC_GRAPHS.md).

### Save games and player settings

`App.Saves` and `App.Settings` keep slots and options. Add **Saveable** (Gameplay group) to the nodes whose state a save must keep. See [Save games and player settings](SAVES.md).

### Rewind and replay

`App.Recorder` keeps the last minute of the game. `Rewind` runs it back and `Resume` lets the game go on from there, `App.Replay` plays a recording as a ghost or as the whole scene, and `App.SaveClip` writes it as an animation clip. See [Rewind, replay and motion recording](REWIND.md).

### Record a play session

The film button beside **Play** records what you do in the game, and **View → Sessions** plays a recording again with the same result, up to a second you choose if you like, and turns it into a test. `App.Session` does the same from a script, and `--record` and `--replay` on the command line and in the exported player. See [Record a play session and replay it](SESSIONS.md).

The `Vultured` project contains `SceneRuntime`, the serializable components, the loading of the behaviour assembly and the lifecycle. A class derived from `Application` can create `new SceneRuntime(this, Scene, assemblyBytes)` and call `Update(Time)` every frame. The `SceneRuntimeResources` parameter lets you resolve paths, textures and instances the application has already loaded.

The editor compiles the sources and edits the components saved in the scene. During the game, use `App.AddBehaviour<T>(node)`, `App.GetBehaviour<T>(node)` and `App.RemoveBehaviour(behaviour)` to change the active behaviours. For ECS components, use `App.Entities.Add<T>` and `App.Entities.Remove<T>`. The runtime loads the declarative components when the scene starts and when a script adds a node, as described in [Spawn nodes at runtime](#spawn-nodes-at-runtime).

From a behaviour you can use the Vultured APIs for game logic. `App` exposes ECS, tweens, PhysX, GUI, Canvas2D, audio, AssetManager, the renderer and the graphics device. Use `App.AssetPath("file")` to find an asset both in the project and in the exported player. To hook events to a widget created in the editor, get it with `App.GetWidget<T>(node)`. For programmable graphics flows you can use `RenderTexture`, `DynamicTexture`, `AdditiveBrushStamp` and `Renderer.BeforeScene` from C#. To paint the layers of a Dynamic layers component, get its surface with `App.GetDynamicLayers(node)`. `surface.Raycast(ray, maxDistance, out point)` finds where the view meets the surface without a collider, so you can aim a brush there with `PaintSphere`, also in the browser.

On desktop, `App.SupportsRayMaterials` tells whether the renderer can use scene materials in RT reflections and in DDGI. `App.IsDeterministic` marks a fixed-step session for captures.

## Use the CLI and connect MCP

`tools` returns the JSON schemas of the operations. `call` writes the JSON result to stdout. Errors go to stderr with a nonzero exit code. Captured output is UTF-8.

```powershell
& $editor tools
& $editor call $project scene_inspect '{"scene":"Main"}'
& $editor call $project node_add '{"scene":"Main","primitive":"Sphere","name":"Player"}'
& $editor call $project node_duplicate '{"scene":"Main","nodeId":"<id>"}'
& $editor call $project script_compile
& $editor call $project script_fields '{"scene":"Main","nodeId":"<id>"}'
& $editor call $project script_field_set '{"scene":"Main","nodeId":"<id>","type":"MyGame.Rotate","fields":{"Speed":120}}'
& $editor call $project component_types
& $editor call $project preset_list
& $editor call $project asset_import_file '{"source":"D:/Assets/crate.glb","folder":"Props"}'
& $editor call $project prefab_instantiate '{"scene":"Main","asset":"Props/Crate.prefab.json"}'
& $editor call $project scene_inspect '{"scene":"Main","additive":["Props"]}'
& $editor call $project render_capture '{"scene":"Main","output":"Preview.png","frames":12}'
```

To address a node, read its `id` with `scene_inspect`. Pass `expectedRevision` to edit operations to apply them to the revision you read. `script_write` also accepts the revision returned by `script_read`. On a conflict, reread the file before applying the change.

`script_fields` without a scene lists the fields, defaults and limits of every compiled behaviour. In `script_field_set`, `null` resets a field to the script's default, an enum is its name, a node is its `id` and an asset is its path under `Assets/`.

`problems_list` compiles the scripts, checks the saved project and returns the entries of the [Problems panel](#find-and-fix-problems) with their file, line, node, asset and stack trace, plus the number of errors, warnings and entries that block Play. With `{"refresh":false}` it returns what the editor or the last `play` run saw, also while the editor is open. `source` keeps one group, for example `{"source":"Scripts"}`. `problems_clear` empties the list, also in an open editor. `code_editor` shows the chosen code editor, the installed ones and the command that opens a file, and `code_editor_configure '{"editor":"VisualStudioCode"}'` changes it.

### Tune a running game

The `play_` commands talk to the editor that has the project open, so start it first with `edit`. They work from `call` and from MCP.

```powershell
& $editor call $project play_control '{"action":"start"}'
& $editor call $project play_inspect
& $editor call $project play_inspect '{"nodeId":"<id>"}'
& $editor call $project play_set '{"command":"component_set","arguments":{"nodeId":"<id>","component":"pointLight","settings":{"intensity":12}}}'
& $editor call $project play_set '{"command":"script_field_set","arguments":{"nodeId":"<id>","type":"MyGame.Rotate","fields":{"Speed":120}}}'
& $editor call $project play_set '{"command":"material_asset_write","arguments":{"asset":"Red.material.json","settings":{"roughness":0.2}}}'
& $editor call $project play_control '{"action":"step_fixed"}'
& $editor call $project play_control '{"action":"resume","timeScale":0.25}'
& $editor call $project play_changes
& $editor call $project play_control '{"action":"stop"}'
& $editor call $project play_apply '{"ids":[1,3],"save":true}'
```

| Command | What it does |
| --- | --- |
| `play_status` | Whether the game runs, its scenes, frame, time scale and camera, and how many changes wait |
| `play_control` | `action` is `start`, `stop`, `pause`, `resume`, `step` or `step_fixed`. `timeScale`, `freeCamera`, `cameraPosition` and `cameraTarget` work with or without an action. `start` and the steps answer when they are done |
| `play_inspect` | The nodes of the running scene, or with `nodeId` the current values of one node, script fields too |
| `play_set` | Runs an edit command on the running scene, with the arguments it has for a file but without `scene`. It takes the commands that change nodes and scene settings, `script_field_set` and `material_asset_write` |
| `play_changes` | The tracked changes, each with an `id`, its node, path, old and new value |
| `play_apply` | Keeps the changes in `ids`, or all without `ids`. During Play it pins them. After Stop it writes them to the edited scene and closes the list. An empty list discards them. `save` saves the scenes too |

Add `scene` to `play_inspect` or `play_set` to work on another running scene. The list stays open in the editor until someone answers it there or with `play_apply`, and Play does not start again before that. Without an editor on the project, the commands say so. The connection is a named pipe that only your user on this computer can open.

Start the server with `Vultured.Editor.exe mcp <project-folder>`. Sample configuration for an MCP client that uses `mcpServers`:

```json
{
  "mcpServers": {
    "vultured-editor": {
      "command": "D:/Projects/Vultured/src/Vultured.Editor/bin/Debug/net11.0/Vultured.Editor.exe",
      "args": ["mcp", "D:/Projects/Vultured/artifacts/MyGame"]
    }
  }
}
```

`nodes_transform` applies the gizmo's group transform to the nodes listed in `nodeIds`. Pass `tool`, `axis` and `amount`. Use world units for `move`, degrees for `rotate` and a factor change for `scale`. With `local: true`, the last distinct ID provides the axes. `scene_view_bookmarks` reads the four slots of a scene.

Use the absolute paths of your checkout and of the project. The stdio server works with the window closed and offers the same operations as `call`, including `script_read`, `script_write`, `script_compile`, `script_bind` and `build_export`.

`session_list`, `session_info`, `session_replay`, `session_trim` and `session_test` work with [recorded play sessions](SESSIONS.md#record-from-the-command-line).

`tests_list` and `tests_run` list and run the [tests of the game](TESTING.md) in the project's `Tests` folder. `call … tests_run` ends with exit code 1 when a test does not pass.

### Capture pictures of a scene

`render_capture` plays a scene for the requested number of `frames` and returns the path of the PNG. On its own it shows what the player sees. Pass `"editor":true` to include the editor panels, and `"debugView":"Normals"` for one of the [debug views](DEBUG_VIEWS.md). With both, only the scene view shows the debug view. In MCP, `"includeImage":true` attaches every picture of at most 8 MiB to the response. [`frame_capture`](FRAME_DEBUGGER.md#capture-from-the-command-line) lists the passes and draw calls of a frame and saves any of its targets. Scene edits, geometry queries and PhysX queries work without a graphics card.

You can also look at the scene from somewhere else:

```powershell
& $editor call $project render_capture '{"output":"Overview.png","angles":["front","right","top","perspective"],"contactSheet":true,"labels":true}'
& $editor call $project render_capture '{"output":"Crate.png","nodes":["Crate"],"isolate":true,"angles":["front","top"]}'
& $editor call $project render_capture '{"output":"Gate.png","cameraPosition":[6,5,6],"cameraTarget":[0,1,0]}'
```

| Argument | What it does |
| --- | --- |
| `cameraPosition`, `cameraTarget` | Puts a camera at a point and turns it to another, or to the centre of `nodes`. |
| `nodes` | UUIDs or names of the nodes to frame, for example your selection. A name means every node that has it. |
| `camera` | Looks through a node with a **Camera** or a **Virtual camera**, given by UUID or name. |
| `angles` | Views around `nodes`, or around the whole scene without them. `front`, `back`, `left`, `right`, `top` and `bottom` are orthographic: `front` shows the side toward +Z, `right` the side toward +X. `perspective` looks down from the front right. `"45,-30"` is a perspective view with that yaw and pitch in degrees, where yaw 0 looks toward -Z. |
| `contactSheet` | Puts every view in one picture, with its name in the corner. |
| `labels` | Draws the bounds and names of the objects. The result lists them for each picture, with their id and their rectangle in pixels, except on a contact sheet. |
| `isolate` | Draws only `nodes`, with the lights and the sky of the scene. |

With several views and no contact sheet you get a file for each, such as `Crate-front.png` and `Crate-top.png`. The arguments go together: one call can take a scene camera, a position and some angles.

- These views show the scene without the game's interface, and stop it at the frame you asked for, so every view shows the same moment.
- Around the whole scene, a ground or backdrop far larger than everything else does not count, so the objects on it stay large.
- An orthographic view starts just outside the object, so nothing in front of it is in the way.
- A prefab is shown as it was made, without its scripts and with a light of its own if it has none.
- A capture runs in a process of its own. It never moves the camera of an open editor's scene view.

## Export and run the player

Open **Build settings** and choose the startup scene among the included ones. Set the configuration and the target runtime. **Save settings** saves the selection in the `.vulturedproj` file. **Export player** saves the settings and exports to a new folder. The export path and action buttons stay visible while you scroll the settings, and what still prevents an export shows above them. When additive scenes are open in the editor, this export starts with those that the build includes, and the project keeps the ones saved in it. With none open, an export starts with the saved ones. Press **Esc** to cancel.

The product name sets the executable name and the window title. **Application icon** and **Startup splash** accept paths relative to `Assets/`. The splash is optional and keeps the image's aspect ratio during the initial load. If you leave **Bundle identifier** empty, the editor generates it from the name. For distributed versions, set a stable identifier such as `com.example.mygame`.

```powershell
& $editor call $project build_export '{"output":"Builds/Windows","scenes":["Main","Level2"],"name":"My game","version":"1.2.0","company":"My studio","bundleId":"com.example.mygame","copyright":"© My studio","description":"My game per PC","icon":"icon.png","splash":"splash.png","configuration":"Release","runtime":"win-x64"}'
& "$project\Builds\Windows\My game.exe" --frames 300 --validation --screenshot "$project\player.png"
```

When you pass `scenes`, the first name is the startup scene. You can change it with `scene` by choosing a name from the list. If you omit both arguments, the CLI uses the saved settings or the project's startup scene. Start the player with `--scene Level2` to try one of the included scenes directly.

Distribute the whole folder. The player requires .NET 11 and Vulkan 1.3. The player starts Canvas2D and the game GUI and loads the precompiled scripts from `Assets/`. The Debug configuration turns on Vulkan validation if the layer is installed.

- On Windows, the export embeds the multi-resolution icon and the product, company, version, copyright and description information in the executable. The icon also applies to the player window.
- On Linux, the export writes a `<bundle-id>.desktop` launcher and, if configured, the PNG icon in `share/icons/hicolor/256x256/apps/`. Install the launcher in `~/.local/share/applications/`. If you move the player, update the absolute `Exec` and `Icon` paths. An export created outside Linux uses `/opt/<bundle-id>/` as the install path. [Desktop Entry specification](https://specifications.freedesktop.org/desktop-entry/1.4/exec-variables.html)
- On macOS, the export generates an `.app` bundle with the executable and data in `Contents/MacOS/`, the icon in `Contents/Resources/` and the identifier and version in `Contents/Info.plist`. The bundle uses the three-component numeric version. [macOS bundle structure](https://developer.apple.com/library/archive/documentation/CoreFoundation/Conceptual/CFBundles/BundleTypes/BundleTypes.html)

To export, you need the target runtime's apphost in the SDK or in the NuGet cache. If you export from Windows for Linux or macOS, run `chmod +x` on the player after you transfer it. To distribute the macOS bundle through Gatekeeper, sign and notarize it after the export.

`game.pack` contains binary scenes, compiled scripts, `.easset` assets and a GUID-to-path index. List in `extraAssets` the paths of assets that only scripts load, including loading by GUID. Videos stay media files and enter the pack in their own format. The web export splits `game.pack` into gzip parts with a manifest, as described in [Split package](WEB.md#split-package).

The editor and the export use `Library/Assets/` for the cache. The key includes the format version, the recipe, the source content and the content of the dependencies. The export saves LDR textures as KTX2 with precomputed mips. It uses BC7 for color, BC5 for compatible normal maps and RGBA8 for the recipe without block compression. Ignore `Library/` in version control. You can delete the folder to rebuild the cache.

To try a saved scene before exporting, run `Vultured.Editor.exe play <project-folder> <scene>`. The `--frames N --validation --screenshot PATH` flags also work for `edit` and `play`. Use `--size 1440x900` to set the resolution of a capture from `edit` or `launcher`.

To record a video, use `--capture-dir FOLDER` instead of `--screenshot`. The flag saves every frame as `frame-00001.png`, `frame-00002.png` and so on. With `--frames` the step is fixed at 1/60 s, so the sequence lasts frames/60 seconds. You can encode it with FFmpeg, for example `ffmpeg -framerate 60 -i frame-%05d.png -c:v libx264 -pix_fmt yuv420p video.mp4`. The capture does not record audio.

In `build_export` you can pass `"additive":["Props","Lighting"]` to load these scenes next to the main scene at startup. Each scene stays available separately through `App.Scenes`. The cooker resolves prefabs, variants and overrides before saving the binary scenes. Shared materials keep the keys used by `App.Materials`, and their textures are cooked. The player manifest keeps layer names, tags and the collision matrix.

The editor shares a script build between startup and Play while the script paths and contents match. Press **Compile** to request a fresh build. The toolbar shows **Starting…** until Play is ready.

In the editor, `--play-on-start` starts Play before the first frame. With `--input-script PATH` you can drive shortcuts with in-process input. The file uses the same format as `tools/input-test.ps1`. The lines `key ControlLeft down`, `key ShiftLeft down`, `key P down`, `wait 0` and then the releases (`key P up`, `key ShiftLeft up`, `key ControlLeft up`) pause; `mouse X Y`, `mouseby DX DY` and `button Middle down` drive navigation and the gizmos. `type Crate` types text into the active field and `scroll -3` moves the wheel, so a script can search for a component or scroll the inspector.

```powershell
& $editor edit $project Main --frames 300 --validation --input-script gestures.txt --screenshot viewport.png
```

To exercise the editor itself on Windows, build `Vultured.slnx` in Debug and run `pwsh -File tools/editor-input-test.ps1` on a Vulkan desktop at 100% scaling. The script creates an isolated project and captures input, logs and screenshots under `artifacts/editor-input-test/`. It checks selection, undo, shortcuts, Play, the launcher, build settings, asset creation and saved scene data.

### Prepare the target's native libraries

The export supports `win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, `osx-x64` and `osx-arm64`. The SDK must have the apphost of the requested RID in the local cache. The editor looks for the `src/Vultured.Player/Vultured.Player.csproj` project in the checkout. Set `VULTURED_PLAYER_PROJECT` to its path if you start the editor from another folder.

On Windows x64, use `tools/build-physx.ps1` and `tools/fetch-ffmpeg.ps1` to prepare the native binaries. For Linux and macOS, run the following script on the target with Git, Rust, a C/C++ compiler, make, and the assembler FFmpeg requires.

```bash
bash tools/build-native-unix.sh all
```

Pass `physx` or `ffmpeg` to build only one of them. The script downloads the sources and prepares `src/Vultured/native/<rid>/`. The published player finds PhysX in `runtimes/<rid>/native/` and FFmpeg in `ffmpeg/`. On macOS, install a Vulkan loader with MoltenVK that exposes Vulkan 1.3. If no suitable system font is available, set `VULTURED_FONT_PATH` to the path of a TrueType file. After a transfer from Windows, grant execute permission with `chmod +x Vultured.Player`. The icon applies to the window on Windows and Linux. The Windows export also embeds it in the executable. The export has been tested on Windows x64.
