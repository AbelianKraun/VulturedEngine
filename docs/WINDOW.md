# Window and display

`App.Window` lets a game change its own window: fullscreen, size, monitor, VSync, frame-rate cap, title and minimum size. It also closes the game. The same names work in the desktop player, in the editor's Play and in the browser. For a ready-made screen where the player chooses these, see [Settings menu and accessibility](PLAYER_SETTINGS.md).

## Change the window from a script

```csharp
public sealed class DisplayOptions : Behaviour
{
    public override void Start() =>
        App.Window.Changed += window => Log.Info($"{window.Mode}, {window.Size.X} × {window.Size.Y} on {window.Display.Name}");

    public void Fullscreen(bool on) => App.Window.Mode = on ? WindowMode.Borderless : WindowMode.Windowed;

    public void NextDisplay()
    {
        var window = App.Window;
        window.Display = window.Displays[(window.Display.Index + 1) % window.Displays.Count];
    }

    public void Competitive()
    {
        // The largest and fastest mode of the monitor. Set several values together: the window changes once.
        App.Window.Resolution = App.Window.Display.Resolutions[^1];
        App.Window.Mode = WindowMode.Exclusive;
        App.Window.VSync = false;
        App.Window.FrameRateCap = 144;
    }
}
```

| Member | Meaning |
| --- | --- |
| `Mode` | `Windowed`, `Borderless` (covers the monitor at its desktop resolution) or `Exclusive` (switches the monitor to `Resolution`) |
| `Resolution` | The size of the window in `Windowed`, the mode of the monitor in `Exclusive`. `Borderless` keeps it for later |
| `Size` | The pixels the game draws now |
| `Displays`, `Display` | The monitors with their modes, and the one that holds the window. Set `Display` to move there |
| `VSync` | Waits for the monitor, so the picture does not tear |
| `FrameRateCap` | The most frames per second. 0 sets no limit |
| `Title` | The text of the title bar |
| `MinimumSize` | The smallest size the player can drag the window to. 0 leaves that dimension free |
| `Changed` | Raised once after the mode, the size or the monitor changed, whoever changed it. A behaviour's handler ends with the behaviour |
| `Reset()` | Goes back to the project's settings and forgets the saved ones |
| `Quit()` | Closes the game after this frame. Scripts get `Stop()` and settings are written |

Changes apply between frames, so `Mode`, `Size` and `Display` still give the old values in the frame that sets them. Use `Changed` to lay out what depends on the size.

`Exclusive` takes the closest mode the monitor has. A `RefreshRate` of 0 means the desktop's rate, or the fastest at that size. If the monitor of a fullscreen game is unplugged, the game moves to the main one.

To hide or capture the cursor, set `Input.Mice[0].Cursor.CursorMode` to `Hidden`, `Raw` or `Normal`.

## What is remembered

The mode, resolution, monitor, VSync and frame-rate cap that a script sets go to the `vultured.window` section of [`App.Settings`](SAVES.md#keep-the-players-settings). The player applies them at the next start, before the scripts run. Values that no script set keep following the project, so a later version of the game can change them. The title and the minimum size are not saved.

Two monitors of the same model are told apart by their position in `Displays`. A monitor that is no longer there, or a damaged value, falls back to the project's settings.

## Set the project's defaults

Open the **Project** tab of the inspector: size, mode, VSync, frame-rate cap and minimum size. The CLI and MCP command is `project_configure`:

```powershell
& $editor call $project project_configure '{"width":1600,"height":900,"mode":"borderless","frameRateCap":120,"minimumWidth":960,"minimumHeight":540}'
```

The options `--size` and `--frames` of the player are for captures and tests. They keep the window as it opened, whatever the project and the saved settings say.

## In the editor's Play

The game never resizes, moves or closes the editor.

- `Borderless` and `Exclusive` make the **App** view fill the editor, as **F11** does. `Mode` reports what the game asked for.
- `Size` is the size of the **App** view.
- `Quit()` stops Play.
- The resolution, monitor, VSync, frame-rate cap, title and minimum size are kept, so scripts read them back, and the console says that they apply in the player.

Play always starts windowed. What the scripts set is saved in the game's settings, as in the player.

## In the browser

- **Fullscreen needs a gesture.** Browsers accept it only during a click or a key press. A mode set in response to one starts at once; any other waits for the next click or key press in the canvas. `Mode` changes when the browser has entered fullscreen. `Exclusive` acts as `Borderless`.
- **Esc** always leaves fullscreen. The game gets `Changed` with `Windowed`.
- A page that embeds the game in an `iframe` must allow it with `allow="fullscreen"`. Otherwise the browser refuses, the console says so and the game stays in the page.
- `Resolution` sets the size of the canvas on the page in CSS pixels, never larger than the page. Until a script sets it, the canvas fills the page; the project's window size and mode are for the desktop.
- `Displays` holds one entry with the size of the screen, because pages cannot list monitors.
- `VSync` is always on. `FrameRateCap` skips whole refreshes, so 45 on a 60 Hz monitor gives 30.
- `Title` sets the title of the page. `MinimumSize` has no effect.
- On a phone or tablet `IsHandheld` is true, `SafeArea` tells what notches and system bars cover, `Orientation` holds the screen in fullscreen and `MaxPixelRatio` limits the sharpness. On desktop they keep their value and do nothing. See [Phones and gamepads](WEB.md#phones-and-gamepads).
- `Quit()` does nothing but write a line in the console: a page cannot close its own tab. Hide the button with `OperatingSystem.IsBrowser()`.

## Example

`samples/Sandbox/Scenes/WindowStation.cs` is a behaviour of the Sandbox `ui` scene. **F** toggles borderless, **X** exclusive, **Y** steps through window sizes, **U** changes monitor, **C** VSync and **O** a cap of 30 frames per second. A label shows the current state.
