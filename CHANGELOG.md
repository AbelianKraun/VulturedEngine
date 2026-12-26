# Changelog

Notable changes to Vultured, newest first. Each release on GitHub carries its section of this file as its notes. Add new entries under **Unreleased**; when you tag a version, rename that heading to the version and its date.

## Unreleased

### Terrain
- A terrain with roads or rivers no longer allocates memory in each frame in which a node changes somewhere.

## v0.3.0 — 2026-12-26

### Frame Debugger
- **View > Frame Debugger** captures a frame and lists its passes and draw calls in order, with GPU times, triangles and instances. Step through the draws to see the target as it was after each one. See [Frame Debugger](docs/FRAME_DEBUGGER.md).
- It shows any image of the frame, such as depth, normals, shadow maps, reflections and bloom levels, or a texture bound for a draw, by channel and range of values, and says how many mip levels a streamed texture lacked.
- The details of a draw give its pipeline, state, mesh, material and textures, why it was not batched with the one before, and the nodes it drew. Click a node to select it.
- Scripts call `App.CaptureFrame()` for the passes, draw calls and timings of a frame. In the browser it gives the passes and draws, without GPU times, nodes or materials.
- The CLI and MCP gain `frame_capture`, which returns a frame as JSON and saves any of its images as a PNG.
- In the Sandbox `scripting` scene, **F1** prints the frame.

### Humanoid characters and shared clips
- A clip made for one person plays on another with other bone names, proportions and resting pose. Name it by its model, such as `Models/Walks.glb#Walk`, in an Animator, a layer, a blend space, an animator controller, a cutscene, a graph or a script. See [Humanoid characters](docs/HUMANOID.md).
- A ragdoll can get up with such a clip, too.
- Hips and root motion follow the length of the legs, and **Plant feet** keeps the feet where they stand. A clip is worked out once for each skeleton, so playing it costs the same as the model's own.
- The bones are found from their names. An `.avatar` file corrects them and the reference pose: **Create avatar** in the inspector of a model makes one, **Enforce T-pose** straightens it, and a character in the scene shows the pose or any clip before you save.
- **Problems** lists avatars that lack a required bone, have left and right swapped or do not fit their model.
- **Bake for this model** writes the transferred clip to a `.glb` file.
- Scripts use `App.AnimationLibrary`, `Animator.Avatar`, `Animator.AddClip`, `HumanoidAvatar` and `HumanoidClip`. The Animator component has a **Clip** to start with.
- The CLI and MCP gain `avatar_create`, `avatar_read`, `avatar_set`, `animation_library` and `animation_bake`.
- Shared clips work the same in the browser. In the Sandbox `animation` scene, press **C** six times, then **U** and **L**.

### Terrain edit layers, roads and rivers
- **Scene > Terrain > Edit layers** keeps each change of the ground apart: sculpting and painting, noise, a stamp, a road or a river. A layer can be turned off, weakened, blended in four ways, moved and removed at any time. Terrains saved before are the base and stay as they were. See [Edit layers](docs/TERRAIN.md#edit-layers).
- A road levels the ground along a spline, ramps between its points, paints it, clears grass, trees and scattered objects, and has a mesh with collision. A river carves its bed and banks, and its water flows along the bends. See [Roads and rivers](docs/TERRAIN.md#roads-and-rivers).
- The points of a **Spline path** have handles in the scene view for place, width, roll and tangents, and Ctrl+click adds one. **Level** keeps a path upright.
- Scattered objects follow the ground when a layer or a road changes.
- Moving a point composes only the ground beside it. Collision, navigation, layers, plants and ground marks follow.
- Scripts use `App.Terrain.AddEditLayer`, `SetEditLayer`, `ActiveEditLayer`, `CreateRoad` and `CreateRiver`, and `App.GetSpline(node)` or `Scene.CreateSpline` to move and sample a spline. All of it works in the browser too.
- Water on a mesh has **Flow along**: its ripples, foam and current follow the mesh.
- The CLI and MCP gain `terrain_edit_layers`, `terrain_edit_layer_add`, `terrain_edit_layer_set`, `terrain_edit_layer_move`, `terrain_edit_layer_remove`, `terrain_road_create`, `terrain_river_create`, `spline_point_set`, `spline_point_add` and `spline_point_remove`.
- The browser no longer draws water on a mesh a second time with the default material.
- In the Sandbox `terrain` scene, **4** opens the road station, **P** moves the road, and **R** and **X** turn the road and the river off and on.

### State machines and behaviour trees
- Two new assets decide what characters and machines do: a **state machine** with nested machines, history states and transitions on events, conditions and time, and a **behaviour tree** with sequences, selectors, parallels, guards that break off less urgent branches, cooldowns, time limits and repeats. See [State machines and behaviour trees](docs/LOGIC_GRAPHS.md).
- Both share a typed blackboard with the scripts. Built-in tasks move along the navigation mesh, wait, look at something, play animations and sounds, start dialogues, set animator parameters and blackboard values, send events and run another graph.
- Write your own tasks and conditions as C# classes with `[LogicNode]`. Their fields are the properties of the node in the editor.
- **View > Logic graph** edits both kinds as a graph. During Play it shows the active state or the running, succeeded and failed nodes, the last changes, and the blackboard, which you can change there.
- The **State machine** and **Behaviour tree** components run a graph on a node. Scripts use `App.GetStateMachine(node)` and `App.GetBehaviourTree(node)` to start, stop, send events, read and write the blackboard and see what runs, and hear events in `Behaviour.OnLogicEvent`.
- Graphs run in the fixed step, and the Saveable component keeps where they are. A rewind does not turn them back.
- Missing task classes, unknown values and states that nothing leads to are in the Problems list. The CLI and MCP gain `logic_graph_read`, `logic_graph_set` and `logic_nodes`.
- Graphs work the same in the browser. In the Sandbox `actors` scene, press **H** for the guard and **N** to make a noise.

### Tune the running game
- During Play the hierarchy, the inspector and the gizmo work on the running scene, with the nodes that scripts spawned. Edits to transforms, components, script fields, materials, lights and scene settings apply at once.
- When Play stops, the editor lists what you changed, not what the game changed, and applies the changes you keep as one undo step. Prefab instances receive them as overrides, and a spawned node can be kept as a new node. **Keep after Stop** on a field keeps it without the list.
- Play has a time scale slider, a step of one fixed step (**Ctrl+Shift+Alt+P**) and a free camera (**F8**).
- `play_status`, `play_control`, `play_inspect`, `play_set`, `play_changes` and `play_apply` do the same from the command line and MCP, in the editor that has the project open.

### Session recorder and bug replay
- `App.Session` records what a player does and plays it again with the same result: the input, the length of every frame, the random seed and what the game read from its saves. A recording takes about 10 bytes a frame, and one that goes to a file survives a crash. See [Record a play session](docs/SESSIONS.md).
- A replay compares the game with the recording after every frame. It reports the first frame that differs and names a node that stands elsewhere. Bodies, ragdolls, state machines, behaviour trees and blackboards count, and so does a change you make in the editor meanwhile.
- The film button beside **Play** records a session. **View > Sessions** replays it, also up to a second you choose, keeps only its end, and turns it into a test of the game.
- The editor and exported games take `--record FILE` and `--replay FILE`. The exported player also takes `--input-script`.
- Tests of a game call `PlayRecording`, `Assert.Matches` and `Assert.NoProblems`. The CLI and MCP gain `session_list`, `session_info`, `session_replay`, `session_trim` and `session_test`.
- `App.Random` gives random numbers that a replay draws again.
- Sessions work in the browser with the same files. `App.SaveSession` offers a recording as a download there.
- In the Sandbox `physics` scene, the period key opens a bowling lane: **7** records, **8** stops and **9** replays.

### Sprite rigs: 2D bones
- A `.rig2d` file is a character made of several images on one skeleton of 2D bones. Its images bend with meshes and up to four weights per vertex, take 2D lights and cast the shadow of the bent outline. See [Sprite rigs](docs/SPRITE_RIGS.md).
- The Animator and animator controllers play its clips, with crossfades, layers and events. Clips turn, move and scale bones, swap images and change which part is in front.
- **Make a sprite rig** on an image and **Edit > Rig editor…** open a window to draw bones, generate and edit meshes, paint weights, and pose and key the character on a dopesheet.
- Scripts use `Scene.NewSpriteRig` and `App.GetSpriteRig(node)` to swap hats and faces, change the order and tint of parts and find bones, or to give a running character another rig. **Bones to rest** puts the bones of a scene back after the rig changed. `RigMeshes` makes meshes and weights in code.
- Two-bone IK and look-at constraints keep a rig in its plane. The new `ChainIk` bends tails, scarves and ropes of bones towards a target, on models too.
- The file format is documented JSON that a script can write. The CLI and MCP gain `sprite_rig_read`, `sprite_rig_set`, `sprite_rig_bone`, `sprite_rig_part`, `sprite_rig_mesh`, `sprite_rig_key`, `sprite_rig_create` and `sprite_rig_bones`.
- Rigs work the same in the browser. In the Sandbox `2d` scene, **1** opens a waving character whose other arm follows a firefly.

### Dialogues
- State machines and behaviour trees can start a dialogue, and its graph in the editor zooms with the wheel.

### Templates from Git
- **New project** creates projects from a template in a Git repository: press the branch button next to **Template** and enter an https address or the path of a repository, with an optional branch, tag or commit and a subfolder. See [Templates from Git](docs/EDITOR.md#templates-from-git).
- The launcher remembers each repository with its files, so its card also works offline. It can read a repository again or forget it.
- Nothing of the template runs while the project is created. The editor says that the scripts are untrusted code before it opens and compiles them, and refuses links, names that clash on Windows or macOS, paths that leave the template's folder, and templates over 20,000 files or 2 GB.
- `init` takes the address in `--template`, with `--ref` and `--folder`. The CLI and MCP `project_create` takes `ref` and `folder`, and `template_source_add`, `template_source_refresh` and `template_source_remove` are new.

### Editor fixes
- A wrong option to `edit` or `play` no longer opens an error box when the error output is captured, so a script or CI run that passes a bad option ends at once with the message.
- The editor no longer closes when a project name holds a percent sign, when you select a UI widget or a water body, or when a material gets a number that a file cannot hold.
- **Saving.** **Ctrl+S** works while you type in a field and saves what you typed. **Save all** and closing name the scenes that could not be saved. A scene whose file was deleted counts as unsaved. A damaged preferences file is kept as `.bak`, and the layout survives a crash.
- **Files that change on disk.** A scene that another program broke is reported once and read again when it or a missing asset arrives. The Project page, dialogues, logic graphs, animator controllers and sprite rigs keep both your edits and those of another program: the project merges them by name, and in the other windows **Undo** brings yours back.
- **Undo.** Each drag of a setting is its own step, tone mapping can be undone, and **Ctrl+Z** in the Animator, Logic graph, Dialogue and Rig editor windows goes to that window. A typed name is kept when you click something else.
- **Scene view.** A camera that was rolled while the view looks along an axis no longer leaves it tilted. The view menus open below their buttons with labels beside the fields. Objects dropped or snapped land on the terrain, a prefab can be dropped into an open prefab, **Esc** takes back the drag of every handle, a click inside the Rect tool selects, and the axis cross works during Play.
- **Inspector.** It scrolls to a component you add. A rotation can go past 90 degrees, a tiny negative number reads 0, drafts of ragdolls and project settings are not lost when you select something else, and numbers use a point in every language. **Tag** and **Render layers** have the menu to copy, paste and match values.
- **Scripts.** Renaming a script renames its class and constructors, and its type in every saved scene and prefab, from the editor and with `script_move`. The status bar names the file, the line and the object when a compile fails or an exception stops Play.
- **Assets.** An asset can be renamed to other upper and lower case and moved with its folder, one that cannot be read can still be selected, and changing an image or a buffer imports the models that use it again. The import no longer holds up the editor. Prefabs without a mesh show an icon.
- **Terrain, bakes and textures.** Undo in the middle of a stroke takes back that stroke, only one brush is active, a bake that ends during Play is kept, and the circle of the texture brush has the size it paints. A new cut of a breakable clears the anchors of every object that shares it.
- **Sprites.** The slicer and the Rig editor follow changes of their image and ask before they close with edits. Tile layers, missing regions and the start clip of a Sprite animator are handled in the inspector.
- **Windows.** The console, hierarchy, assets, problems and frame debugger draw only the rows on screen, so long lists stay fast. Windows open the first time where they do not cover the toolbar, and a refused shortcut says why. The Tests panel shows errors above the tests and forgets a test that is gone.
- **Play, tests and captures.** They start on the quality tier that the project gives desktop players, so reference pictures of your tests can change. A replay follows the rules of Play and no longer gets stuck. Play and the export read each mesh, material and image of a scene once, however many objects use it.
- **CLI and MCP.** Wrong arguments are named before anything runs. `project_configure` changes all of its fields or none, `session_trim` does not write over a file, `frame_capture` refuses a prefab and picture options without `output`, `logic_nodes` returns an object with `nodes`, `script_move` returns the scripts that still have the old name in `namedIn`, and output is UTF-8.
- **Export.** Build settings refuse values that cannot be saved before a build starts, and an export that starts with the open scenes keeps the additive scenes of the project.
- A sprite rig no longer allocates memory each time a node changes elsewhere in the game.

## v0.2.0 — 2026-12-25

### Terrain sculpting
- **Scene > Terrain > Sculpt the ground** has brushes to raise, lower, smooth, flatten, set a height, draw a ramp, add noise, sharpen and stamp, with a radius, a strength and a falloff curve. Ctrl does the opposite and Shift smooths. A stroke is one undo step. See [Sculpting](docs/TERRAIN.md#sculpting).
- Collision, shadows, layers, grass, trees, scattered prefabs, navigation and ground marks follow the ground.
- **Resize terrain** changes its samples or its size and keeps the work done on it. **Export heightmap** writes a 16-bit PNG or a raw file.
- Scripts call `App.Terrain.Sculpt`, `ReadHeights`, `WriteHeights`, `ResetHeights` and `Resize`, on the desktop and in the browser, which has no grass or trees. `HeightmapWriter` makes the image.
- The CLI and MCP gain `terrain_sculpt`, `terrain_heights_get`, `terrain_heights_set`, `terrain_heights_reset`, `terrain_resize` and `terrain_heightmap_export`.
- Navigation that is baked on the terrain now follows holes that a script cuts and a terrain that changes its size.
- In the Sandbox `terrain` scene, **3** opens the sculpting station and **J** stamps rings.

### Animator controllers
- An `.animator` file is a state machine for a character. Its states play clips, 1D and 2D blend spaces or machines of their own, and its transitions wait for parameters, triggers and exit times, blend, and can interrupt each other. Layers have masks, weights and additive blending. See [Animator controllers](docs/ANIMATOR_CONTROLLER.md).
- **Edit > Animator…** shows the states as a graph. During Play it shows the active state, the transition and the parameters, which you can change there.
- Scripts call `SetFloat`, `SetInt`, `SetBool`, `SetTrigger` and `SetController`, read `Animator.StateMachine`, and hear changes in `Behaviour.OnAnimationState` or `Animator.StateChanged`.
- Missing clips and states that nothing leads to are in the Problems list. The CLI and MCP gain `animator_controller_read` and `animator_controller_set`.
- Controllers work the same in the browser. In the Sandbox `animation` scene, press **C** five times, then **N** and **M**.

### Ragdolls for imported characters
- The **Ragdoll** component makes an imported character fall, flinch and get up again. Its wizard finds the bones, fits the bodies and joints and writes a `.ragdoll` file that you can correct. See [Ragdolls](docs/RAGDOLLS.md).
- A hit pushes the limb that it meets, over whatever the character plays. A hard one, a heavy body or `App.Explode` knocks it over.
- A character that gets up goes on where it lies, and its animator controller goes on in a state that fits: one that played a single attack starts again at its entry.
- Scripts use `App.GetCharacterRagdoll(node)` to `Fall`, `Hit`, `GetUp` or `Reset`, and `App.Ragdolls.Create` for characters made at runtime.
- The Saveable component keeps how a character lies, and a pooled one comes back on its feet. The CLI and MCP gain `ragdoll_bones`, `ragdoll_create`, `ragdoll_read` and `ragdoll_set`.
- The browser has no 3D bodies, so characters stay animated there and the methods return false.
- `PhysicsJoint.SetDrive` can drive by acceleration, which does not depend on the mass.
- In the Sandbox `physics` scene, **Enter** opens the station.

### Localization and wide font support
- String tables (`.strings.csv` or `.strings.json`) hold the texts of a game in each language, with named arguments, plural forms and a file of its own per language for pictures and sounds. See [Localization](docs/LOCALIZATION.md).
- Widgets and World text take a key beside their text. `App.Localization` has `Text`, `Plural`, `Asset`, `Bind` and `Changed`, and what is on screen changes with the language. The game keeps the player's choice.
- Text can hold accented Latin, Greek, Cyrillic, Chinese, Japanese, Korean, Hebrew and Arabic, the last two from right to left and with joined letters. Characters are drawn when a text first needs them.
- **Project > Localization** lists the tables and the fonts to fall back on. The desktop can also use the fonts of the system. The browser only has the ones that you list.
- The **Strings** window edits tables and shows what a language lacks, which is in the Problems list too. The CLI and MCP gain `strings_list`, `strings_read`, `strings_create`, `strings_set`, `strings_rename`, `strings_remove`, `strings_language`, `strings_import`, `strings_export` and `project_localization_set`, and `render_capture` takes a `language`.
- The settings menu has a **Language and subtitles** page. Its rows are `language.language`, `language.subtitles`, `language.subtitleSize`, `language.subtitleBackground` and `language.subtitleNames`.
- In the Sandbox `ui` scene, **6** changes the language and **7** shows the writing systems. In the web example, **.** changes the language.

### Dialogue, subtitles and cutscenes
- A `.dialogue` file holds a conversation with speakers, portraits, voices, choices, conditions and variables. **View > Dialogue** edits it as a graph or as text. See [Dialogue and cutscenes](docs/DIALOGUE.md).
- The **Dialogue** component starts it by a key near a character, at the start or from a script, in a dialogue box or as subtitles. Scripts use `App.Dialogue` and `Behaviour.OnStoryEvent`. Save games keep the variables.
- Lines, choices, speaker names and subtitles come from the string tables, with the text in the file where a table has none. A new language changes the line on the screen.
- The **Subtitles** component and `App.Subtitles` show `.srt` and `.vtt` tracks with a sound, and players choose their size, background and names.
- The **Cutscene** component plays steps: camera shots, moves, clips, waits, spoken lines, dialogues, fades and calls to a script. A step can also set a parameter of an animator controller and wait for a state. The player can skip it.
- Damaged files and links that lead nowhere are in the Problems list. The CLI and MCP gain `dialogue_read`, `dialogue_set`, `dialogue_keys` and `subtitles_read`.
- In the Sandbox `ui` scene, **0** and **E** start a conversation, and **8** and **9** show subtitles and a cutscene.

### Rewind, replay and motion recorder
- `App.Recorder` keeps the last minute of a scene. `Rewind`, `Seek` and `Resume` run it back and let the game go on from there, with bodies, vehicles, ragdolls, animators and their controllers, timers, sculpted ground, dialogue variables and the line of a conversation as they were. Behaviours add their own values with `IRecordable`. See [Rewind and replay](docs/REWIND.md), which also lists what does not go back.
- `App.Replay` plays a recording as a ghost, in place or for the whole scene, with its events. One rewind or replay holds the game at a time, and the one asked for last wins.
- `App.SaveClip` writes what moved, such as the fall of a ragdoll, as a model with a clip that an animator controller or a cutscene plays. `App.SaveReplay` and `App.LoadReplay` keep a recording in a file.
- The editor records during Play and has a timeline to go back, look and save a stretch.
- The browser rewinds and replays what it simulates. In the Sandbox `physics` scene, **Comma** opens the station and **7**, **8**, **9** and **0** use it.

### Texture streaming
- Textures of materials start with their small levels and load the large ones where the camera shows them, within a memory budget that follows the quality tier: 512 MB on Low, 1536 MB on Medium and no limit above. See [Texture streaming](docs/TEXTURE_STREAMING.md).
- Terrain layers, sprites, the GUI, world text and fonts are always whole. Pictures of the photo mode wait for their textures.
- `App.Textures` has the budget, requests for single textures, `Prefetch` for a place the camera is about to see and `WaitUntilSharp`.
- Import settings turn streaming off for a texture, give it a priority or a smallest level. **Scene > Wait for textures (s)** says how long a scene waits for them at its start, 5 by default.
- The profiler shows the memory in use and the `TextureStreaming` debug view colours what is not sharp yet. The browser loads textures whole.
- In the Sandbox `surfaces` scene, **G** opens the station and **B**, **O**, **J** and **V** use it.

### Compressed glTF files
- Models with Draco or meshopt geometry (`KHR_draco_mesh_compression`, `EXT_meshopt_compression`, `KHR_meshopt_compression`) and with KTX2 or WebP textures (`KHR_texture_basisu` with ETC1S or UASTC, `EXT_texture_webp`) import like any other. They are decoded in the editor and at export, so games and the web player load the same cooked data as before.
- The import report names what a file is compressed with, also as `ModelReport.Compression` and in `asset_model_report`.
- A mesh whose data is in an extension that is not read stops the import with the extension's name instead of importing empty, and damaged data names the mesh or image. Both are in the Problems list.
- A texture with a second format that is not read, such as DDS or AVIF, uses its PNG or JPEG.
- `.ktx2` files with ETC1S or UASTC work as texture assets.
- Models are imported again once after the update.

### Order-independent transparency
- **Scene > Transparency > Blending** chooses how transparent meshes blend. **Sorted**, the default, draws them by distance as before. **Weighted blended** averages the layers of each pixel, so panes that cross, long panes and glass inside glass no longer blend in the wrong order. See [Transparency](docs/TRANSPARENCY.md).
- A **Post volume** can change the mode for one place with its **Blending** setting.
- Scripts set it with `Scene.Rendering.Transparency`, and the CLI and MCP with `transparency` in `presentation_set`. It works the same in the browser.
- One layer looks the same in both modes. Several are an approximation, weakest for surfaces that are nearly opaque. Refracting materials stay sorted.
- In the Sandbox `materials` scene, **T** flies to crossing glass and **O** switches the mode. In the web example, **W** does the same.

### Light beams in volumetric fog
- Point and spot lights that cast shadows now cast them in **volumetric fog** too: light through a barred window splits into shafts, and walls and pillars stop it. Cookies and IES profiles shape the beam. See [Light beams](docs/LIGHT_BEAMS.md).
- **Scattering in fog** of a point or spot light sets how much of it the fog shows, from none to many times the physical amount, without changing the light on surfaces.
- **Scene > Image and post-processing > Fog light beams** sets the quality: Off, Low, Medium or High. It starts at Medium, also in scenes saved before. **Off** brings back lights that shine through walls in the fog. A Post volume can change it for one place.
- Scripts use `App.GetLight(node).FogScattering` and `Scene.Rendering.Fog.BeamQuality`. In the CLI and MCP, `component_set` takes `fogScattering` and `presentation_set` takes `fogBeams`.
- The browser follows `FogScattering`. It has no shadow maps for these lights, so their beams still shine through walls there.
- In the Sandbox `lighting` scene, **6** opens a foggy hall with a barred window and a lamp behind a pillar. **7** changes the quality, **0** the shape, **Comma** the scattering and **Z** adds six lights.

### Levels of detail for meshes
- Importing a model makes **simplified versions of each mesh**, and the renderer draws the simplest one that looks the same at its size in the picture. Outlines, texture seams, bone weights and the borders between parts are kept. See [Levels of detail](docs/MODELS.md#levels-of-detail).
- The import settings have **Levels of detail**, **Triangles per level** and **Largest deviation**, and the report shows the triangles of each level before you import. New files get three levels. Models already in a project look as before until you set the levels or reimport them.
- **Level of detail bias** and **Forced level of detail** on a Mesh Renderer, and **Scene > Levels of detail** for the whole scene, with an option for simpler shadows. The `lodBias` of a quality tier now counts for meshes too.
- Scripts read `Mesh.Lods` and `MeshRenderer.Lod`, set `MeshRenderer.ForcedLod`, `MeshRenderer.LodBias`, `Scene.Rendering.LodBias` and `Scene.Rendering.ShadowLodOffset`, and make levels for their own meshes with `MeshData.GenerateLods`.
- Shadows, skinned characters, ray tracing and the browser use the same level as the picture. A mesh whose morph targets have a weight, and the pieces of a broken object, draw in full.
- The `MeshLod` debug view colours each mesh by its level.
- The CLI and MCP take `lodLevels`, `lodReduction` and `lodMaxDeviation` in `asset_model_report`, `asset_model_configure` and `asset_import_file`, and `lodBias` and `shadowLodOffset` in `presentation_set`.
- In the Sandbox `surfaces` scene, **L** shows one model at seven distances with its level and triangles.

### Morph targets and a face panel
- Models draw their morph targets (blend shapes), together with skinning, on the desktop and in the browser. The importer keeps their names, starting weights and weight animation, and the glTF export writes them back.
- `App.GetMorphTargets(node)` reads the target names and gets and sets weights by name or number. Clips, crossfades and animation layers move them too.
- The Morph targets component keeps weights and named expressions, which scripts play with a blend time: `face.Play("Surprised", 0.3f)`.
- `EyeBlink` blinks by itself, and `Visemes` shapes the mouth from a value.
- The editor's Face panel (**Edit > Face…**) lists the targets with sliders, search and reset, saves expressions and keys weights on the scene's timeline. `face_targets`, `face_set`, `face_expression_save` and `face_key` do the same from the command line.
- `MeshData.AddMorphTarget` makes a target in code.
- A mesh blends up to 32 targets at a time. Shadows and ray-traced effects follow the shape; baked lighting uses the shape without weights.
- The Sandbox `animation` scene has two heads that show it.

### Breakable objects
- The **Breakable** component makes an object shatter when a body, an explosion or a script hits it hard enough. The pieces near the hit come off, and the rest stands for as long as it hangs on an anchored piece. What only lies on an object does it no damage. See [Breakable objects](docs/BREAKABLES.md).
- **Fracture mesh** cuts a mesh into Voronoi pieces ahead of time and saves them beside the model. Number of pieces, seed and chunks are settings, and the faces inside have UVs and a material of their own.
- Damage adds up over several hits. Pieces fade after a while, and **Scene > Debris** limits how many lie around. Saved games keep what is broken.
- Scripts call `App.GetBreakable(node)` to `Hit`, `Break`, `Shatter` or `Repair`, get `OnBreak` with the point and the impulse, and cut meshes at run time with `App.Breakables.Fracture`.
- Surface types have **Breaks** sounds and a **Break prefab**.
- The inspector shows the pieces with an exploded view and has a brush to anchor them. The CLI and MCP gain `mesh_fracture`, `fracture_info` and `debris_budget_set`.
- In the browser scripts and explosions break objects and the pieces fall; bodies do not move there, so none breaks an object by hitting it.
- In the Sandbox `physics` scene, **R** opens a yard with a pane, a brick wall and a crate. **7** throws a ball, **8** sets off an explosion, **9** shatters the crate and **0** puts everything together again.

### Marks in snow, mud and sand
- Feet, wheels, bodies and debris press **marks into soft ground**: footprints, tyre tracks and grooves with raised rims and darker floors. They stay when the camera leaves and comes back, fill in over time and under falling snow, and save games keep them. Turn them on in **Scene > Ground marks**. See [Marks in snow, mud and sand](docs/GROUND_MARKS.md).
- A surface type says how soft its ground is with **Takes ground marks**, with presets for snow, mud and sand. The snow of the weather is as deep as its cover. Rock takes no marks, and marks stop at the holes of a terrain.
- Terrain sinks for real on desktop. A mesh shows marks after you turn on **Ground marks** in its Mesh renderer; its marks are shading only.
- Scripts use `Scene.GroundMarks`: `Stamp`, `Track`, `Clear`, `DepthAt`, `Read`, `SoftnessAt`, `Save` and `Load`.
- The `GroundMarks` debug view shows how deep the marks are. The CLI and MCP gain `ground_marks_set`, and `surface_type_set` takes `marks`.
- The browser shades the marks of characters and scripts without moving the ground. The web player now needs 25 textures per shader stage instead of 24.
- In the Sandbox `weather` scene, **T** opens a snow field with a car, a walker, a ball and a crate, and **T** again a mud floor. **C** smooths the snow, **R** presses a ring and **X** lets heavy snow fill the tracks.

### Terrain layers and holes
- A terrain has up to **16 painted layers** instead of four. Each is a full material: colour, normal, roughness, occlusion and height maps, tint, tiling, triplanar mapping on slopes and a surface type. Where layers mix, the higher one shows first. A layer you add shows only where you paint it. See [Terrain layers and holes](docs/TERRAIN.md).
- **Holes** take ground away for caves, tunnel mouths and cellars. Drawing, shadows, raycasts, sweeps, collision, grass, plants and the navigation bake leave them out, and filling a hole restores the ground. Rain and snow fall through a hole and stop at the roof below it.
- **Scene > Terrain** lists the layers with thumbnails and the share of the ground each covers, with buttons to add, move and remove them. The brush paints any layer, and **Cut holes** cuts with the left mouse button and fills with Ctrl.
- Scripts read and change the ground at run time with `App.Terrain`: `Paint`, `CutHole`, `FillHole`, `GetWeights`, `GetCoverage` and `HasGround`.
- The browser draws the terrain with its layers and holes, and characters, raycasts, foot placement and surface types use it. Grass, trees and bushes stay on desktop.
- **Bake > Navigation > Walk on the terrain** includes the terrain in the navigation grid.
- The glTF export of a scene includes the holes and all layers of its terrain.
- The CLI and MCP gain `terrain_hole`, `terrain_layers`, `terrain_layer_add`, `terrain_layer_replace`, `terrain_layer_move` and `terrain_layer_remove`. `terrain_sample` also returns the layer weights and whether there is ground.
- Terrains saved before load without a conversion. For code that uses the types directly, `SplatMap.Sample(x, z)` returns `LayerWeights`.
- In the Sandbox `terrain` scene, **2** opens a hillside with sixteen layers and a ball that rolls through a hole into a tunnel.

### Weather profiles, regions and cloud shadows
- A **Weather profile** (`.weather`) holds a whole weather: clouds, rain, snow, wetness, puddles, snow cover, fog, wind and gusts, sunlight, sky tint, exposure, lightning and looping sounds on a mixer bus. Clear, Rain, Snow and Storm are built in. See [Weather](docs/WEATHER.md).
- The weather can **change over time**: in sequence, at random by weight, or by the hour of the day. The same seed brings the same weather, so scripts can read the forecast ahead.
- Add a **Weather region** to a node for a place with a weather of its own, such as snow on a peak above a rainy valley. Rain, snow, wet ground and lying snow follow the region where they are. Sky, light, fog, wind, sounds and exposure change as the camera comes in.
- **Cloud shadow strength** in **Scene → Sky and clouds** lets the clouds overhead throw moving shadows on terrain, meshes, vegetation, water and fog. They match the clouds in the sky and move with the same wind. They are off until you raise the setting.
- Scripts use `Scene.Weather` (`SetProfile`, `Queue`, `Schedule`, `Forecast`, `Upcoming`, `ResumeSchedule`, `At`, `Changing`, `Changed`, `RegionChanged`), `Scene.CreateWeatherRegion`, `App.GetWeatherRegion` and `Scene.Lighting.CloudShadowStrength`.
- The CLI and MCP gain `weather_profile_read`, `weather_profile_set`, `weather_read`, `weather_set` and `weather_forecast`.
- Scenes saved before keep the weather they had. The browser draws the same profiles, regions and shadows.
- In the Sandbox `weather` scene, **6** opens a valley with rain and a peak with snow. **7** swaps them, **8** starts a schedule, **9** switches the cloud shadows and **0** brings a storm.

### GUI on objects in the world
- The **World canvas** component draws a game GUI on a flat or curved rectangle or on a mesh: a computer screen, a keypad, a sign. It uses the same widgets as the screen, settings menu included, and glows or takes the scene's light. See [GUI on objects in the world](docs/WORLD_CANVAS.md).
- The player uses it with the crosshair, the mouse cursor, a finger or a pointer moved by a gamepad: hover, press, drag, scroll and text entry, within a reach and with nothing in between. A character in front of it is in the way where its pose is. A locked canvas has the keyboard and the gamepad until Escape or B.
- Add **UI widget** nodes below a canvas to put them on it. The viewport shows them while you edit.
- Scripts use `Scene.CreateWorldCanvas`, `App.GetWorldCanvas` and `App.WorldUi`, which also points at canvases along any ray, for a hand or a tool.
- A canvas draws its texture only when its GUI changes, and does nothing while it is far away or out of view.
- The browser has the same component and interaction.
- In the Sandbox `ui` scene, **5** opens a corner with a keypad that opens a door and a monitor with a menu.

### Animation culling and bone hitboxes
- An animated character that no camera sees stops moving its bones, while its time, events and root motion go on. Its shadow and its reflection count as seen, and it is in the right pose in the frame that shows it. This is on by default; a character with a light, a collider, a sound or a script on a bone keeps posing. **When not seen** on the Animator, or `Animator.Culling`, chooses. See [Animation](docs/ANIMATION.md#characters-that-are-far-away-or-not-seen).
- **Update rates** give far characters fewer poses a second, blended or held. Constraints and spring bones follow. Scripts use `Animator.UpdateRates`, `HoldPose`, `UpdateState` and `RefreshPose`.
- Quality tiers have **Animated poses per frame**, a budget that gives near characters their turn first. `Scene.Animation` counts who was posed, slowed and culled.
- With 500 characters that have layers, IK and springs, a frame takes 3.3 ms of CPU instead of 10.3 when they are out of view, and 6.0 instead of 8.9 in view with update rates.
- The **Hitboxes** component puts capsules, spheres and boxes on the bones of a character. **Make from the skeleton** or `App.Hitboxes.Fit` makes them from the skin, and the scene view has handles to edit them. See [Hitboxes](docs/HITBOXES.md).
- `App.Hitboxes` casts rays, spheres, capsules and boxes and finds overlaps. A hit names the bone, the hitbox and its damage group. A character out of view is posed before it is tested, and hitboxes cost the physics simulation nothing.
- Clicking in the scene view and `Scene.Raycast` hit skinned models in the pose they show.
- The CLI and MCP gain `hitbox_fit`, and `component_set` takes `hitboxes`, `culling`, `updateRates` and `holdPose`.
- The browser runs the same culling and the same hitbox queries.
- In the Sandbox `animation` scene, **C** three times opens a crowd coloured by its update rate and a target that names the bone you click.

### glTF export
- **File > Export as glTF…** writes the scene, the selection or a prefab to a `.glb`, or to a `.gltf` with its buffer and images beside it: the node tree, meshes with both UV sets and vertex colours, materials with the glTF extensions the importer reads, skeletons, clips, cameras and lights. Nodes that draw the same mesh share its data. See [Models](docs/MODELS.md#export).
- Options set the scale and axes, convert and shrink the textures, and turn splines, cables and the terrain into meshes. The console lists what glTF could not hold, and a custom shader material becomes its closest PBR values.
- A **World canvas** becomes a rectangle with the picture it shows.
- Scripts export what a player built with `App.ExportGltf` and `App.ExportSceneGltf`. In the browser `GltfExport.Save` downloads the files.
- Importing a glTF keeps the filter and wrap of its textures and the strength of its normal maps.
- The CLI and MCP gain `model_export`. In the Sandbox `materials` scene, **G** exports the imported model as you changed it.

### Physics placement in the editor
- **Drop with physics** (**Shift+End**) lets the selected objects fall and settle onto the scene with their real colliders, while everything else stands still. You watch it happen, **Enter** keeps the poses, **Esc** puts the objects back, and the result is one undo step. See [Drop, scatter and snap](docs/EDITOR.md#drop-scatter-and-snap-objects-onto-surfaces).
- **Edit > Physics placement…** adds a random spin, lands objects on meshes without a collider, and scatters copies of a prefab or model inside a circle with a click.
- **Snap to surface** (**End**) puts an object on the surface under the pointer, turned to its normal.
- The CLI and MCP gain `nodes_settle`, `nodes_scatter` and `node_snap_surface`.

### Photo mode and video clips
- A **Photo mode** component, or `App.PhotoMode.Enable()`, gives the player a camera of their own: the game stands still or slows down, and the camera flies or orbits, with roll, field of view, collision and a maximum distance. See [Photo mode](docs/PHOTO_MODE.md).
- Its panel has exposure, colour filters, vignette, depth of field with a click to focus, frames, a logo, hiding the player and stepping their pose. It works with keyboard, mouse and gamepad, and a game adds, removes and restyles its rows as in the settings menu.
- `App.Captures.TakePicture` saves a PNG at the size of the screen or larger, supersampled if you like, with or without the HUD, to the player's pictures, the save folder or a folder of your choice.
- `App.Captures.StartClip` and `StopClip` record the game with its sound to MP4 or WebM at a chosen size and frame rate, and `KeepLast` and `SaveLast` save the last seconds. The encoder runs on a thread of its own, and `Stats` tells what recording costs. No new library: it uses the FFmpeg that plays the videos.
- `PictureSaved`, `ClipSaved` and `Failed` tell the path of each file or what went wrong.
- The web player has the same photo mode and offers pictures and clips as downloads. It also passes the function keys to the game now.
- The Sandbox's `post` scene shows it: **O** opens the photo mode, **Y** records a clip, and **R** holds the last seconds and then saves them.

### Android groundwork
- Vultured does not run on Android yet, but the parts of the port that need no phone are done. [Android status](docs/ANDROID.md) lists them, what is left and what the next step needs.
- The game checks the graphics card when it starts. If the card or its driver lacks something the renderer needs, or there is no Vulkan driver, the game stops with one message that names it, instead of failing later. See [GPU requirements](docs/ANDROID.md#gpu-requirements).
- `VULTURED_ALLOW_UNSUPPORTED_GPU=1` starts the game anyway, to try a card that is not supported.
- The window's swapchain follows what the display supports for transparency, rotation and color format, and is no longer created again on every frame when the driver calls it suboptimal.
- The desktop player's asset pack and app are in a library, `Vultured.PlayerCore`, that a player for another platform can use. Exports contain one more file, `Vultured.PlayerCore.dll`.

### Changing scenes
- A scene loaded after another one is lit by its own sky from its first frame. Under steady clouds, ambient light and reflections could keep the sky of the scene before for up to ten seconds.
- Fog noise, clouds and screen-space effects also start over with the new scene, and `Scene.Clear` starts animated tiles from their first picture.
- Ending a scene no longer brings back a terrain that the game had already removed from the renderer, which could crash the next frame.

### Faster starts
- The cache of compiled pipelines starts over when it passes 64 MB. It kept the pipelines of every shader that had changed since and slowed each start down. A run that compiles nothing new no longer writes it.

### 2D editor workflow
- The scene view has a **2D mode** (key **2**), on by default in projects made from a 2D template: an orthographic view of the XY plane with zoom steps on whole pixels, a pixel grid, a tile grid, and snapping to either. See [Work in 2D](docs/EDITOR.md#work-in-2d).
- A click selects the sprite drawn on top, and another click the one below. The **Rect** tool resizes, moves and turns a sprite, and moves its pivot without moving the picture.
- The hierarchy shows the sorting layer and order of sprites and edits them in place. **Bring forward**, **Send backward**, **Bring to front** and **Send to back** have shortcuts, and each sorting layer can be hidden or locked in the scene view.
- The **Sprite slicer** cuts an image automatically around its opaque parts, with a grid or by hand, and sets pivots and nine-slice borders. See [Sprites](docs/SPRITES.md#cut-an-image-into-regions).
- Drag an image into the scene view for a sprite, or several for an animated sprite with its atlas and clip. An `.atlas` can pack chosen images with `Images`. It follows them when you move them, and **Problems** names the ones that are missing.
- The clip preview has a timeline to scrub, with frame durations you drag and events.
- The points of 2D colliders, freeform lights and shadow casters snap to the 2D grid, and **2D physics** outlines the colliders over the scene view, with joints and contacts in Play.
- The CLI and MCP gain `sprite_pick`, `sprite_order_list`, `sprite_order`, `sprite_rect`, `sprite_create`, `sprite_slice`, `sprite_region_set`, `sprite_clip_edit`, `sprite_clip_sample` and `outline_2d_edit`. `scene_view` sets the 2D mode, and `project_configure` has `sceneView2D`.

### Custom shaders
- A material can draw with a shader of your own. **New > Shader** writes a `.shader.glsl` file with one surface function, and the engine adds its lighting, shadows, fog, instancing and skinning. Optional functions move the vertices and the UVs, and `#pragma unlit` leaves the lighting out. See [Custom shaders](docs/SHADERS.md).
- The parameters a shader declares (numbers, vectors, colours, toggles and textures) appear in the inspector. Material instances and **Material overrides** change them one by one.
- The vertex colours of a mesh reach the shader as `i.color`. Surface graphs multiply their colour by them too.
- Scripts use `App.CreateShaderMaterial`, `Material.Parameters`, `App.SetShaderParameter`, `App.GetShaderParameter` and `App.ResetShaderParameter`, on desktop and in the browser.
- A shader reloads when you save it, in the editor and in Play. When it does not compile, its objects draw a magenta checker, and **Problems** and the inspector show the error with its line.
- The browser draws the same asset from a WGSL twin, `Name.shader.wgsl`, that you write beside it. The build report names the shaders that have none.
- Exports compile the custom shaders and surface graphs of the game, stop at one that does not compile and keep the results, so unchanged shaders are not compiled again. The desktop player starts faster and leaves out the 7 MB GLSL compiler when nothing needs it.
- The CLI and MCP gain `shader_create` and `shader_inspect`, and `asset_list` lists the shaders.
- In the Sandbox `materials` scene, **9** opens a dissolve, a scrolling hologram and a vertex wobble.

### Model import settings and glTF materials
- Importing a model opens a dialog with a **report**: triangles, vertices, materials, textures, skeletons, clips, colliders, size in meters and video memory. It warns about missing files, features that are not imported and sizes that look like a unit mistake. The warnings also reach the Problems list. See [Models](docs/MODELS.md).
- Each model has **import settings**: scale, unit and axes, merged or kept hierarchy, calculated normals and tangents, welding, vertex order, lightmap UVs, clips with ranges, loop and root motion, material replacement, colliders, cameras and lights. Changing them imports only that model again, and scenes keep their nodes and overrides.
- Colliders can be a box, follow the mesh, wrap it in one hull or split it into **convex pieces**, and **One body** gives the whole model a single physics body with a shape for each part.
- **Vertex colors** multiply the albedo, on desktop and in the browser. **Vertex colors** on a material turns them off, and `Vertex.Color` sets them on your own meshes.
- glTF import gains the second UV set, emissive strength, specular, unlit, diffuse transmission, material variants, cameras and lights, and names what it leaves out. A texture that comes as WebP, KTX2 or DDS with a PNG or JPEG beside it imports from that one.
- **Material variant** on a model picks one of its glTF variants. Scripts use `App.GetModelVariants` and `App.SetModelVariant`, and read a report with `App.GetModelReport`.
- The CLI and MCP gain `asset_model_report`, `asset_model_configure` and `model_variant`, and `asset_import_file` takes `settings`.
- The browser does not draw transmission, volume, anisotropy, iridescence, double-sided materials or the textures of clear coat and sheen.
- In the Sandbox `materials` scene, **8** opens an imported model with all of this.

### Several colliders per object
- The **Colliders** component gives a body as many shapes as it needs, on its own node or on the nodes below it. Each has a name, a place, a layer, a trigger switch, friction and a surface type. See [Colliders](docs/COLLIDERS.md).
- The **Convex pieces** shape splits a mesh into convex hulls that follow it, so a moving bowl holds what falls into it. Quality, number of hulls, vertices and resolution are settings. The hulls are kept in the Library and packed by exports.
- **Density** on a Physics body works its mass out from its shapes, also when they change.
- Scripts add, move, switch and remove shapes with `PhysicsBody.AddCollider`, `FindCollider` and `Colliders`. Raycasts, sweeps, `Collision` and `ContactPoint` name the shape they hit, and `OverlapSphereColliders` lists shapes.
- The inspector lists the shapes of a body, **Fit to mesh** sizes a box, sphere or capsule, and the scene view has handles for each shape and draws every hull in its own colour.
- The CLI and MCP gain `collider_list`, `collider_fit` and `collider_split`, and `physics_query` names the shape.
- `RaycastAll` and the sweeps that return every hit list the hulls of one shape once.
- Fixed: selecting a dynamic body could close the editor when one of its settings had its default value.
- In the Sandbox `physics` scene, **K** opens a yard with a chair, a tub and a bowl that catch balls.
- In the browser the shapes and hulls answer queries, triggers and character controllers. It has no simulation of 3D bodies.

### Underwater view and caustics
- Below the surface of any **Water** the view changes: fog and tint from the water's colours, light that fades with depth, god rays, floating specks, the surface seen from below with its round window to the sky, and a waterline when the camera is half in. It is on for every water. See [Underwater](docs/UNDERWATER.md).
- **Caustics** throws the sun's moving light patterns on what lies under the water, and fainter ones on what is just above it. They follow the waves and the wind and need no texture. They are off until you raise the setting.
- Rain and snow stop at the surface when the camera is under water.
- Each water has its own settings in **Water → Underwater view and caustics**, or `WaterSettings.Underwater` from a script.
- The sound is muffled while the listener is under water. A mixer snapshot named `Underwater` replaces the built-in one, and **Muffle sound** turns it off.
- Scripts use `Scene.Underwater` (`IsSubmerged`, `Depth`, `Entered`, `Left`), `App.GetSubmersion`, `App.IsUnderwater`, `WaterBody.DepthAt` and `App.Mixer.IsUnderwater`.
- The browser draws the same view and patterns for every water it draws, so not for the `Realistic` sea.
- In the Sandbox `water` scene, **K** dives to a sunken colonnade.

### Light channels and IES profiles
- Lights choose what they light (`Channels`) and, separately, what casts their shadows (`ShadowChannels`). A Mesh renderer follows its node's layers or has light channels of its own (`LightChannels`), and the fog has `Scene.Rendering.Fog.LightChannels`. The masks apply to direct light, shadows, ray-traced light, fog, reflection probes and lightmap bakes, on desktop and in the browser. Existing scenes look the same.
- Point and spot lights take the shape of a real lamp from an IES photometric file (`.ies`, LM-63 from 1986 to 2019, types A, B and C). `UseProfileIntensity` takes the strength from the file's candela values too. Three profiles come with the engine: `builtin:NarrowSpot`, `builtin:WallWasher` and `builtin:ShadedBulb`.
- Scripts use `App.LoadLightProfile`, `Light.Profile`, `Light.Channels` and `Light.ShadowChannels`, and build a profile with `LightProfile.Create`.
- The editor imports `.ies` files, previews the shape of their light with candela, lumens and beam angle, and packs the ones a build uses. New tools: `asset_import_light_profile` and `light_profile_read`.
- The Sandbox `lighting` scene has a **Light profiles** view. See [Light channels and IES profiles](docs/LIGHT_CHANNELS.md).

### Tests for your game
- A project's `Tests` folder holds C# tests that play its scenes: load a scene, step frames or seconds, press actions, keys, the mouse, touch or a gamepad, wait for a condition, check values and compare the picture with a reference image. See [Test your game](docs/TESTING.md).
- Every test runs in a fresh game without a window, sound or save games, and does the same on every run. Exported games never contain the tests.
- **View → Tests** lists and runs them, and shows why one failed with the picture of that moment, or the new picture, the reference and their difference.
- The CLI and MCP gain `tests_list` and `tests_run`, by name or by scene, with a time limit for each test. The results are JSON and JUnit XML with logs and pictures, and the exit code tells CI whether all passed.
- Each project template comes with an example test.

### Captures from any side
- `render_capture` takes a camera position and target, nodes to frame, a scene camera, or angles such as `front`, `top` and `perspective`. One call can return several pictures or one contact sheet. See [Capture pictures of a scene](docs/EDITOR.md#capture-pictures-of-a-scene).
- `labels` draws the names and bounds of the objects and returns them, and `isolate` shows only the chosen nodes. Both work with the debug views.
- The camera of the editor's scene view never moves for a capture, and a picture has the size you ask for on any screen.

### 2D project templates
- **2D platformer** (`2d-platformer`) is a small level to run, jump and push crates through, with auto-tiled ground, slopes, one-way planks, animated character clips, embers, thorns, checkpoints, a goal, parallax and 2D lights with shadows. It plays with the keyboard, a gamepad or a finger, opens the settings menu with Esc, and exports for desktop and the web.
- **2D empty** (`2d-empty`) is an orthographic camera, one sprite and four sorting layers.

### Surface types
- A **surface type** asset says what a material does when something touches it: friction, bounce, sounds for footsteps, impacts and slides, prefabs to spawn and a decal to leave. Bodies, 3D and 2D colliders, tiles and terrain layers name one in **Surface**. See [Surface types](docs/SURFACES.md).
- Impacts and slides play by themselves, within limits for voices and prefabs. **Scene → Surface effects** sets the limits and the response of each pair of surfaces.
- Scripts use `App.Surfaces.Footstep` and `Impact`, and hear every effect through `Played`. An animation event named `footstep` steps for the character that carries the model. `Types.Register` makes or replaces a type at runtime.
- Raycasts, shape casts, `Collision` and `ContactPoint` tell the `Surface` they hit.
- The CLI and MCP gain `surface_type_read`, `surface_type_set` and `surface_effects_set`.
- The browser plays footsteps, script impacts and everything in 2D. It has no simulation of 3D bodies or terrain, so those make no impacts there.
- In the Sandbox `physics` scene, **U** opens a walk over four surfaces.

### Spring bones
- The **Spring bones** component swings hair, tails, straps and capes over the animated pose. Chains are found by name or pattern, on the bones of a model or on plain nodes. See [Spring bones](docs/ANIMATION.md#spring-bones).
- Each chain has stiffness, damping, drag, gravity, inertia, an angle limit and stretch, with curves along its length. Sphere and capsule colliders and a floor keep it out of the body.
- The swing looks the same at any frame rate, holds in a pause, survives teleports and follows Wind zones, with the global wind as an option.
- Scripts use `App.GetSpringBones(node)` and `Reset()`. A script, a tween or a saved game always sees the pose it gave a node, without the swing.
- The inspector proposes chains from the names of the bones. The browser runs the same component.
- In the Sandbox `animation` scene, a character wears a cape and a ponytail.

### Cables and ropes
- The **Cable** component hangs a cable between two nodes. **Static** draws the resting curve once; **Simulated** swings, collides, pulls the bodies it holds and breaks over a tension you set. See [Cables and ropes](docs/CABLES.md).
- Scripts use `Scene.CreateCable` and `App.GetCable(node)`: change `Length` to wind it, `Attach`, `AttachAt`, `Detach`, `Pin` or `Cut` it, and read `Tension` and `Points`.
- Cables are drawn as smooth tubes with a material and shadows, lean in the wind, and also work with 2D bodies.
- The scene view moves the end of a cable with a handle.
- In the Sandbox `physics` scene, **Y** opens a yard with a crate on a rope, a winch and wires.
- In the browser a cable hangs, swings and follows its nodes, but there are no simulated 3D bodies for it to pull.

### One wind for the whole scene
- `Scene.Wind` is the air of a scene, with a velocity, gusts and turbulence. `Scene.Wind.At(position)` tells what blows at any point, and scripts can pass an `IWind` of their own to cloth and cables. See [Wind](docs/WIND.md).
- The **Wind zone** component adds a local stream, a blast or a whirlwind. Scripts use `Scene.CreateWindZone` and `App.GetWindZone(node)`.
- Grass, plants, cloth, particles, cables and spring bones bend to the zones. The global wind is an option where scenes from before must keep their look. Force zones, volumetric fog and the realistic ocean follow the wind with **FollowWind**.
- Volumetric fog drifts on from where it is when its wind changes, instead of jumping.
- `Scene.Wind.ShowArrows` draws the wind. In the editor, **Scene → Wind** replaces **Cloud wind** and shows the arrows while you edit.
- `environment_set` takes the gust settings and `presentation_set` takes `fogFollowsWind`.
- In the Sandbox `weather` scene, **5** opens a wind field with a rolling fan, and **H** adds boxes that slide with the air. **H** in `water` and **G** in `atmosphere` let the sea and the fog follow the wind.

### Phones and gamepads in the browser
- The web player fits the screen of a phone, keeps the browser's own gestures off the canvas, and goes fullscreen and turns the sound on with the first tap. See [Phones and gamepads](docs/WEB.md#phones-and-gamepads).
- Gamepads work in the browser as on desktop, with several players, rumble and rebinding.
- Actions with the **Look** role follow a dragged finger. Actions can also bind `Touch/DragX` and `Touch/DragY`.
- Scripts read `App.Window.IsHandheld` and `SafeArea`, and set `Orientation` and `MaxPixelRatio`. The GUI keeps clear of the notch through `App.Gui.SafeArea`.
- A hidden tab pauses the game and writes the player's settings.
- **Phones and sharp screens** in the build settings has the orientation, the sharpness, an installable export with a manifest and icons, and a mobile preset that picks a quality tier. Add `?mobile` to the address to try the preset on a computer. The CLI and MCP gain `project_web` and `project_web_set`.
- The picture has at most 2 pixels per CSS pixel unless the project says otherwise.
- The page says why it cannot start: no WebGPU, an address without HTTPS, or graphics hardware that is too limited.
- This was tested in desktop Chrome in the shape of a phone, not on a real phone yet.
- In the Sandbox `ui` scene, **Z** puts a phone's notch around the picture.

### Tone curves and quality tiers
- Tone mapping gains **AgX**, which keeps the hue of bright colours, and its **AgXPunchy** and **AgXGolden** looks, on desktop and in the browser. In the Sandbox `post` scene, **B** steps through the curves.
- **Quality tiers** limit what scenes ask the renderer for: the resolution, shadows, fog, post effects, level of detail and more. Projects start with Low, Medium, High and Ultra; **Project → Quality** changes them, adds others and picks one for desktop and one for the web. See [Quality tiers](docs/QUALITY.md).
- **Automatic quality** lowers the resolution and then the tier to hold a frame rate, and goes back up when there is room. It is off until the player, a script or the project turns it on.
- Scripts use `App.Quality`. `App.Options.Quality` is the name of a tier, and the settings menu lists the tiers of the game.
- The CLI and MCP gain `project_quality` and `project_quality_set`.
- In the Sandbox `post` scene, **U** steps through the tiers and **I** turns on the automatic mode.

### 2D lights and soft shadows
- A **Light 2D** lights lit sprites and tilemaps: a point, a spot, a global light, a polygon or the shape of an image, each with its colour, intensity, height for normal maps and the sorting layers it reaches. See [2D lights and shadows](docs/LIGHTS2D.md).
- A **Shadow caster 2D** blocks them with an outline from the sprite's opaque pixels, from the solid tiles of a tilemap or drawn by hand. Shadows soften with the distance and the size of the light, and a caster can shade itself or not.
- Lights multiply the sprite's colour or add their own over it. **Scene → Sprites → Lit by** leaves sprites to the 2D lights alone.
- Sprites gain **Emission** with a map, and an additive **Blend**.
- Scripts use `Scene.CreateLight2D`, `App.GetLight2D(node)`, `App.GetShadowCaster2D(node)` and `Scene.Rendering.SpriteLighting`. `RenderStats.Lights2D` and `ShadowEdges2D` count them.
- The editor has inspectors, gizmos and corners to drag in the scene view. `node_add` takes the 2D lights and `presentation_set` takes `spriteLighting`.
- The browser draws the same lights and shadows, with 8 light images instead of 32.
- In the Sandbox `2d` scene, **N** opens a tile level at night, and **Y** adds 64 lights and 2,000 casters.

### 2D physics
- **Rigid body 2D**, **Joint 2D** and **Character 2D** components simulate bodies in the XY plane, with the same components and scripts on desktop and in the browser. See [2D physics](docs/PHYSICS_2D.md).
- Colliders are boxes, circles, capsules, polygons (also concave) and edges, with friction, bounce, triggers, one-way platforms and the project's collision layers.
- Joints are hinges, rods and ropes, springs, sliders, wheels and fixed joints, with limits, motors and a force they break at.
- The character walks slopes and steps, rides moving platforms, pushes bodies and has coyote time and jump buffering.
- Solid tiles of a tilemap stop 2D bodies and characters along one outline, so nothing catches on the seams.
- Scripts use `Scene.CreateBody2D`, `Scene.Gravity2D`, `App.GetBody2D`, `App.GetJoint2D`, `App.GetCharacter2D` and `App.Physics2D`, which has raycasts, shape casts and overlaps. `OnCollisionEnter`, `OnTriggerEnter` and the other callbacks work for 2D bodies too, and saves keep their velocity.
- The scene view shows 2D colliders and joints and edits collider sizes and points with handles. **Scene → 2D physics** sets the gravity. The CLI and MCP gain `physics_2d_set`.
- In the Sandbox `2d` scene, **E** opens a yard with crates, a hinge bridge, a cart and a platformer character. In the web sample, **7** drops crates and throws a disc at them.

### Material instances and per-object overrides
- A material can follow a **Parent** and change only some of its settings. Save the parent and every instance changes, through as many levels as you need. The inspector ticks what an instance overrides; untick a setting to go back to the parent's. See [Material instances](docs/EDITOR.md#material-instances).
- **Material overrides** on a Mesh renderer change colour, emission, metallic, roughness, UV placement and textures on one object, without a new asset.
- Scripts use `App.CreateMaterialInstance`, `Material.Revert`, `App.SetMaterialTexture`, `App.SetMaterialOverrides`, `App.ClearMaterialOverrides`, `App.GetMaterialValues` and `App.GetMaterialSlots`, on desktop and in the browser.
- On desktop, objects with the same mesh and parent material share one instanced draw call when only their colours, numbers or UV placement differ.
- `App.SetMaterialAlbedo` now also reaches objects with Dynamic layers or a baked lightmap that were already drawn.
- The CLI and MCP gain `material_asset_revert`, and `material_asset_write` accepts a `parent`.
- In the Sandbox `materials` scene, **7** opens a row of objects that share one parent.

### Reflection probes
- The **Reflection probe** component takes a picture of its surroundings that surfaces in its box or sphere reflect in place of the sky, so rooms stop reflecting the sky. **Box projection** keeps the reflections on the walls of the room. Two probes blend by priority, volume and blend distance, under mirrors, ray-traced and screen-space reflections. See [Reflections](docs/REFLECTIONS.md).
- **Bake reflection probes** in the Bake panel and `reflections_bake` in the CLI store the pictures with the scene, and exports include them. Realtime probes take new pictures at their own rate, within `Rendering.ReflectionProbeFaceBudget` faces per frame.
- Scripts create probes with `Scene.CreateReflectionProbe`, change and re-capture them through `App.GetReflectionProbe(node)`, and read which ones reach a place with `App.GetReflectionProbes(position)`.
- The web player reflects baked probes with the same blend and box projection. It takes no pictures at runtime. The build report names probes that the bake does not have.
- The web player now needs 23 sampled textures per shader stage instead of 22.
- The `reflections` Sandbox scene has two rooms that show the probes with and without box projection.

### Prefab editing and overrides
- **Open prefab** edits a prefab on its own in the scene view, under a neutral preview light, with a bar that leads back to the scene. It has its own undo, recovery copies and problems.
- Prefab instances track every change on its own: properties of nodes, components and scripts, added and removed components, behaviours and nodes, new parents and the order of nodes. A change to the prefab reaches every instance that does not override that property.
- The inspector marks overridden values. Revert each one, or apply it to the prefab, its base or the nested prefab it comes from. The instance lists all its overrides, with **Apply all** and **Revert all**.
- **Apply all** and **Revert all** leave the name, position and rotation of the instance alone. A vector is now overridden as a whole instead of per axis.
- Scripts read `Node.PrefabSource`, `Node.IsPrefabInstance` and `Node.PrefabRoot`, in exported games too.
- **Problems** lists prefabs that do not load or have components with invalid settings, and opens the prefab at the node.
- CLI and MCP: `prefab_open`, `prefab_close` and `prefab_overrides`; `prefab_apply` and `prefab_revert` take a `path`, and `prefab_apply` an `asset`. Every operation on the nodes of a scene also takes the path of a prefab.

### Settings menu and accessibility
- `App.SettingsMenu.Open()` shows a ready-made settings screen: display, a volume per mixer bus, controls and accessibility. The UI widget kind **SettingsButton** opens it without a script. See [Settings menu and accessibility](docs/PLAYER_SETTINGS.md).
- The player rebinds every action for keyboard, mouse and gamepad. When a control is in use, the menu offers to swap, share or cancel.
- A game adds its own rows and pages with `Section(name).AddToggle`, `AddSlider`, `AddChoice` and `AddButton`, and reads them with `Get`. Values stay in `App.Settings` and apply at the next start.
- `App.Options` holds text size, high contrast, a colour filter for colour-blind players, camera shake, motion blur, quality, sensitivity, inverted look and toggled holds. **Player options** in the **Project** tab sets a project's defaults.
- Gamepads move the focus and press widgets in every dialog and open list of the GUI. `App.Gui.GamepadNavigation` turns this on for other screens.
- Input actions have a role: **Look** follows the player's sensitivity and inverted look, and **Hold** can become a toggle. `Rebind` takes a `timeout`, and `InputRebind.Previous` tells what was bound before.
- Widgets of your own should draw with `gui.ActiveTheme`, which has the player's text size and contrast applied, instead of `gui.Theme`.
- In deterministic runs, an input script now drives the GUI too, and the options start with the project's defaults.
- The browser has the same menu. Rows that do nothing there are faded and say why, and the quality is Low or High.
- The CLI and MCP gain `project_options` and `project_options_set`, and `input_action_set` takes `role`. In the Sandbox `ui` scene, **I** opens the menu.

### Sandbox
- Fix the scripting scene: waves that wash over the island no longer push its crates and glowing bodies around.

### Tilemaps, auto-tiling and the tile palette
- The **Tilemap** component draws a grid of tiles in up to 32 layers, unlit or lit with a normal map, on desktop and in the browser. Its layers sort among the sprites. See [Tilemaps](docs/TILEMAPS.md).
- A `.tileset` asset makes tiles from the regions of an image or atlas, with weighted variants, animation frames, a collision shape and properties of your own.
- Rule tiles pick their image from their neighbours: 47 images with inner corners, or 16 for sides or corners.
- `Scene.CreateTilemap` makes a map from a script, and `App.GetTilemap(node)` reads and changes it: `GetTile`, `SetTile`, `Fill`, `FloodFill`, `GetProperty`, `WorldToCell` and more.
- Solid tiles join into a few static colliders that bodies, characters and raycasts meet. A character jumps through a one-way platform from below.
- **View → Tile palette** paints in the scene view with a brush, rectangle, fill, eraser and picker.
- Only the chunks in view draw. `RenderStats.TileChunks` counts them.
- The CLI and MCP gain `tileset_read`, `tileset_set`, `tileset_tile_set`, `tilemap_read`, `tilemap_set`, `tilemap_fill`, `tilemap_clear` and `tilemap_layer_set`.
- In the Sandbox `2d` scene, **T** opens a tile level and **M** adds a map of 512 by 512 tiles.

### Sprite animation and the 2D camera
- The **Sprite animator** component plays flipbook clips of atlas regions, once, in a loop or back and forth, with a time and an optional event per frame. Scripts use `App.GetSpriteAnimator(node)`, and events reach `OnAnimationEvent`. See [Sprites](docs/SPRITES.md#animate-a-sprite).
- Image import reads the JSON that Aseprite exports: frames become regions, tags become clips and cel user data becomes events. `SpriteClip.FromStrip` and the inspector make clips from a strip.
- The inspector builds clips frame by frame, with a preview.
- The **Camera 2D** component follows a node with a dead zone, look-ahead and smoothing, stays inside bounds and shakes with `App.GetCamera2D(node).Shake`.
- Its pixel-perfect mode enlarges the art by whole numbers, and **Draw at art resolution** renders at the size of the art first.
- `Sprite.Parallax` moves a background layer slower or faster than the camera.
- The CLI and MCP gain `sprite_clip_strip`, and `sprite_regions` also lists the clips.
- In the Sandbox `2d` scene, **W** opens a side-scrolling level.

### Audio mixer, streaming music and acoustic zones
- Sounds play through buses: Master, Music, SFX, Voice, UI or your own. **View → Mixer** sets volume, mute, pitch, filters, reverb, compressor and ducking, with solo and live meters. See [Audio](docs/AUDIO.md).
- `App.Mixer` changes the buses from a script. Snapshots fade the whole mix over a time you choose, and `UserVolume` is saved in `App.Settings`.
- OGG, MP3, FLAC, Opus and M4A files stream. `App.Music` crossfades between tracks and loops after an intro.
- An **Acoustic zone** gives a box or sphere its own echo and treble loss, blended at the border. **Occlusion** on an Audio source muffles it behind walls.
- `App.GetAudioSource(node)` and `App.GetAcousticZone(node)` reach them from scripts. Sounds added at runtime with `Node.Add` now play.
- The desktop now mixes in stereo itself, so OpenAL's HRTF and surround output no longer apply.
- The CLI and MCP gain `project_audio` and `project_audio_set`. The Sandbox has a new `audio` scene.

### Virtual cameras and camera shake
- A **Virtual camera** has a lens, a priority, a way to move (still, follow, orbit, first person, or a dolly on a spline or between two points) and a look-at with dead and soft zones. Orbiting cameras stay out of walls. See [Cameras](docs/CAMERAS.md).
- The one with the highest priority is shown, with a blend for each pair of cameras. Scripts use `App.Cameras`, `App.GetVirtualCamera(node)`, `Scene.CreateVirtualCamera` and `Scene.Cameras`.
- `App.Shake` shakes the whole picture or from a point, and the **Camera shake source** component does it from a node. `App.ShakeScale` is a player setting, saved with the others.
- While a virtual camera is live it owns the main camera. A **Camera 2D** on the main camera then only adds its shake and keeps the pixel grid, and moves back to its target smoothly when the virtual camera lets go.
- The editor has inspectors, gizmos and **Scene → Cameras**, and the CLI and MCP gain `cameras_set`.
- The browser looks for walls with five rays instead of a sphere.
- In the Sandbox `actors` scene, **T** starts the station, **B** goes to the next camera and **N** sets off a blast.

### Debug views and camera preview
- The scene view can show unlit colour, wireframe, normals, roughness, metallic, ambient occlusion, depth, motion vectors, lighting only, shadow cascades, overdraw, mip level, texel density, lightmap density and lights per pixel. Choose one from the palette button. See [Debug views](docs/DEBUG_VIEWS.md).
- Scripts set `Scene.Rendering.DebugView` or `View.DebugView`, which are not saved. `render_capture` takes `debugView`, and the Sandbox and the editor's `play` and `edit` take `--debug-view`.
- A selected camera shows its live picture in a corner of the scene view. Resize it or pin it.
- **App view while editing**, in the scene view's **View** menu, opens the game view without Play.
- The CLI and MCP gain `scene_view`.
- The browser draws eight of the views. For the others it keeps the lit picture and logs a warning.
- In the Sandbox lighting scene, **U** and **Y** step through the views and **X** opens a lit view in the corner.

### Post volumes and automatic exposure
- A **Post volume** changes the image settings you tick in or near a box or sphere, or everywhere. Volumes blend by priority, weight and distance. See [the editor guide](docs/EDITOR.md).
- `Scene.CreatePostVolume` makes one from a script, `App.GetPostVolume(node)` changes it and `App.GetBlendedPost()` reads the result.
- **Automatic exposure** adapts to the picture, with centre-weighted or average metering, limits, compensation and a speed for each direction. It is off by default. `Scene.ExposureMeter` reads it, and `Reset()` adapts at once.
- Colour grading gains tint, lift, gamma, gain and a colour table (LUT) from an image or `ColorLut.Create`.
- `presentation_set` and `component_set` take the new settings.
- The browser blends the same volumes and meters the main camera. Overrides of depth of field and motion blur do nothing there.
- In the Sandbox post scene, **X** walks between two volumes, **J** changes a weight, **K** toggles automatic exposure and **L** the colour table.

### Sprites, atlases and sorting layers
- The **Sprite** component draws an image or a region of an atlas with tint, flip, pivot, pixels per unit, nine-slice and tiled modes, unlit or lit with a normal map, on desktop and in the browser. See [Sprites](docs/SPRITES.md).
- `Scene.CreateSprite` makes one from a script, and `App.GetSprite(node)` changes its region, texture and settings.
- Import settings cut an image into named regions by a grid or JSON, with extruded edges and padding. An `.atlas` file packs a folder of images into one texture.
- Sprites sort by the project's sorting layers, by order, and by depth or height (`Scene.Rendering.SpriteSort`). **Project** edits the layers and `App.SortingLayers` changes them while the game runs.
- Sprites that share a texture draw in one call. `RenderStats.Sprites` and `SpriteDraws` count them.
- A click in the scene view selects the sprite on top. The CLI and MCP gain `sprite_atlas_set` and `sprite_regions`, and `asset_import_configure`, `project_layers_set` and `presentation_set` take the sprite settings.
- The new Sandbox `2d` scene shows all of this; **B** adds 10,000 sprites.

### UV tiling, texture transforms and triplanar mapping
- Materials repeat, move, turn and scroll their textures: `Material.Uv`, with `Material.NormalUv` for a normal map of its own, and the same fields in the inspector.
- `Material.Projection` projects the textures along three axes, in world or object space, for rocks, terrain props and scaled walls without usable UVs. `TriplanarScale` and `TriplanarSharpness` set the tile size and the blend. Triplanar surfaces have no parallax or tessellation.
- glTF files bring their `KHR_texture_transform`. Models are imported again the first time you open a project.
- Cutout shadows, outlines, ray-traced hits and the browser follow the mapping.
- The Sandbox materials scene has a sixth view for it: **U** changes the mapping of a wall and **J** the projection of a rock.

### Inverse kinematics, look-at and foot placement
- `TwoBoneIk` makes a hand or foot reach a node, `LookAtConstraint` turns the head to one, and `FootPlacement` puts the feet on uneven ground. See [Constraints](docs/ANIMATION.md#constraints).
- Add them on the Animator card, with a preview in Edit mode, or with `AddConstraint`, `FindConstraint` and `RemoveConstraint`. They run after `Update` and physics and before `LateUpdate`.
- Feet stand on colliders and terrain; in the browser, on the colliders of **Body** components only.
- Objects parented to a bone follow it.
- In the Sandbox animation scene, **F** fades the foot placement, **K** makes an arm point at a lantern and **C** looks closer.

### Force zones, explosions and buoyancy
- The **Force zone** component pushes the bodies, characters and particles inside a box, sphere or capsule: wind, radial, gravity, gravity well, conveyor and drag, with a falloff. Scripts change it with `App.GetForceZone(node)`.
- `App.Explode(position, radius, impulse)` throws bodies and characters, and `CharacterController.Push` throws one character.
- Dynamic bodies now float on **Water**. Clear **Buoyancy** on the water for the old behaviour. **Current speed**, **Water density** and the drags are on the water, and **Buoyancy density** on the body sets how deep it sits.
- The browser applies zones and explosions to characters and particles only, because it simulates no bodies.
- The Sandbox physics scene has a conveyor that **Z** reverses, a fan on **V** and an explosion on **B**. In the water scene the arrow keys drive a boat, **X** follows it and **V** starts a current.

### Problems list and clickable errors
- **View → Problems**, or the count in the status bar, lists script errors, exceptions, missing assets and scripts, scenes that do not load, failed imports, tilesets, sounds and colour tables that cannot be read, shader errors and validation messages. Entries go away when their cause is fixed.
- A click opens the file at its line or selects the node or asset. The status bar says when a problem blocks Play.
- **Preferences → General → Code editor** chooses Visual Studio, VS Code, Rider or a command of your own.
- `App.Problems.Report` lists what only the game can notice.
- The CLI and MCP gain `problems_list`, `problems_clear`, `code_editor` and `code_editor_configure`.

### Window and display
- `App.Window` sets the mode (windowed, borderless or exclusive), resolution, monitor, VSync, frame-rate cap, title and minimum size, lists the `Displays` and raises `Changed`. `Quit()` closes the game. See [Window and display](docs/WINDOW.md).
- What a script sets is saved with `App.Settings` and applied at the next start; `Reset()` goes back to the project's defaults, which the **Project** tab and `project_configure` edit.
- In the editor's Play the game never moves or closes the editor. In the browser, fullscreen starts at the next click or key press.
- The Sandbox ui scene has a station for it on **F**, **X**, **Y**, **U**, **C** and **O**.

### Input actions
- `App.Input` reads named actions (buttons, axes and vectors) from the keyboard, mouse, gamepads and touch, on desktop and in the browser. Actions have composites, dead zones, events and sets you turn on and off. See [Input actions](docs/INPUT.md).
- The actions live in an `.input.json` asset that you edit in the inspector. **Project → Input bindings** chooses the asset, and exports carry it.
- Players can rebind at runtime: `Rebind` waits for a press and reports conflicts, and the changes are saved with `App.Settings`. `Prompt` gives the text and glyph ids for the device in use.
- Several gamepads get player numbers, with events when they connect and disconnect. Rumble works in browsers that support it; the desktop window backend has none.
- New `TouchStick` and `TouchButton` widgets, plus swipe, drag, pinch and tap gestures. A finger on the web canvas no longer scrolls or zooms the page.
- The web player reads gamepads and reports the punctuation and numpad keys.
- The CLI and MCP gain `input_controls`, `input_map_read`, `input_map_write`, `input_map_use`, `input_action_set`, `input_action_remove` and `input_binding_set`. `--input-script` plays gamepads and fingers.
- The Sandbox ui scene has an input station that moves a cube, shows the device in use and rebinds a key.

### Spot and area light shadows, soft at a distance
- Turn on **Cast shadows** on a spot or area light in the inspector, or set `App.GetLight(node)!.CastShadows` from a script. Each light has its own resolution, bias, normal bias, softness and near plane.
- Shadows of point, spot and area lights are sharp where objects touch and widen further away. `ShadowSoftness` is the radius of the lamp in metres for point and spot lights, and a multiple of the rectangle's size for area lights.
- `Scene.Rendering.SpotShadowBudget`, `SpotShadowDistance` and `SoftShadowQuality` control the cost. Shadow maps get smaller with distance and are drawn again only when the light or an object near it changes.
- An area light casts from the centre of its rectangle, up to 65 degrees to each side. The back of a two-sided light casts none.
- The browser keeps these settings but draws no point, spot or area shadows yet, and the build report lists the lights affected.
- The Sandbox lighting scene has a soft shadow studio: **O** switches between soft, hard and no shadows, and **M** changes the quality.

### Project templates
- **New project** shows a card for each template: Empty, Starter 3D, First-person walk, Third-person character, Driving and Web toy, with commented scripts.
- **File → Save project as template…** saves the open project to your templates or to a `.zip`. The **+** button in **New project** adds a template from a `.zip`.
- The CLI has `init --template` and `templates`, and MCP gains `template_list`, `project_create` and `project_save_template`.
- A new project takes its script namespace and assembly name from its name, and its assets get their own GUIDs. Existing projects keep the `Scripts` namespace. A new project can go into a folder that already has files, as long as none has to be replaced.
- During Play in the editor, scripts read the mouse from the corner of the game view, so `Camera.ScreenPointToRay` hits what is under the pointer.

### Edit several objects at once, copy values and save presets
- With several objects selected, the **Object** tab edits the components, scripts, script fields, transforms, tags, layers and bake flags they share. A dash marks a value that differs. Each edit or drag is one undo step, and **Esc** while typing gives every object its own value back.
- Dragging a transform moves each object by the same amount. A typed number sets that axis on all of them.
- Copy and paste the values of a component or script, a single field or a transform, also between editor windows. **Paste … as new** adds the component.
- Presets in `Assets/Presets` keep the values of a component. Apply one to any number of objects, or make it the start of every new component of its type.
- `component_set` and `component_remove` accept `nodeIds`, and the CLI and MCP gain `preset_list`, `preset_save`, `preset_apply` and `preset_default`.

### Groundwork for 2D games
- Orthographic main cameras light the scene correctly on desktop and in the browser: point, spot and area lights, sun shadows, volumetric fog, highlights and soft particles.
- Textures have a filter (linear or point), a wrap mode (repeat, clamp or mirror) and optional mipmaps, in the import settings, in `asset_import_configure` and from scripts: `App.LoadTexture("hero.png", sampling: TextureSampling.PixelArt)`.
- **Web size** sets the largest size of a texture in web exports or keeps it whole. Images with point filtering are no longer made smaller.
- `Scene.Rendering.PostProcessing.ToneMapping` chooses `Aces` or `Neutral`, which shows authored colours unchanged. It is also in **Scene → Image and post-processing** and in `presentation_set`.
- Fixed planar mirrors on the floor, which did not show the lights around them.
- The Sandbox post scene has a pixel-art bay: **G** shows it, **H** changes the filter and **T** the tone mapping. The web sample shows one with **3**.

### Spawn prefabs and nodes at runtime
- `App.Prefabs.Spawn(name, position, rotation, parent)` adds a prefab to the running scene and returns its live root: bodies, sounds, particles, widgets and scripts work as if the scene had loaded with it, on desktop and in the browser. `configure` sets script fields before `Start()`.
- `App.Destroy(node)` removes a node and its children: their scripts get `Stop()` and their bodies, sounds, effects and widgets are freed. It is safe inside any callback, collision and animation events included. Nothing can be spawned under a node that is being destroyed.
- `App.Prefabs.Despawn` keeps an instance for reuse, and `Prewarm` fills the pool ahead of time, with the prefab's meshes and materials loaded.
- `App.Instantiate` copies a node of the scene, and `App.Spawn` makes a node built in code live. `App.Prefabs.Register` names such a node as a prefab.
- `[Asset(AssetKind.Prefab)]` gives a script field a prefab picker. Exports ship the prefabs named in string literals, script fields or `build.extraAssets`.
- Copies of a prefab with an electric arc now connect to their own nodes instead of the original's.
- The Sandbox physics scene has a crate spawner: **N** drops a crate and **X** takes them back.

### Collision callbacks, fixed and late update, timers and time scale
- Behaviours can override `OnCollisionEnter`, `OnCollisionStay`, `OnCollisionExit`, `OnTriggerEnter` and `OnTriggerExit`. In the browser, which simulates no bodies, only what a character touches is reported.
- `FixedUpdate` runs before each physics step and `LateUpdate` after animation and physics.
- `App.Time.Scale` slows down or pauses the game: physics, animation, particles, weather and timers follow it. `UnscaledDelta` and `UnscaledTotal` keep real time for menus.
- `App.After` and `App.Every` plan calls, and scripts can `await App.Delay`, `App.NextFrame` and `App.Until`. Every `await` in a script continues on the game loop and ends with its behaviour.
- `body.Tag` holds the node of a body that a component made.
- Fixed `ContactImpulse` reading wrong data when two bodies touched with several pairs of colliders.
- The Sandbox scripting scene has a launch pad run by one async method; **Y** switches between normal speed, slow motion and pause.

### Save games and player settings
- `App.Saves` keeps named slots: `Save`, `Load`, `Delete` and `List`, with a title, the time, the play time, the scene and an optional thumbnail. `App.Saves.Data` holds the game's own values.
- The **Saveable** component keeps a node's transform, visibility, velocity and script fields. Scripts keep the rest with `ISaveable`. Prefab instances with a Saveable root come back where they were, and destroyed Saveable nodes stay away.
- `App.Saves.Version` and `Migrate` bring older saves up to date.
- `App.Settings` keeps the player's options apart from the slots and writes them by itself.
- Saves go to the user's data folder on desktop and to `localStorage` in the browser. **File → Open save games folder** opens it, and the CLI and MCP gain `save_game_list`, `save_game_read` and `save_game_clear`.
- In the Sandbox scripting scene, **J** hits a tower of crates, **9** saves and **0** loads. See [Save games and player settings](docs/SAVES.md).

### Animation blending, events and root motion
- `animator.Play(name, fade, sync)` crossfades between clips and can keep their steps together. Blend spaces mix clips by one or two parameters set with `SetFloat`. Layers play over a mask of bones or add to the pose below.
- Mark moments of a clip in the inspector or with `AddEvent`, and behaviours receive them in `OnAnimationEvent`. The marks are kept in the model's import settings and survive a reimport.
- Root motion can move the Animator's node, walk its character controller or go to a script.
- The Animator inspector edits all of this and shows it in Play. The CLI and MCP gain `asset_animation_events`, and `asset_model_inspect` also lists bones and events.
- `ModelInstance.Unbind()` also returns the nodes it moved to rest.
- It works in the browser with the same code and allocates nothing per frame.
- The Sandbox animation scene has a mannequin: **T** changes its pace and **G** waves. See [Animation](docs/ANIMATION.md).

### Script fields in the inspector
- The inspector shows the public fields and properties of a behaviour, so nodes can share one script with different values. The scene saves the values that differ from the script's defaults and sets them before `Start()` in Play, in the desktop player and in the browser. Supported types: `bool`, `int`, `float`, `double`, `string`, enums, `Vector2`/`3`/`4`, `Quaternion` (in degrees), colours, assets and nodes.
- `[Range]`, `[Tooltip]`, `[Header]`, `[HideInInspector]`, `[SerializeField]`, `[Color]` and `[Asset(AssetKind.Texture)]` control how a field is edited. The inspector and the CLI refuse new values outside `[Range]`; a value a scene already holds stays in use until you edit it. A dot marks a value saved on the node; right-click its label to go back to the script's default.
- After you rename a field or change its type, the scene still loads: the old value is kept, reported in the console and listed in the inspector, where **Remove unused values** deletes it. Prefab instances override each field separately, and asset renames and exports follow assets used in script fields.
- Scripts can use `App.AddBehaviour<T>(node, script => ...)` to set fields before `Start()`, and `node.SetBehaviourField<T>` and `node.GetBehaviourField<T>` for the saved values. The CLI and MCP gain `script_fields` and `script_field_set`.
- The Sandbox scripting scene has three pinwheels that share one script and differ only in their fields.

### Autosave and crash recovery
- The editor keeps recovery copies of scenes with unsaved changes, written every 60 seconds, after 20 edits and before Play. They stay out of Git and never touch the scene file. Saving the scene or closing the editor normally removes them.
- After a crash, opening the project lists the copies newer than their scene file. Restore one as an unsaved change you can undo, show what it changes, discard it or decide later. **File → Recovery copies…** opens the list again.
- **Preferences → General → Autosave** turns copies on or off and sets the interval, the number of edits and the folder.
- The CLI and MCP gain `scene_recovery_list`, `scene_recovery_restore` and `scene_recovery_discard`.
- Saving a scene flushes it to disk before replacing the old file, to protect it from a power cut during a save.

### Continuous collision, axis locks and body settings
- Bullets and thrown props no longer have to pass through thin walls: set **Collision detection** to Continuous on a Physics body, or `App.GetBody(node)!.CollisionDetection = CollisionDetection.Continuous` from a script. Speculative also works on kinematic bodies. Discrete stays the default, and only the bodies that ask for sweeps pay for them.
- `LockedAxes` stops a body from moving along or turning about the world axes you choose, for example `BodyAxes.PositionZ | BodyAxes.RotationX | BodyAxes.RotationY` to keep it in a plane.
- Bodies also have `LinearDamping`, `GravityScale` (0 turns gravity off), `MaxLinearVelocity`, `MaxAngularVelocity`, `SleepThreshold`, `Sleep()` and `WakeUp()`. The Physics body component stores all these settings plus **Start asleep**, the solver iterations and overrides for the centre of mass and inertia, and the editor shows them when the body is not static.
- Fixed `PhysicsBody.InertiaTensor` acting about rotated axes when the body also had an off-centre centre of mass or a rotated collider. It now always acts about the body's axes.
- Fixed an exception when a number outside the allowed range was typed into `PhysicsInspector`; it is clamped instead.
- Creating a joint no longer lowers solver iterations that a script had set above the joint's own minimum.
- The web player keeps the values but does not simulate rigid bodies, so they have no effect there.
- The Sandbox physics scene has a bay with a bullet and a box on a rail: **C** switches continuous collision and **P** the plane lock.

## v0.1.8 — 2026-12-13

### Editor
- New projects and the launcher use the Vultured theme with larger type, graphite panels and lime highlights. Existing theme choices and saved layouts still work. Small windows share dock tabs, compact the toolbar and keep build actions visible while scrolling.
- Press **Ctrl+K** to find commands by name or shortcut. Use **Preferences → Shortcuts** to search and rebind them. The status bar opens filtered errors and warnings in the console.
- Press **Ctrl+F** to filter the hierarchy by name, component or script (`t:mesh`), or tag (`tag:enemy`). **Ctrl+L** searches files and **Ctrl+I** brings the Inspector to the front. **Enter** selects a single result and **Ctrl+A** selects matching objects. **Ctrl+Shift+G** groups siblings without moving them in the scene. Switch scenes above the tree and toggle visibility on individual rows.
- Renaming a node in the inspector now commits when the field loses focus, supports **Esc** to cancel and takes one undo step. Search the Scene inspector by section and edit terrain without an extra Apply step. Invalid values leave the scene unchanged.
- Navigate folders, filter assets and switch between grid and list in the Assets toolbar. File selection opens a larger preview. Import and creation forms explain invalid input. The launcher accepts project files and folders and stays open when a project cannot load.
- Play reuses the current script build while file names and contents match. Fixed a gizmo crash when selecting an object before moving the mouse. Fixed a native crash when closing a window and preserved the original error when rendering fails.

### Area lights
- Turn off **Show plane** on an Area light to hide its glowing rectangle while keeping the light, highlights and projected image on desktop and web. Existing scenes keep their visible planes. Scripts can set `AreaLightSettings.ShowPlane` or change `App.GetLight(node)!.ShowPlane` during play. Press **G** at the Sandbox lighting scene's area light station to try it.

### Web GUI
- The web player runs the retained GUI: `App.Gui` and `App.GetWidget<T>` work as on desktop, with the same code and no `#if`. Widget components build their widgets when the scene loads, follow their node's visibility and leave with their scene; the GUI reads the mouse, wheel and typed text before the scripts and draws over their Canvas2D drawing. `Panel.BackgroundBlur` draws the blurred backdrop and `VideoPlayer.BindImage` shows a video on a GUI image in the browser too.
- Differences from desktop: text fields use a clipboard inside the player and ignore Ctrl shortcuts. The sample's panel costs about 0.5 ms of frame CPU.
- The web sample's **2** key shows a frosted panel of Widget components with a slider, a button that counts clicks and the video board's picture.

### Web surface graphs
- The web player draws surface graphs: the Surface component's and material assets' `Graph` and `App.CreateGraphMaterial` work as on desktop, with the same code and no `#if`. The colour output tints the base colour and the roughness output replaces it, as the desktop's generated shader does; the browser evaluates the graph's nodes from a table instead of compiling them. The build check no longer warns about surface graphs.
- A 7-node graph on an object covering about 2 % of the frame costs about 0.05 ms of GPU time. Custom post passes (`CreateCustomPostPass`) and the HDR skybox stay desktop only.
- The web sample's **1** key dresses the sphere in a checker graph of matte orange and polished dark squares.

### Web view textures
- The web player renders cameras into textures: `App.CreateViewTexture`, `App.CreateViewMaterial`, `Canvas2D.DrawImage(ViewTexture)`, `View.Target` and `ViewTexture.Resize` work as on desktop, with the same code and no `#if`. Each target view in `Scene.Views` renders before the main view at its own resolution, with its viewport, layer mask, exposure and grade, so a security-camera monitor or a minimap shows the same frame. Camera components that are not the main camera, with an output size and a monitor node, work as on desktop.
- Differences from desktop: the browser draws only views with a target, and a view has no bloom, sun effects, FXAA, volumetric fog, screen-space AO or reflections, decals, water, precipitation, particles, trails or world text; its sun shadows and local lights follow the main camera. One 320 × 180 view costs about 0.05 to 0.09 ms of GPU time.
- The web sample's **Z** key adds a panning security camera shown on a monitor and the HUD, then shrinks it, raises its exposure and hides the metal sphere from it with a layer mask.

### Web toon shading, material layers and relief
- The web player draws toon shading, inverted hull outlines, the clear coat and sheen layers and parallax relief, and the browser `Material` has the desktop's `ShadingModel`, `ToonBands`, `ToonRamp`, `ToonShadowThreshold`, `ToonSpecularStrength`, `ToonRimStrength`, `OutlineColor`, `OutlineWidth`, `Layers`, `LayerMaps` and `Displacement`, so scripts set them with the same code on desktop and web. The Surface component and material assets draw the same fields, and `App.CreateMaterial`'s height map now draws as parallax.
- Differences from desktop: layer maps, anisotropy, transmission, iridescence, subsurface, double-sided layers, the screen-space outline pass and parallax depth writes are not drawn in the browser, and tessellation draws as parallax. The web player now needs 22 sampled textures per shader stage.
- The web sample's **Q** key steps the sphere through a toon material with an outline, a coated and sheened one and one with relief.

### Particle streaks and fans
- `ParticleEmitter.VelocityStretch` draws each particle as a streak along its velocity, as long as the distance it covers in that many seconds (at most `MaxStretch`, and never longer than the way it has come since it was born) beyond its size, with the head at the particle and the quad turned to face the camera around the streak. A streak that points at the camera shortens to a round quad. The default of 0 draws round quads as before. Desktop and the web player draw it the same way; each particle instance grows from 40 to 52 bytes.
- `ParticleEmitter.Shape = EmitterShape.Fan` spreads new particles over a flat fan instead of the round cone: `FanAngle` to either side across `FanAxis` and `FanThickness` out of that plane, like the jet of a pressure-washer nozzle. The cone stays the default.
- The Particle emitter component stores and the editor shows the new settings (`shape`, `fanAngle`, `fanThickness`, `fanAxis`, `velocityStretch`, `maxStretch`; angles in degrees), and an authored fan axis turns with its node as the direction does.
- The Sandbox post scene has a pressure-washer bay (**P**) whose `PressureWasherDemo` Behaviour sprays a stretched fan with spray and mist; **N** widens the fan and **V** turns the streaks off and on.

### Web decals
- The web player draws decals: Decal components, the temporary decals scripts spawn through `App.Decals` and `Scene.Decals`, and `App.GetDecal` runtime textures behave as on desktop, with the same API and no `#if`. Albedo, normal maps, tint, blend, roughness, metallic, sort order, receive masks and the grazing and distance fades all apply, and `Scene.DecalsEnabled` turns them off. Desktop and web share the decal culling, packing and screen-tile binning (`DecalBatcher`).
- The ground that water soaks with `WetShore` is now one of these decals on the web too, without the former limit of 32 per frame.
- The web sample has a decal on the ground, and its **Y** key spawns impacts and repaints, recolours, hides and restores the decal from script.

### Web trails
- The web player draws trails: Trail components and the `TrailEmitter`s scripts add to `Scene.Trails` behave as on desktop, with the same API and no `#if`, and `TrailEmitter.Texture` now exists in the browser. Desktop and web share the ribbon building and sorting (`TrailBatcher`) and the creation of trails from components (`AuthoredTrails`). Alpha ribbons are sorted back to front, additive ones glow in HDR, both fade near opaque surfaces and take the volumetric fog, and the texture repeats along the trail. Each frame sends all ribbons to WebGPU in one upload. [docs/WEB.md](docs/WEB.md#trails) has the details.
- The web sample's cube carries a comet trail, and its **I** key adds a trail from script, then restyles and removes it.

### Web runtime meshes
- Scripts make and draw geometry in the browser with the desktop's API and no `#if`: `Mesh` and `MeshRenderer` are the desktop's types, and `App.CreateMesh`, `App.GetMeshRenderer`, `Node.AddMeshRenderer`, `new Node(name, mesh, material)` and the mesh edits (`SetGeometry`, `SetVertices`, `SetIndices`, `Edit`, `RecalculateNormals`, `RecalculateTangents`) work as on desktop. A renderer's `Mesh` and `Material` start as the shared read-only mesh and material of its keys. The player uploads an edited mesh once per frame into buffers that grow as needed. `App.RebuildMeshCollider` feeds a node's current triangles to the browser's raycasts, overlaps and character controllers, which keep a mesh collider's triangles until then, as on desktop. `App.SaveMeshAsset` throws `NotSupportedException` in the browser. Water and Dynamic layers in the browser follow the mesh a node draws, script meshes included. [docs/WEB.md](docs/WEB.md#scenes-rendering-and-assets) has the details.
- The web sample's **X** key shows a ribbon the script waves every frame and a tower built from a copy of the cube's mesh, then rebuilds the ribbon's collider.

### Web videos
- Scripts play videos in the browser with the desktop's API and no `#if`: `App.Videos` opens, removes and controls `VideoPlayer`s (play, pause, stop, seek, loop, volume, playback rate, position, duration, frame counters, errors, `EndOfStream`, `PrepareAsync`), `BindMaterial` shows one on a mesh, and the player's `VideoTexture` draws on materials and Canvas2D. `App.GetVideo` returns the player of a Video component, which the browser now creates when the scene loads, as on desktop. Each player is an `HTMLVideoElement`; the renderer copies a new picture into its texture only when the browser presents one. `App.AssetPath` returns the package key in the browser, so `App.Videos.Open(App.AssetPath(key))` runs on both. `BindImage` waits for the GUI port. [docs/WEB.md](docs/WEB.md#audio-and-video) has the details.
- The web sample's **V** key pauses, seeks and speeds up the panel's video, draws its texture on the HUD and plays a second player on the sphere.

### Web animators
- Scripts create and replace animators in the browser with the desktop's API and no `#if`: `App.GetAnimator` returns the desktop's `Animator` (it used to return the browser-only `WebModelPose`, now removed), and `App.SetAnimator`, `AnimatorSettings.Create` and `ModelInstance.Bind` work as on desktop, with the clip, start time, speed, loop and play settings. Animator components create their animators when the scene loads and the player advances them before the scripts, as on desktop, so editing the component while the scene runs no longer changes the pose. [docs/WEB.md](docs/WEB.md#scenes-rendering-and-assets) has the details.
- The web sample's **J** key replaces the robot's animator from script.

### Web crouching
- The browser's character controller crouches with the desktop's API and no `#if`: `CharacterController.Crouch`, `TryStand`, `IsCrouching`, `Options`, `IsDestroyed` and `Destroy`. Crouching keeps the feet in place at the desktop's default crouching height, `TryStand` fails while something blocks the standing capsule, and `Height` reports the current height. `Options` returns the options read from the Character component; the browser does not use the air control, coyote, jump buffer, fall speed, ground snap and push options. [docs/WEB.md](docs/WEB.md) has the details.
- The browser's overlap queries test a box collider on a scaled node exactly when its transform has no shear, instead of a bound that could reach metres past a flat slab.
- `CharacterOptions` lives in its own file, shared with the browser, and `CharacterOptions.From` builds it from a Character component on both platforms.
- The web sample's **H** key sends a walker crouching under a low beam and back out.

### Web blurred backgrounds
- `Canvas2D.DrawBlurredBackground` works in the browser with the desktop's signature and look: the player copies the post-processed picture and blurs it once per frame by `PostProcessSettings.BackgroundBlurRadius`, with the desktop's Gaussian and Dual Kawase passes, and each rectangle samples it at its screen position, with its opacity and clip. Frames without a backdrop pay nothing. A panel costs about 0.5 to 0.6 ms of GPU time at 1280 x 720 on a desktop GPU; [docs/WEB.md](docs/WEB.md#canvas2d) has the measurements.
- The web sample's **U** key shows a frosted panel at two blur radii, and `?profile` statistics time the blur as `Canvas2D backdrop`.

### Web particles
- The web player simulates and draws particle emitters: Particle emitter components and the emitters scripts add to `Scene.Emitters` behave as on desktop, with the same API and no `#if`. Alpha particles are sorted back to front and additive ones glow in HDR. Both fade near opaque surfaces and take the volumetric fog, and they are drawn at the same point of the frame as on desktop. The sprite is `ParticleEmitter.Texture`, as on desktop: a component's texture, a texture a script loads with `App.LoadTexture`, or a `DynamicTexture` the script paints, and a script can change or clear it on a live emitter. Each frame sends all particles to WebGPU in one upload. 10,000 live particles cost about 3.6 ms of CPU per frame in Chrome on a desktop CPU; [docs/WEB.md](docs/WEB.md#particles) has the measurements and limits.
- The desktop and web particle passes share their packing (`ParticleBatcher`), and SceneRuntime and the web player share the creation of emitters from components (`AuthoredEmitters`).
- The web page's `?profile` statistics include the CPU time of each frame (`vulturedWeb.stats().cpu`).

### Web material maps
- `Material.Albedo`, `NormalMap` and `HeightMap` return a `Texture` in the browser, as on desktop: the texture a script set, else the image of the material asset, else white for the albedo and null for the others. Code such as `App.CreateMaterial(tint, asset.Albedo, asset.NormalMap)` now runs unchanged on the web. [docs/WEB.md](docs/WEB.md#textures-from-scripts) has the differences.
- The web sample's **B** key builds a material from the maps of `Checker.material.json`.

### Web light cookies
- Scripts change light cookies in the browser with the desktop's API and no `#if`: `Light.Cookie` takes any `Texture` (a loaded image, a script's pixels or a `DynamicTexture`) for a spot cookie or an area light image, and `Light.CubeCookie` a `CubeTexture` for a point light. The web player now draws point light cube cookies, from the component's six images or a script, on surfaces and in the volumetric fog, and the build report no longer warns that the browser ignores them. As on desktop, a light copies the texture once, when it first uses it. [docs/WEB.md](docs/WEB.md#local-lights-and-volumetric-fog) has the limits and the cost.
- The web sample's **K** key shows a painted window cookie, a loaded image and a cube cookie assigned from script.

### Web textures
- Scripts use textures in the browser with the desktop's API and no `#if`: `Texture`, `App.LoadTexture(key, srgb, normal)`, `App.CreateMaterial(color, albedo, normalMap, heightMap)`, `App.SetMaterialAlbedo(material, texture)`, `ParticleEmitter.Texture`, `WaterBody.FlowMap` and `NormalMap`, and `Canvas2D.DrawImage(texture, ...)`. The texture constructors and factories (`new Texture(App.Graphics, ...)`, `FromMemory`, `FromStream`, `SolidColor`, `new DynamicTexture(App.Graphics, ...)`) compile and work too; `App.Graphics` is a placeholder in the browser. `App.LoadTexture` returns a ready texture, because the package is in memory, and the player uploads it once at its first draw. A `DynamicTexture` is now a `Texture` in the browser, as on desktop. `App.CreateMaterial`'s height map is kept but not drawn, and `Texture.FromFile` throws, because the browser has no file system. [docs/WEB.md](docs/WEB.md#textures-from-scripts) lists what is still desktop only.
- Exports, desktop and web, package the assets a script names in a string literal, such as `App.LoadTexture("spark.png")` or `App.PlaySoundEffect("beep.wav")`, without listing them in `build.extraAssets`. Keys built at runtime still need the list.
- A particle emitter whose texture was disposed draws the soft default sprite on desktop instead of the disposed texture.

### Dynamic layers
- Add the Dynamic layers component: up to five layers drawn over a mesh's own material, in order, each with a colour, an optional tiled texture, roughness, metallic and opacity. Each layer owns a `DynamicTexture` whose alpha is where the layer covers and whose RGB tints it, so a game can show grime that comes off, a colour sprayed on, or soap that is washed away. A layer starts uniform or in seeded splotches at the coverage you set. Scripts reach it with `App.GetDynamicLayers(node)` and `Scene.DynamicLayerSurfaces(...)`, paint with `DynamicLayerSurface.PaintSphere` or the layer texture's UV brushes, read `Coverage` and call `Reset()`; adding, replacing or removing the component rebuilds or frees the surface. The layers use the mesh's UVs when they cover it once without overlap, else its lightmap UVs, else a box unwrap made when the surface is built. Edit the layers in the editor's Dynamic layers card and try them in the Sandbox `surfaces` scene (key P). Painted state is not saved with the scene.
- `DynamicTexture` gains a world-space brush, `PaintSphere(SurfaceTexels, ...)`, that follows the mesh across UV seams and returns how much alpha it changed, and `AverageAlpha`, kept up to date by every brush. `SurfaceTexels.Create(mesh, width, height)` maps any mesh's UVs to texels for it. A device-less `DynamicTexture` constructor and `App.CreateDynamicTexture` create one from script.
- The web player draws Dynamic layers and `DynamicTexture`s: `PaintAt`, `PaintStroke`, `PaintSphere`, `SetPixels` and `Rgba` work in the browser, only the changed rectangles are uploaded each frame, and `App.CreateMaterial(color, texture)` and `App.SetMaterialAlbedo` use a dynamic texture as a material's albedo. Aim a brush in the browser with `App.Physics.Raycast` on a node with a `TriangleMesh` body.
- Exports include the textures of Dynamic layers in the game package.
- `DynamicLayerSurface.Raycast(ray, maxDistance, out point)` finds where a world-space ray meets the surface's mesh as the node stands now, on desktop and in the browser, without a collider: a game can aim a brush at many surfaces without giving each one a `TriangleMesh` body.

### Liquid
- Add the Fluid component: liquid simulated as particles (Position Based Fluids) that fills a box or pours from a tap, flows around colliders, pushes and floats dynamic bodies (stepping in lockstep with physics, so a floating body comes to rest), and can be created, read, splashed and removed from script (`App.GetFluid`, `FluidVolume.ApplyImpulse`). Scene-wide solver settings live in `Scene.Fluids`. When a step costs more than the frame can spare, the liquid runs slower rather than dragging the frame rate down.
- The liquid is drawn as one smooth, refracting surface that darkens with depth, reflects the sky and foams where it is thin and fast. Edit it in the editor's Fluid card and **Scene → Fluids**, and try it at the tank in the Sandbox `water` scene (key T). The web player does not simulate or draw it yet.
- `Scene.UpdateFluids` advances the liquid by the same steps for the same deltas on any machine, so a script or test gets the same result however long each step takes. Only a running application in real time drops liquid steps that would lengthen the frame. A volume's neighbour lists grow with its particles instead of taking room for `MaxParticles` up front, which saves about 2 MB per volume at the default cap.

### Linux and macOS
- `tools/build-native-unix.sh` builds PhysX again, and the library exports the Vehicle2 functions, so `VehicleBackend.PhysX` is available. The script stops if an export is missing.
- The engine builds without the Windows FFmpeg files, and on Ubuntu it finds the GLFW, OpenAL and shaderc libraries from their packages.
- Compiling a custom shader on Linux no longer crashes when the compiling thread exits.

## v0.1.7 — 2026-12-10

### Editor
- Choosing a weather preset in the Scene inspector updates the Scene View at once. Before, the change showed only in Play. The transition time still applies to changes made from script.

### Windows releases
- The Windows ZIP and Setup include the PhysX library, so scenes with physics bodies or character controllers run in Play. Installed copies of v0.1.6 and earlier fail there with `PhysicsUnavailableException`.

## v0.1.6 — 2026-12-10

### Atmosphere
- Add an optional cumulus profile with rounded cloud towers, flatter bases and deeper self-shadowing.

### Editor
- Asset dropdowns show previews and let you search by file name or folder. The selected asset keeps its preview when the dropdown is closed.

### Water
- Flowing and still water under a physical sky use the current light for the deep-water tint, so rivers darken naturally at twilight.

### Terrain
- Add an alpine material option with sheltered snow, wider talus transitions and distance-scaled rock shading.
- Add deterministic terrain erosion with runoff, deposition and talus relaxation. Configure snow by elevation and slope, and import heightfields up to 2049 samples per side.
- Project rock textures onto steep slopes without stretching. Paint and erase foliage and prefab scatter in the viewport.

### Project tools
- Store scene asset references by GUID. Rename and move assets from the browser, find references and inspect missing assets.
- List video and shader files in the asset browser, and generate previews through a bounded asynchronous cache.
- Report WebGPU compatibility and packed asset sizes during export.
- Capture GPU passes in the frame debugger and browse frame timings in the profiler.
- Author node-based surface color and roughness graphs for Vulkan materials.
- Key and sample transform tracks in the scene inspector. Load additive scenes asynchronously inside streaming zones and unload them outside their exit radius.

### Sandbox
- The 56 demo scenes are merged into 16 (showcase, materials, surfaces, lighting, reflections, post, atmosphere, weather, water, terrain, physics, actors, vehicles, animation, ui, scripting), each a level with one station per feature, and the render test runs 30 captures instead of 62.
- Scene descriptions, hints, labels and logs are in English.

### Documentation
- The editor, web, performance and design guides, CREDITS and the TODO list are now in English.

### Editor
- The Assets panel shows a grid of previews by default. Zoom buttons and Ctrl+wheel resize the tiles, and zooming out past the smallest tile switches to the list.
- The Assets panel filters by keyword and file type, in the open folder or across the whole project.
- Hovering a recent project in the launcher no longer pushes the rows below it down.

## v0.1.5 — 2026-12-09

### Editor
- The Scene View toolbar has a new segmented design, and F11 puts the running game in fullscreen.
- The transform gizmo follows the selection while you drag it, instead of jumping at the end.
- `--capture-dir` saves every frame of a scripted run, for videos and frame-by-frame checks.
- The launcher checks for updates when it starts and shows them in a status bar fixed along the bottom. Downloading an update shows a progress bar with size, speed and time left, and can be cancelled.
- With the Windows Setup, Install downloads and verifies the new Setup, starts it and closes Vultured; Setup waits for the editor to close and offers to reopen it.
- The launcher fills its window.

### Rendering
- Snow and wet surfaces settle with soft edges, and the snow no longer shows blocky patches on roads.

### Web
- Web exports download as resumable parts with a progress bar and a Retry button, so large games load on slow or unreliable hosts.
- Exported games load on itch.io and GitHub Pages, whose servers add their own gzip encoding to the parts.

### Site
- Vesper Lane joins the showcases, playable on itch.io.
- The home page runs the Vultured logo live in 3D with WebGPU, falling back to a captured frame.
- The web demos load again: the Pages build now ships the player's Inter font.

## v0.1.4 — 2026-12-09

### Distribution
- The Windows ZIP and Setup include OpenAL Soft 1.23.1, so audio works out of the box. It ships as a separate, replaceable `soft_oal.dll` with its LGPL notices, and the release attaches its complete source.

### Editor
- Compact checkboxes, and C# behaviours shown as accordions in the Inspector.

## v0.1.3 — 2026-12-09

### Web player (WebGPU)
- Ported from the desktop renderer: volumetric fog with the full light set, the post-processing chain, weather state and wetness, rain, snow and splashes, Water, sky and clouds with god rays and lens flare, image-based lighting, screen-space AO and reflections, and world text.
- Game scripts run in the web player, demonstrated by Vesper Lane.
- Browser exports are showcased on GitHub Pages.

### Editor
- Components appear as accordions, trees fold with a chevron, and the editor opens maximized.
- The project launcher is polished.
- Asset Browser and Inspector interactions are fixed.
- The linked glTF model component is replaced by Mesh Renderers and the Animator.

### Fixes
- The GLFW input context is disposed with its window.

## v0.1.2 — 2026-12-08

### Distribution
- The Setup compiler is fetched from verified mirrors with a pinned hash.

## v0.1.1 — 2026-12-08

### Distribution
- Per-user Windows Setup, alongside the portable ZIP.

## v0.1.0 — 2026-12-08

First public release: an unsigned Windows x64 portable editor.

- Vulkan 1.3 desktop renderer with ray-traced lighting and reflections, volumetric fog with fog-clearing volumes, and weather.
- One Water component for oceans, rivers, pools and puddles, with screen-space reflections on puddles.
- Unity-style editor: shortcuts, navigation, snapping, asset drag and drop, Rect and Transform tools, and live component editing.
- Lights, cameras and mesh renderers are node components; meshes can be created and edited from scripts.
- C# `Behaviour` scripts live anywhere under `Assets/`; command-line play validates scenes like the editor's Play button.
