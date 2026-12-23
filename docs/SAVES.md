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
- Vultured does not capture a thumbnail. Pass the bytes of an image file, such as a small PNG.

Call these methods from a script callback, not from another thread.

`App.Saves.Data` holds `bool`, `int`, `long`, `float`, `double`, `string`, enums, vectors and `Quaternion`. `GetList` and `SetList` hold lists of them, and `Section(name)` nests. `Get(key, fallback)` returns the fallback when the value is missing or has another type. A load replaces `Data`, so read the property again after it.

## Save the state of a scene

Add the **Saveable** component (Gameplay group) to each node the save must keep, or set it from a script with `node.Components = (node.Components ?? new()) with { Saveable = new() }`. Its four switches choose what is kept: the transform, `Visible`, the velocities of a dynamic body or vehicle, and the scripts. Children need a component of their own.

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
3. Transforms and visibility return, then the bodies, characters and vehicles with their velocities.
4. Script fields return.
5. `ReadState` runs on every `ISaveable`.

Additive scenes follow the active one, each in the same order.

A node returns by its ID, which the scene file keeps. A saved node that the scene no longer has is skipped. Nodes created at runtime have a new ID in each run, so a save does not bring them back: keep what you need to create them again in `Data` or in `ISaveable`.

## Keep the player's settings

`App.Settings` is separate from the slots. It is read at startup and written by itself half a second after a change and when the game closes.

```csharp
public sealed class Options : Behaviour
{
    private Key _jump;

    public override void Start()
    {
        App.Audio.MasterGain = App.Settings.Get("volume", 0.8f);
        _jump = App.Settings.Section("keys").Get("jump", Key.Space);
    }

    public void SetVolume(float volume)
    {
        App.Audio.MasterGain = volume;
        App.Settings.Set("volume", volume);
    }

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

## When something goes wrong

A failed `Save` or `Load` logs an error and fails its task. The game goes on.

- A damaged slot appears in `List()` with its `Error`. It does not load and stays on disk.
- A write goes to a temporary file that then replaces the slot. If the write fails, the slot keeps its previous save.
- Damaged settings are reported and the game starts with the defaults.

## Where the files are

| Host | Place |
| --- | --- |
| Windows | `%LOCALAPPDATA%\<Company>\<Game>\saves\<slot>.json` and `settings.json` |
| Linux and macOS | The same folders under .NET's local application data folder, such as `~/.local/share` |
| Browser | `localStorage`, under `vultured/<company>/<game>/` |

Company and product name come from **Build settings**. Without a company, the game's folder is directly in the first one. The editor's Play uses the same place as the exported player. Changing either name later leaves the old saves behind.

In the browser, a site has about 5 MB for all its saves and settings, so keep thumbnails small. When it is full, the save fails and the previous one stays. When the browser blocks storage, saves last until the page closes. The browser simulates no bodies, so it neither writes nor restores velocities.

## Inspect and clear the saves of a project

**File → Open save games folder** opens the folder. From the CLI or MCP:

```powershell
& $editor call $project save_game_list
& $editor call $project save_game_read '{"slot":"slot 1"}'
& $editor call $project save_game_clear '{"slot":"slot 1"}'
& $editor call $project save_game_clear '{"settings":true}'
```

`save_game_clear` without `slot` deletes every slot, and with `settings` also the player settings.

The **Save games** station in the Sandbox `scripting` scene (`samples/Sandbox/Scenes/SaveStation.cs`) uses the scene state: **J** hits the crates, **9** saves and **0** loads.
