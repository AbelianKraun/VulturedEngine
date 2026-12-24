# Settings menu and accessibility

`App.SettingsMenu` is a ready-made settings screen for the player: display, audio, controls and accessibility. `App.Options` holds the choices behind it that have no other home, such as text size, a colour filter and sensitivity. Both work in the desktop player, in the editor's Play and in the browser.

## Open the menu

From a script:

```csharp
public sealed class PauseKey : Behaviour
{
    public override void Start() =>
        // The game stops while the menu is open. The menu itself runs on real time.
        App.SettingsMenu.OpenChanged += open => App.Time.Scale = open ? 0 : 1;

    public override void Update(Time time)
    {
        if (App.Input.Action("Pause").Pressed) App.SettingsMenu.Toggle();
    }
}
```

Without a script, add a **UI widget** component and choose the kind **SettingsButton**. Its button opens the menu.

`Open("Audio")` opens on a page, `Close()` closes, and `IsOpen` and `Shown` tell what is on screen. The menu frees the mouse cursor while it is open.

| Page | Rows |
| --- | --- |
| **Display** | Window mode, resolution, monitor, VSync, frame-rate limit, quality [tier](QUALITY.md), automatic quality and its frame rate |
| **Audio** | The player's volume of every bus of the [mixer](AUDIO.md), also the ones you added |
| **Controls** | Sensitivity, inverted look, toggled holds, and the bindings of every [input action](INPUT.md) |
| **Accessibility** | Text size, high contrast, colour filter and its strength, camera shake and motion blur |
| **Language and subtitles** | The [language](LOCALIZATION.md), when there is more than one, and [subtitles](DIALOGUE.md#subtitles) with their size, background and speaker names |

A change takes effect at once and stays with the [player's settings](SAVES.md#keep-the-players-settings), which the next start applies before the first script runs. **Reset page** puts back the defaults of the page. A row that cannot do anything now is faded and says why, such as the resolution in borderless fullscreen.

### Keyboard, mouse and gamepad

The arrow keys or the D-pad move the focus, **Enter** or **A** presses, **Tab** or the shoulder buttons go to the next control and **Esc** or **B** goes back. The left stick moves the focus too. This holds for every dialog and open list of the [GUI](#gamepad-focus-in-your-own-screens), not only for this menu.

### Rebind controls

Each action has a row with its keyboard and mouse controls and its gamepad controls. A composite, such as the four keys of a direction, has a row for each part. Press one, then press the new control. The menu waits ten seconds; **Esc** cancels earlier. A dash adds a binding for a device that has none.

If another action uses the control, the menu asks: swap the two, use it for both, or cancel. Touch controls are not listed, and the movement of the mouse is shown but cannot be rebound.

`App.SettingsMenu.HiddenActions.Add("Debug")` leaves out an action or a whole action set.

## Add your own rows and pages

```csharp
public override void Start()
{
    var menu = App.SettingsMenu;
    menu.Section(SettingsMenu.Accessibility).AddToggle("arrows", "Direction arrows", value: true).Changed += on => ShowArrows(on);

    var game = menu.Section("Game");
    game.AddChoice("difficulty", "Difficulty", ["Easy", "Normal", "Hard"], value: 1);
    game.AddSlider("fov", "Field of view", 60, 110, 75, step: 5).Format = value => $"{value}°";
    game.AddButton("credits", "Credits", "Show", ShowCredits);
    ShowArrows(menu.Get("arrows", true));
}
```

- `Section(name)` returns a page, and adds it when there is none.
- The value of a row is saved under its key. Read it anywhere with `App.SettingsMenu.Get("difficulty", 1)`, also in a scene that never adds the row. A choice is the position in its list.
- Rows stay for the whole game. Adding a key again replaces the row and keeps its value, so a script may add them in every scene.
- `Find(key)` returns a row, of the menu or your own, to change its `Label`, `Hint`, `Visible` or `Unavailable`. `Section(name).Remove(key)` and `RemoveSection(name)` take rows and pages out.

The rows for [subtitles](DIALOGUE.md#subtitles) are there already.

## Change the look

The menu draws with `App.Gui.Theme`, like every widget. `PageSize` sets its size, `Text` holds the fixed words, to translate them, and rows and pages have a `Label`. `Built` hands you the `Dialog` each time it opens, to change anything else:

```csharp
App.SettingsMenu.Text = App.SettingsMenu.Text with { Title = "Impostazioni", Close = "Chiudi" };
App.SettingsMenu.Section(SettingsMenu.Audio).Label = "Suoni";
App.SettingsMenu.Built += dialog => dialog.Skin = wood;
```

## Player options

| `App.Options` | Meaning |
| --- | --- |
| `TextScale` | Size of the GUI's text, controls and spacing, 0.75 to 2 |
| `HighContrast` | Draws the GUI in black, white and yellow with thick borders, whatever its theme |
| `ColorFilter`, `ColorFilterStrength` | Moves colours that a player with protanopia, deuteranopia or tritanopia confuses towards ones they tell apart. Greys stay grey. It covers the 3D picture, not the GUI or Canvas2D |
| `CameraShake` | Size of camera shakes, 0 to 1. The same value as `App.ShakeScale` |
| `MotionBlur` | Length of the motion blur of scenes that have it, 0 to 1 |
| `Quality` | Name of the [quality tier](QUALITY.md). A project without tiers of its own has `Low`, `Medium`, `High` and `Ultra`, and `High` draws scenes as authored |
| `AutoQuality`, `TargetFrameRate` | Lowers and raises the picture to [hold a frame rate](QUALITY.md#hold-a-frame-rate), off by default |
| `MouseSensitivity`, `GamepadSensitivity`, `InvertLookY` | Apply to actions with the role **Look** |
| `ToggleHolds` | Actions with the role **Hold** stay down after a press until the next one |
| `Subtitles`, `SubtitleSize`, `SubtitleBackground`, `SubtitleNames` | Whether [subtitles](DIALOGUE.md#subtitles) show, their size on top of `TextScale`, the darkness behind them and the names of the speakers |

Setting a value applies and saves it, `Changed` reports it and `Reset()` goes back to the project's defaults. The options never change the scene: `Scene.Rendering` keeps what you authored.

Give an action its **Role** in the inspector of the [input actions](INPUT.md) asset. The menu shows the rows for sensitivity and toggled holds only when an action has the role.

A widget class of your own should draw with `gui.ActiveTheme`, which has the text size and the contrast applied. `gui.Theme` is the authored one.

## Set the project's defaults

Open **Player options** in the **Project** tab of the inspector. The CLI and MCP commands are `project_options` and `project_options_set`:

```powershell
& $editor call $project project_options_set '{"quality":"medium","textScale":1.25,"cameraShake":0.5}'
```

They are what a new player finds. A player's own choices win over them. A deterministic run (`--deterministic`) starts with them too, whatever was chosen on the computer it runs on.

## Gamepad focus in your own screens

Gamepads work any dialog or open list of `App.Gui`. While one is up, the pad's buttons and sticks read as untouched in `App.Input`, and the button that closed it counts only after it comes up.

For a screen that is not a dialog, such as a title menu, set `App.Gui.GamepadNavigation = true` while it shows. `App.Gui.WantsGamepad` tells whether the GUI has the pads.

## Languages

A game with [string tables](LOCALIZATION.md) in more than one language gets a **Language** row, and keys that start with `settings.` translate the menu itself. See [the settings menu](LOCALIZATION.md#the-settings-menu).

## In the browser

The menu is the same. Resolution, monitor, VSync and motion blur are faded with the reason, since a page cannot change them or the browser player does not draw them. The window mode offers the page and fullscreen, which starts at the next click or key press.

## Example

Run `dotnet run --project samples/Sandbox -- --scene ui` and press **I** or a gamepad's Start. The console in the corner shows the volumes and a lamp whose colour is a row the script adds. The script is [MenuStation.cs](../samples/Sandbox/Scenes/MenuStation.cs).
