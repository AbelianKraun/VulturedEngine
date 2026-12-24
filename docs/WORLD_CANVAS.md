# GUI on objects in the world

The **World canvas** component draws a game GUI on an object: a computer screen, a keypad, a sign. It has the widgets, themes, dialogs and settings menu of the screen's GUI, and the player uses it by pointing at it.

## Make one

In the editor, choose **Object → Add component → World canvas** on an empty node. The canvas is a rectangle that faces the node's +Z axis. Add nodes below it with a **UI widget** component each: they go on the canvas in place of the screen, and the viewport shows them while you edit. A **Settings button** on a canvas opens the settings menu there.

From a script:

```csharp
Node node = Scene.CreateWorldCanvas("Keypad", new Vector3(0, 1.4f, 0), new WorldCanvasSettings
{
    Width = 0.3f, Height = 0.4f, PixelWidth = 480, PixelHeight = 640, Scale = 2,
});
WorldCanvas canvas = App.GetWorldCanvas(node)!;
canvas.Show(new Button("Open", () => door.Visible = false));
```

`canvas.Gui` is a GUI of its own: fill `Gui.Root`, change `Gui.Theme`, open dialogs with it. `canvas.Settings = canvas.Settings with { Brightness = 2 }` changes the component while the game runs, and `node.Components` adds and removes it.

| Setting | What it does |
| --- | --- |
| `Surface` | `Quad`, a rectangle of `Width` by `Height`, or `Mesh`, the node's own mesh in place of its material. The mesh's UVs from 0 to 1 span the canvas |
| `Curvature` | Degrees the quad bends around its vertical axis: positive as a curved monitor, negative as a poster on a pillar |
| `PixelWidth`, `PixelHeight` | Resolution of the texture, up to 4096. Keep the proportions of the surface |
| `Scale` | Pixels per GUI unit. 2 makes everything twice as large |
| `Shading`, `Brightness` | `Emissive` glows as a screen does, and blooms above 1. `Lit` takes the scene's light, as a printed sign |
| `Background`, `Roughness` | The colour behind the widgets, with an alpha below 1 for a hologram, and how sharply the surface reflects |
| `Interactive`, `Reach`, `BlockedBy` | Whether the player can use it, from how many metres, and the layers whose meshes in front of it are in the way |
| `PressAction` | A button of the [input actions](INPUT.md) that presses what the pointer is on, besides the left mouse button and a finger |
| `LockOnPress`, `ShowPointer` | A press locks the canvas (see below), and a dot shows where the pointer is |
| `UpdateDistance` | Metres from the camera past which the canvas keeps its last picture. 0 has no limit |

The canvas is drawn as any other object, so fog, shadows, post effects and mirrors apply to it.

## What the player points with

The pointer is the mouse cursor or a finger. While the game captures the cursor, as a first-person game does, it is the middle of the screen, where the crosshair is. Buttons, sliders, lists, scrolling and text fields then work as on the screen, and a drag stays on the canvas it began on.

For a pointer that a gamepad moves, set `App.WorldUi.PointerPosition` every frame, in the units of `App.Canvas`, and give the canvas a `PressAction`. Null gives the pointer back to the mouse.

A hand or a tool points with a ray of its own, every frame while it points:

```csharp
public override void Update(Time time)
{
    var ray = new Ray(hand.WorldMatrix.Translation, Vector3.TransformNormal(-Vector3.UnitZ, hand.WorldMatrix));
    WorldCanvas? target = App.WorldUi.Point(ray, pressed: App.Input.Action("Use").Held);
}
```

`App.WorldUi.Point` finds the nearest canvas within reach and in sight. `canvas.Point` does the same for one canvas and ignores what is in between. `App.WorldUi.CanvasAt` only looks.

## Lock a canvas

`canvas.Lock()` gives a canvas the keyboard and the gamepad: the arrows, the D-pad and the stick move the focus, Enter and A press. Escape or B releases it, and so do a press on another canvas and `canvas.Release()`. `canvas.LockChanged` tells the game, for example to move the camera in front of the screen. The input actions rest while a canvas is locked.

## Which GUI gets the input

One canvas or the screen gets each event, in this order:

1. **Pointer**: a widget of the screen's GUI under it, then the canvas that holds a press, then the nearest canvas under it that is interactive, within reach and not blocked.
2. **Keys**: the screen's GUI while one of its text fields, lists or dialogs is open, then the locked canvas, then a canvas whose text field the player clicked.
3. **Neither**: the game's input actions. `App.Gui.WantsPointer` and `WantsKeyboard` are true while a canvas has the device, as they are for the screen.

`App.WorldUi.PlayerPointer = false` keeps the player's pointer off all canvases, for a cutscene. `App.WorldUi.Hovered` is the canvas under the pointer, to change the crosshair, and `Locked` the locked one. `PointerEntered`, `PointerLeft` and `Pressed` are events of each canvas.

## What it costs

A canvas draws its texture only when its widgets look different from the last time. One that no camera sees within its `UpdateDistance` does nothing, and catches up when it is seen again. `canvas.IsUpdating` and `canvas.Redraws` show it. A canvas with a video or a camera's picture on it is drawn every frame while it is seen.

Twenty canvases of 768 × 512 with 20 controls each, in a Release build on a desktop PC:

| Canvases | CPU per frame | Textures drawn per frame |
| --- | --- | --- |
| All seen, nothing changes | 0.7 ms | 0 |
| All seen, one changes | 0.7 ms | 1 |
| All seen, all change | 0.7 ms | 20 |
| Behind the camera or beyond `UpdateDistance` | 0.02 ms | 0 |

The CPU time is the layout of the widgets, which runs for every canvas in view. **World canvases (CPU)** in the timings shows it for your scene. Lower `UpdateDistance` where many are in view. The texture takes 5.3 bytes per pixel with its mip levels.

## In the browser

The component, the pointer, the lock and the script API are the same. `DrawBlurredBackground` draws nothing on a canvas, on either platform: no scene lies behind it.

The Sandbox `ui` scene has a corner with a keypad that opens a door, a curved monitor, a sign and a cube: press **5** to walk through its views. `samples/Sandbox/Scenes/TerminalStation.cs` has the scripts.
