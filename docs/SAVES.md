# Save games and player settings

`App.Saves` keeps named save slots and `App.Settings` keeps the player's options, such as volume and key bindings. Both work the same in the editor's Play, in the desktop player and in the browser.

## Save and load a game

```csharp
public sealed class Checkpoint : Behaviour
{
    public override async void OnTriggerEnter(Node other)
    {
        App.Saves.Data.Set("coins", 12);
        App.Saves.Data.Section("quests").Set("bridge", true);
        await App.Saves.Save("slot 1", title: "The old bridge");
    }
}
```

- `Save(slot, title, thumbnail)` keeps the game as it is at the call and writes it in the background. The task completes when the file is written.
- `Load(slot)` runs on the next frame. It loads the saved scenes and completes when they run with the saved state.
- `List()` returns a `SaveInfo` for each slot, newest first: title, time, play time, scene, version and thumbnail. `Exists(slot)` and `Delete(slot)` work on one slot.
- `Current` is the slot last saved or loaded, `PlayTime` the real time played across sessions, pauses included. `Reset()` starts a new game and keeps the slots.
- A slot name has 1 to 64 letters, digits, spaces, hyphens or underscores. Upper and lower case name the same slot.
- Vultured does not capture a thumbnail by itself. Pass the bytes of an image file, such as a small PNG that [`App.Captures.TakePicture`](PHOTO_MODE.md#take-a-picture-without-the-photo-mode) saved.

Call these methods from a script callback, not from another thread.

`App.Saves.Data` holds `bool`, `int`, `long`, `float`, `double`, `string`, enums, vectors and `Quaternion`. `GetList` and `SetList` hold lists of them, and `Section(name)` nests. `Get(key, fallback)` returns the fallback when the value is missing or has another type. A load replaces `Data`, so read the property again after it.

## Save the state of a scene

Add the **Saveable** component (Gameplay group) to each node the save must keep, or set it from a script with `node.Components = (node.Components ?? new()) with { Saveable = new() }`. Its seven switches choose what is kept: the transform, `Visible`, the velocities of a dynamic body or vehicle, what has come off a [Breakable](BREAKABLES.md) object, how a [Ragdoll](RAGDOLLS.md) lies, where its [state machine and behaviour tree](LOGIC_GRAPHS.md) are, and the scripts. Children need a component of their own.

For the scripts, a save keeps the [script fields](EDITOR.md#script-fields). For anything else, implement `ISaveable`:

```csharp
public sealed class Chest : Behaviour, ISaveable
{
    public bool Open;
    private int _coins = 5;

    public void WriteState(SaveSection state) => state.Set("coins", _coins);
    public void ReadState(SaveSection state) => _coins = state.Get("coins", 5);
}
```

A load applies everything in this order, before the first `Update`:

1. `App.Saves.Data`, `PlayTime` and `Current` change to the saved ones.
2. `Start()` runs on every script of the scene.
3. Prefab instances return, and nodes that were destroyed go.
4. Transforms and visibility return, then the bodies, characters and vehicles with their velocities.
5. Script fields return.
6. `ReadState` runs on every `ISaveable`.
7. State machines and behaviour trees go on where they were, with their blackboards.

The [marks in soft ground](GROUND_MARKS.md#save-games) of a scene return with it, unless its `GroundMarks.Settings.Save` is off.

Additive scenes follow the active one, each in the same order. One that a script loads in its own `Start` gets its saved state too.

The scenes the load replaces stop once the new one has started. Their scripts still see the `Data` from before the load, so what they write in `Stop` does not reach the loaded game. A `Save` from `Stop` keeps the scenes that are ending, not the new one. Call it from a script of the active scene, which stops first: after that a save fails.

A node returns by its ID, which the scene file keeps. A saved node that the scene no longer has is skipped.

### Prefabs spawned at runtime

An instance from `App.Prefabs.Spawn` returns when its root has the **Saveable** component. The save keeps the prefab's name, the parent and the IDs of the nodes, so script fields that refer to the instance find it again. Put the component on the prefab's child nodes whose state matters.

- A load first despawns the scene's live instances with a Saveable root, also those that `Start` has just spawned. In `ReadState`, ask `App.Prefabs.Instances(prefab)` for the current ones instead of keeping those from `Start`.
- `Start` runs on the returned instances, then their fields and state come back. The `configure` action of the first `Spawn` does not run again.
- Register prefabs built in code in `Start`, before the load needs them. A prefab the game no longer has is reported and left out, and so is an instance whose parent is gone.
- Nodes from `App.Spawn` and `App.Instantiate` do not return. Keep what you need to create them again in `Data` or in `ISaveable`.

A node with a Saveable component that the game destroyed, such as a collected coin, stays away after a load. A destroyed node without one comes back with its scene. A restore in place, without a scene catalog, cannot bring back a node of the scene that was destroyed after the save.

Timers, waits, tweens and animation times are not saved. Start them again in `ReadState`.

## Keep the player's settings

`App.Settings` is separate from the slots. It is read at startup and written by itself half a second after a change and when the game closes.

```csharp
public sealed class Options : Behaviour
{
    private Key _jump;

    public override void Start()
    {
        _jump = App.Settings.Section("keys").Get("jump", Key.Space);
    }

    // The mixer keeps the player's volumes in the settings and restores them: see AUDIO.md.
    public void SetVolume(float volume) => App.Mixer.Master.UserVolume = volume;

    public void SetJump(Key key)
    {
        _jump = key;
        App.Settings.Section("keys").Set("jump", key);
    }
}
```

## Change what a save holds

Raise `App.Saves.Version` when the meaning of the saved values changes, and set `App.Saves.Migrate` in the first scene, before any load:

```csharp
App.Saves.Version = 2;
App.Saves.Migrate = save =>
{
    if (save.Version < 2) save.Data.Set("coins", save.Data.Get("gold", 0) * 100);
    save.RenameScene("Forest", "Old forest");
};
```

`Migrate` runs when a slot with a lower version loads. The file changes only when the game saves again. Without `Migrate`, an older save loads unchanged with a warning. A save from a newer version is refused.

The section `vultured.dialogue` of a save holds the [dialogue variables](DIALOGUE.md#variables-and-saves).

## When something goes wrong

A failed `Save` or `Load` logs an error and fails its task. The game goes on.

- A slot goes by the name of its file, so a copied file is a slot of its own. A file whose name could not be a slot's is not listed.
- When two loads follow each other quickly, the later one wins and the earlier one may be cancelled.
- A damaged slot appears in `List()` with its `Error`. It does not load and stays on disk.
- A write goes to a temporary file that then replaces the slot. If the write fails, the slot keeps its previous save.
- Damaged settings are reported and the game starts with the defaults.
- The section `vultured.input` of `App.Settings` belongs to [input actions](INPUT.md), which keep the player's own bindings there, `vultured.window` to the [window](WINDOW.md#what-is-remembered), `vultured.camera` to the [camera shake](CAMERAS.md#let-players-turn-it-down), `vultured.options` to the [player options](PLAYER_SETTINGS.md#player-options) and `vultured.menu` to the rows a game adds to the settings menu.

## Where the files are

| Host | Place |
| --- | --- |
| Windows | `%LOCALAPPDATA%\<Company>\<Game>\saves\<slot>.json` and `settings.json` |
| Linux and macOS | The same folders under .NET's local application data folder, such as `~/.local/share` |
| Browser | `localStorage`, under `vultured/<company>/<game>/` |

Company and product name come from **Build settings**. Without a company, the game's folder is directly in the first one. The editor's Play uses the same place as the exported player. Changing either name later leaves the old saves behind.

In the browser, a site has about 5 MB for all its saves and settings, so keep thumbnails small. When it is full, the save fails and the previous one stays. When the browser blocks storage, saves last until the page closes. The browser simulates only [2D bodies](PHYSICS_2D.md), so it writes and restores no velocities of 3D ones.

## Inspect and clear the saves of a project

**File → Open save games folder** opens the folder. From the CLI or MCP:

```powershell
& $editor call $project save_game_list
& $editor call $project save_game_read '{"slot":"slot 1"}'
& $editor call $project save_game_clear '{"slot":"slot 1"}'
& $editor call $project save_game_clear '{"settings":true}'
```

`save_game_clear` without `slot` deletes every slot, and with `settings` also the player settings.

The **Save games** station in the Sandbox `scripting` scene (`samples/Sandbox/Scenes/SaveStation.cs`) uses the scene state: **J** hits the crates and spawns a chip from a prefab, **9** saves and **0** loads.
