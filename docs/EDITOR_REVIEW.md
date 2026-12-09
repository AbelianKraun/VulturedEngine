# Editor review (December 2026)

Review done by driving the real editor with `--input-script` on NightWorkshop, CisternAtDawn, AfterTheStorm and a new project created with `init`. The before and after screenshots are in `artifacts/editor-review/before` and `artifacts/editor-review/after` (a folder Git ignores); the file names match between the two folders.

## What was wrong and what changed

In order of severity.

### Broken or ambiguous flows

1. **Add component added nothing.** The chosen entry opened a draft; the component appeared on the node only after **Apply component**, at the bottom of a long card. After adding Cloth to a cube, the component list stayed the same (`before/08-cloth-draft.png`). Now the entry is added at once with its default values, in one undo step, and opens its card (`after/08-cloth-added.png`). If the default values are not valid, the card stays a draft with the error in red and the **Add component** button.
2. **The Add component menu was a flat list of 30 entries** in declaration order, with no search or distinct icons, and it did not say why an entry could not be used (`before/04-add-component.png`). Now it has a search field, six groups (Rendering, Effects, Physics, Animation, Audio and video, UI) and one icon per type. Incompatible entries are disabled and the tooltip explains why: component already present, surface already driven by Cloth, Soft body or River water, missing mesh or glTF model, conflict between Vehicle, Physics body, Character controller and Humanoid ragdoll (`after/04-add-component.png`, `after/04b-add-component-search.png`). The rules live in `ComponentEditing.Unavailable`, next to the validators.
3. **Apply errors appeared only in the status bar**, far from the card. Now they also appear in the card, below the fields.
4. **The Mesh Renderer did not say what drives the mesh** unless you opened its card. The list row now shows `Mesh Renderer (mesh driven by Cloth)` (`after/08-cloth-added.png`).
5. **Double-clicking a material with no selection did nothing**, with no message. Now the status bar asks you to select a node and confirms the assignment. An open Mesh Renderer card refreshes, so **Apply component** does not restore the previous material.
6. **The Delete key did not delete the selection** and the menus did not show the real shortcuts. There is a **Delete** command (Delete, rebindable in Preferences) with the same confirmation as the menu, an **Edit** menu (Undo, Redo, Rename, Duplicate, Copy, Paste, Delete, Frame selection) and **File → Save**. The shortcuts in the menus read the preferences: before, the hierarchy menu showed a hard-coded `F2` and `Ctrl+D` even after rebinding.

### Inconsistencies

7. **Rotation as a quaternion.** Transform, multi-selection and the quaternion fields of components showed four numbers X Y Z W. Now `RotationField` shows and edits the angles in degrees; the saved format does not change (`after/07-cube.png`).
8. **Masks in three formats.** Render layers was `0x00000001`, the Mesh Renderer's Ray mask `FF` in hexadecimal, the scene's Ray visibility mask `255` in decimal. Now `MaskCombo` shows them all the same way: Everything, Nothing or the names of the set bits (project layers, or Ray group 1–8) (`after/13-ray-tracing.png`, `after/03-mesh-renderer.png`).
9. **Raw keys in the Mesh Renderer assets**: `builtin:Cube`, `material:Materials/graphite.material.json`. Now `Cube (built-in)` and `graphite`, with the path in the list.
10. **Colors as four cramped numbers** (Cloth's Color, colors of 3D text, particles and others). Component color fields now use the picker; `ColorEdit3` and `ColorEdit4` draw a swatch as wide as the field that opens the picker, with HDR where needed.
11. **Title Case labels** generated from field names (`Ray Mask`, `Stretch Compliance`), while the rest of the editor uses sentence case. Now `Ray mask`, `Stretch compliance`.
12. **Transform labels in a monospaced font** and smaller than the others; now they use Inter like every label, and the values stay in JetBrains Mono. Multi-selection called the section "Local transform" with a different icon; now it is "Transform" as for a single node.
13. **Generic icons.** Six sections of the Scene tab and half of the components used the same icon. Now every section and every component has its own Lucide glyph.
14. **Detach** for components becomes **Remove component**.

### Polish

15. **Light gizmos.** Every point and spot light always drew its range sphere or cone: in NightWorkshop the view was covered in yellow lines (`before/01-open.png`). Now every light shows its icon and only the selected light draws its range (`after/01-open.png`).
16. **Cramped inspector.** History took a third of the right column. In the default layout the inspector has the full height and the column is wider (30%); Bake and History are tabs next to it. Projects with a saved `.editor-layout.ini` see it after **View → Reset layout**.
17. **Empty states.** An empty Assets panel showed nothing; now it suggests what to do, and the same goes for a search with no results. Source control without a repository showed only **Init repository**; now it explains what it is for. The text uses the shared `EmptyState` widget, like the inspector with no selection.
18. **GUI layout** appeared on every node; now only on nodes with a UI widget (it stays in **View**).

The `--input-script` format also accepts `type <text>` and `scroll <notches>`. They let a script search the component menu and scroll the inspector.

## Second round: live editing (December 2026)

Screenshots in `artifacts/editor-live/before` and `artifacts/editor-live/after`, taken by driving the editor on a new project and on NightWorkshop.

1. **Done: no more draft and Apply.** Every field of a card writes to the node as soon as it changes (`after/02-live-edit.png`). A drag or a typed value is a single undo step, closed when the field is released (`after/03-history.png`). The card does not copy the settings: `ComponentCard` rereads the node every frame, so undo, redo, `component_set` from the CLI or MCP, and scripts show up without reopening it (`after/04-undo.png`, `after/06-external-change.png`). An invalid value is not written: the field keeps a red border with the reason below (`after/05-invalid.png`). The draft code is gone, including the draft updates from the collider gizmo, from double-clicking a material and from GUI layout. If a component's default values are not valid, its Add component entry is disabled with the error in the tooltip instead of opening a draft; Ripple emitter and Spline follower point to the scene's first river or first spline.
2. **Done: Nav agent is a component**, in the Navigation group of Add component, with its initial destination at the node's position (`after/07-add-component-navigation.png`). `NavAgentSettings` now has a parameterless constructor and is already a field of `NodeComponents`, so it fits the model without exceptions. The button under Baking is gone.
3. **Done: C# behaviours has a single picker.** **Add behaviour** opens a menu with search over the compiled types, like Add component; types already on the node are disabled. The free text field and the duplicate combo are gone.
4. **Done: truncated labels.** The label column is about 42% of the panel instead of a fixed 104–126 pt, and every field of a card uses the same width, so the controls line up. The tooltip shows the full text; "Build acceleration structures" became "Acceleration structures".
5. **Done: consistent units.** Component quantities write their unit in the form `Label (unit)`: `Width (m)`, `Lifetime min (s)`, `Speed (m/s)`, `Mass (kg)`. Angles are all in degrees with `(°)`: Cone angle, Corner angle, the camera's Field of view, the joint's Swing, the spline points' Roll and Sun radius stay saved in radians but are edited in degrees; `(deg)` and `(degrees)` became `(°)`.
6. **Done: "Light game UI theme"** is now **Light theme** in the new **Game UI** section of the Scene tab (inside Image and post-processing), together with **Backdrop blur (px)** (`after/09b-scene-tab-game-ui.png`).
7. **Done: Edit menu with Select all (Ctrl+A) and Parent to active (Ctrl+P)**, rebindable in Preferences. Parent to active moves the selected nodes under the one selected last (`after/10-edit-menu.png`).
8. **Done: status bar in Play.** It now says "Playing · Scene edits are locked until Stop".
9. **Done: colors.** The colors of the Scene tab (sun, sky, horizon, ground) and of the lights were three numbers: now they use the shared swatch with HDR. Component `tint` and `background` also use the swatch. The first round's `after/08-cloth-added.png` screenshot still showed Title Case and four numbers for Color because it was taken with a binary that predated those fixes; `editor-live/before/01-cloth-card.png` shows the real starting state.
10. **Done: sentence case in values too.** Enumerations read `First column`, not `FirstColumn`; the component is called **Mesh renderer**.

## What remains, in order of priority

1. **Fixed component order.** The list follows the menu groups and cannot be reordered: components are fields of `NodeComponents`, not a list.
2. **Terrain with a draft.** The Scene tab's terrain still uses a draft you have to confirm, and it needs to move to live editing with the same pattern as `ComponentCard`. Lights became components (the "Unity-style entities" TODO item) and are already edited live. Project settings (window, layers, tags) stay a form you save, because they write files shared by every scene.
3. **Edit menu without Group**, and the Assets menu does not have "New → Material" disabled with a reason when "Prefab from selection" has no selection.
4. **"Scene View"** stays in Title Case: it is the window ID in the saved layout, and renaming it would detach the view from its dock in existing projects.
5. **Proper names in enumerations**: the sentence case conversion writes `Catmull rom` for `CatmullRom`.
