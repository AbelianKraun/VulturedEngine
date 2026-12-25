# Input actions

`App.Input` gives a game named actions, such as `Jump` and `Move`, driven by the keyboard, the mouse, gamepads and touch. The player can rebind them. The same map works in the editor's Play, in the desktop player and in the browser. `Input` on a behaviour still gives the raw devices, and `App.InputBindings` still maps a name to one key.

## Create the actions

1. In **Assets**, choose **New asset → Input actions**. The file ends in `.input.json` and starts with common gameplay and menu actions.
2. Select it to edit its sets, actions and bindings in the inspector, then choose **Save input actions**.
3. Choose **Use in this project**, or pick the asset in **Project → Input bindings**. The exported player carries a copy of the map.

An action has one of three types:

| Type | Value | Single control | Composite |
| --- | --- | --- | --- |
| Button | 0 to 1; pressed from 0.5, released below 0.4 | a key, button, trigger, stick direction or tap | none |
| Axis | a signed number | a stick axis, trigger, mouse axis, wheel or pinch | `negative`, `positive` |
| Vector | X to the right, Y up | a stick, D-pad, mouse movement or drag | `up`, `down`, `left`, `right` |

An action can have several bindings, and the strongest one wins. A composite vector is never longer than 1, so diagonal movement is not faster. `deadZone` is the stick or trigger travel that counts as zero: 0.2 for sticks and 0.1 for triggers by default. `scale` multiplies the value, and a negative one inverts it.

Bindings name controls by path:

| Path | Control |
| --- | --- |
| `Key/Space`, `Key/W`, `Key/Number1`, `Key/ShiftLeft` | keys |
| `Mouse/Left`, `Mouse/Delta`, `Mouse/DeltaX`, `Mouse/DeltaY`, `Mouse/Scroll` | buttons, movement in pixels, wheel notches |
| `Pad/A`, `Pad/LeftBumper`, `Pad/DPadUp`, `Pad/LeftStickPress` | gamepad buttons, by position: `A` is the lower one on every pad |
| `Pad/LeftStick`, `Pad/LeftStickX`, `Pad/LeftStickUp`, `Pad/DPad`, `Pad/LeftTrigger` | sticks, their axes and directions, triggers |
| `Touch/Tap`, `Touch/SwipeLeft`, `Touch/Drag`, `Touch/DragX`, `Touch/Pinch` | gestures off the GUI |
| `Touch/Stick:Move`, `Touch/StickX:Move`, `Touch/Button:Jump` | on-screen controls, by the name you give them |

Mouse movement, drag and pinch report how far something moved in this frame, so do not multiply them by the frame time.

## Read them from a script

```csharp
public sealed class Player : Behaviour
{
    public override void Start()
    {
        App.Input.Action("Jump").WhenPressed += _ => App.Input.Rumble(0.15f, low: 0.3f, high: 0.6f);
    }

    public override void Update(Time time)
    {
        var move = App.Input.Vector("Move");
        Node.Transform.Position += new Vector3(move.X, 0, -move.Y) * 4 * time.Delta;
        if (App.Input.Action("Jump").Pressed) App.GetCharacter(Node)?.Jump();
    }
}
```

- `Action(name)` has `Pressed`, `Released`, `Held`, `HeldSeconds`, `Value` and `Vector`, and the events `WhenPressed`, `WhenReleased` and `WhenChanged`. An unknown name throws an exception that lists the actions; `Find(name)` returns null instead.
- An action's `Role`, set in its inspector, says how the [player's options](PLAYER_SETTINGS.md#player-options) reach it. `Look` follows the sensitivity and inverted look, `Hold` lets the player turn holding into a toggle.
- Values change once per frame, before the scripts. Read them in `Update`: a frame can run `FixedUpdate` several times or not at all.
- A handler that a behaviour adds goes away when the behaviour stops.
- `EnableSet("Menu")`, `EnableSet("Gameplay", false)` and `UseSet("Menu")`, which switches all others off, take effect on the next frame. A button that is down when its set comes on counts once it is pressed again.
- Keys typed into a text field, and clicks on the GUI, are not actions. Neither are gamepad presses while a dialog or list is open.
- A click on a [World canvas](WORLD_CANVAS.md) within reach is no action either, and a locked one has the keys and the gamepad.
- `Load(map)` replaces every action, `SetAction` and `RemoveAction` change one. A project can keep more maps as assets: `App.Input.Load(InputActionMap.Parse(json))`.

## Gamepads

A pad takes the lowest free player number and keeps it while it is connected. `Action("Jump", player: 1)` reads only the second player's pad, `player: 0` reads the keyboard, mouse, touch and first pad, and no number reads everything. `Gamepads`, `Gamepad(player)`, `GamepadConnected` and `GamepadDisconnected` follow the pads.

`Rumble(seconds, low, high, player)` runs the heavy and the light motor and returns false when no pad can shake. **On desktop it always returns false**: GLFW, the window backend, has no rumble. In the browser it depends on the browser and the pad.

## Touch

The widget kinds **TouchStick** and **TouchButton** are on-screen controls. Add a **UI widget** component, choose the kind and set **Control** to the name in the binding: `Move` answers to `Touch/Stick:Move`. Without a name the node's is used. **Touch only** shows the control only on a device with a touch screen. From a script, add a `TouchStick` or `TouchButton` to `App.Gui.Root`.

Each control keeps the finger that came down on it. The left mouse button works them too, so you can try them without a touch screen. `App.Input.Touches` lists the fingers. The desktop window backend reports no touch.

An action with the role **Look** and a `Mouse/Delta` binding needs none for touch: a finger dragged beside the widgets stands for the mouse. Give the action a touch binding to decide otherwise.

## Let the player rebind

The [settings menu](PLAYER_SETTINGS.md#rebind-controls) has a page that does all of this. To build your own:

```csharp
var rebind = App.Input.Rebind("Jump");
await App.Until(() => rebind.State != InputRebindState.Listening);
if (rebind.Conflicts.Count > 0) rebind.Undo();
```

- `Rebind(action, binding, part, device, cancel, share, timeout)` waits for the next press on the kind of device the binding has now. Escape or `timeout` seconds cancel. Every action reads zero meanwhile, and the press that was chosen does not trigger the action.
- `binding` is a position in `Action(name).Bindings`; one past the end adds a binding. `part` names a part of a composite, such as `"up"`.
- `Conflicts` lists the other places that use the control, in the same set or in sets that are on together. `Undo()` restores the previous control, and `share: false` refuses the new one from the start.
- `Bind` sets a control without waiting, and `ResetBindings()` or `ResetBindings("Jump")` returns to the authored ones. `rebind.Previous` is the control it had, to give to the other action.
- Only the differences are saved, in the `vultured.input` section of [`App.Settings`](SAVES.md), so a later change to the map reaches every binding the player did not touch.

For prompts, `Prompt("Jump")` gives the text and glyph ids for the device used last: `Space` and `key_space`, or `Cross` and `playstation_cross`. `ActiveDevice` and `ActiveDeviceChanged` tell when to refresh them. Vultured ships no glyph pictures.

## In the browser

The player reads pads through the Gamepad API. A pad appears after its first button press, only on a secure page (HTTPS or localhost), and only with the browser's standard mapping. In an `iframe`, the page around it must allow `gamepad`. Fingers arrive as pointer events, and the canvas turns off the page's own touch gestures. The first finger also moves the mouse, so menus and scripts that read the raw mouse work. For what a phone adds, see [Phones and gamepads](WEB.md#phones-and-gamepads).

## From the command line

```powershell
& $editor call $project input_map_write '{"asset":"Game.input.json"}'
& $editor call $project input_map_use '{"asset":"Game.input.json"}'
& $editor call $project input_map_read '{}'
& $editor call $project input_action_set '{"action":"Lean","type":"Axis","bindings":[{"negative":"Key/Q","positive":"Key/E"}]}'
& $editor call $project input_binding_set '{"action":"Jump","binding":0,"path":"Key/J"}'
& $editor call $project input_controls '{"device":"Gamepad"}'
```

`input_binding_set` without `binding` adds one. With `deadZone` or `scale` and no `path` it keeps the controls and changes those values. With none of the three it removes the binding, or only the named `part` of a composite. `input_action_remove` removes an action. The same commands are MCP tools.

`--input-script` plays gamepads and fingers as well: `connect 1 Xbox`, `pad 1 A down`, `stick 1 left 0 -1`, `trigger 1 right 1`, `touch 1 down 640 360`, `touch 1 move 660 360`, `touch 1 up`, `disconnect 1`.

To record what a real player does and play it again, use a [play session](SESSIONS.md).

The station in the Sandbox scene `ui` (`samples/Sandbox/Scenes/InputStation.cs`) moves a cube with these actions, shows the device in use and rebinds a key.
