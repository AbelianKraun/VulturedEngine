# Record a play session and replay it

`App.Session` records what a player does and plays it again with the same result. Use it to see a bug again, to send it to someone else, and to turn it into a [test](TESTING.md).

A recording holds the input, the length of every frame, the seed of `App.Random`, the size of the window and what the game read from its saves. It holds no positions: the game itself makes everything happen again. To run time back inside a game, use [`App.Recorder`](REWIND.md) instead, which stores positions and no input.

## Record and replay in the editor

1. Press the film button beside **Play** in the toolbar. The scene starts and the recording runs. During Play, the button starts the scene over with the state of that moment and records from there.
2. Play until the bug shows, and stop. The recording goes to `Library/Sessions` in the project.
3. Open **View → Sessions**, select the recording and press **Replay**. The replay pauses at its end.

**Replay to** starts the game over, runs to the second you set as fast as it can and pauses there. The buttons below it do the same for the marks that a script left. Looking back with the [rewind strip](REWIND.md) ends a recording or a replay.

What you change in the running game with the inspector, the gizmo or the time scale is not in a recording.

**Keep the last** makes a new recording of the last seconds. It starts with a save of that moment.

## Record from a script

```csharp
public sealed class BugReport : Behaviour
{
    public override void Start() =>
        App.Session.Ended += result => Log.Info(result.Matches ? "The same again" : $"Another way from {result.Divergence}");

    public override void Update(Time time)
    {
        // A replay presses the recorded keys too, so look at the state first.
        if (App.Session.State != PlaySessionState.Idle) return;
        var keys = Input.Keyboards[0];
        if (keys.IsKeyPressed(Key.F6)) App.Session.Record();
        else if (keys.IsKeyPressed(Key.F8) && App.Session.Last is { } last) App.Session.Replay(last);
    }
}
```

| Member | What it does |
|---|---|
| `Record(settings)` | Starts the scenes over at the next frame, with the state of this moment, and records |
| `Stop()` | Ends the recording and returns it, or ends the replay. The game goes on with the player's input |
| `Replay(recording, startAt)` | Starts over with the recording. The first `startAt` seconds run as fast as they can. The game can go on after the end, but a save fails there with a line in the log: the player's saves stay as they are |
| `Mark(text)` | Names this moment in the recording |
| `State`, `Seconds`, `Frame` | What runs now, and how far it is |
| `Last`, `Result`, `Divergence` | The last recording, how the last replay ended and the first frame that went another way |
| `Ended`, `Diverged` | Events |
| `App.Random` | Random numbers that a replay draws again |
| `App.SaveSession(recording, "Bug.session")`, `App.LoadSession("Bug.session")` | Writes and reads a `.session` file in `Assets/` |

Recording and replay both start the scenes over, and your behaviours with them. A field of a behaviour starts fresh, unless it is public or the behaviour is [`ISaveable`](SAVES.md). Look at `App.Session.State` in `Start` to know what runs.

`SessionSettings` has these options:

- `FromStart` starts the scene as the game begins it, without the state of this moment.
- `File` names a file on the disk. Every frame goes there before the game runs it, so a recording survives a crash up to the frame that crashed. `Record` throws when the file cannot be written; when the disk is full later, the recording ends and the game goes on. Without a file the recording stays in memory and ends at `MaxBytes`, 64 MB by default.
- `CheckInterval` and `Check` choose how often the game is compared, and which nodes with everything below them. By default that is every frame and every node. A replay finds the nodes of `Check` by their `Id`, so give a node that a script makes a fixed `Id` of your own. The log names a node that is missing.

A frame takes about 10 bytes, and more while the mouse moves.

## Record from the command line

```powershell
& $editor play $project --record bug.session
& $editor play $project --replay bug.session
& $editor edit $project --play-on-start --record bug.session
./MyGame.exe --record bug.session
./MyGame.exe --replay bug.session
```

An exported game takes the same two options, so a player can send you a recording. `--replay` ends with exit code 1 when the game went another way.

```powershell
& $editor call $project session_list
& $editor call $project session_info '{"recording":"bug.session"}'
& $editor call $project session_replay '{"recording":"bug.session"}'
& $editor call $project session_trim '{"recording":"bug.session","seconds":10}'
& $editor call $project session_test '{"recording":"bug.session","name":"StuckDoor","ends":["Level/Door=0,2,0"],"values":["Level/Door:Door.Open=true"]}'
```

`session_replay` plays the saved project without a window and returns the first frame that differs. `session_trim` puts the new recording in the list, or in the file named by `output`, which must not exist yet. The same commands are MCP tools.

## Turn a bug into a test

**Make a test** in the Sessions panel, or `session_test`, copies the recording to `Tests/Recordings` and writes a class that plays it:

```csharp
[Test(Scene = "Main", TimeLimit = 60, Width = 1280, Height = 720)]
public async Task The_recorded_session()
{
    var replay = await PlayRecording("Recordings/StuckDoor.session");
    Assert.Matches(replay);
    Assert.NoProblems(App);
    Assert.Near(new(0f, 2f, 0f), Find("Level/Door").WorldMatrix.Translation, 0.1f);
}
```

| Check | Meaning |
|---|---|
| The game does exactly the same | `Assert.Matches`. It fails as soon as you change how the game moves, so turn it off for a test of a bug you fix |
| No script reports a problem | `Assert.NoProblems` |
| Position | A node is somewhere at the end, or comes there at some moment |
| Value of a behaviour | A field or property has a value at the end |

The test starts over with the script types it was compiled with, so static fields of your scripts keep their values there. Set them in `Start`, or keep such state on a behaviour.

The file is yours to change. Run it like every other [test](TESTING.md#run-tests-in-the-editor).

## When a replay goes another way

The recording has a checksum of the nodes for every frame: their transforms and whether they are visible, the bodies of ragdolls, the states and blackboards of [state machines and behaviour trees](LOGIC_GRAPHS.md), what [`IRecordable`](REWIND.md) behaviours write, and the input actions. About once a second it also has the positions of the nodes that moved. A replay compares both, reports the first frame that differs and names a node that stands elsewhere:

```text
The replay goes another way than the recording from frame 31 (0.517 s), node 'Main Camera' at <0, 1.65, 8.9> instead of <0, 1.65, 8.8>.
```

After a change of the game this is what you want to know. Without one, a script takes something from outside the game. Replace what is on the left:

| The replay cannot repeat | Use |
|---|---|
| `Random.Shared` or `new Random()` | `App.Random` |
| `DateTime.Now`, `Stopwatch` | `time.Total`, `App.After` |
| `Task.Run`, threads, `HttpClient`, files on the disk | `App.Saves` for files. Nothing for the others |
| `Guid.NewGuid()` in something that decides | `App.Random` |

The engine cannot repeat these either:

- Where a sound, a piece of music or a video is at. Do not let the game wait for them.
- What a script reads back from the graphics card, and pictures and clips it takes.
- What you change in the editor while a recording or a replay runs: the inspector, the gizmo, a material, the blackboard, a parameter of an animator or the time scale. No recording holds it, so a replay counts as another way from that frame on and names the change.
- Another computer or platform. PhysX gives the same result with the same program on the same kind of processor. A recording from Windows usually goes another way in the browser, which has other physics, and may on another processor. The replay warns when the platform is not the recorded one.
- Changes of the scancodes that a script reads with `IsScancodePressed`.

PhysX runs on several threads and still gives the same result, because the engine steps it with fixed steps and in the same order. The two replays in the tests of the engine check that.

A recording that starts in the middle of a game, or the end that **Keep the last** makes, starts with a save. What a behaviour keeps in a private field is not in it. So the short recording can go another way than the long one, which `session_trim` reports. The short one still repeats itself.

While a session runs, the automatic quality, and what fluids leave out to hold the frame rate, stand still. A replay has the size of the recorded window. It neither sees nor changes the save files of whoever watches.

## In the browser

`App.Session` works as on desktop, with the keyboard, mouse, fingers and pads of the page, and the files are the same. There is no disk, so `File` is ignored and a closed tab takes the recording with it. `App.SaveSession` offers it as a download. A page has no `--record`; call `App.Session.Record` from a script.

## Example

The Sandbox scene `physics` has a bowling lane. Press the period key to go there, 7 to start over and record, the arrows and Space to play, 8 to stop and 9 to replay. The behaviour is `samples/Sandbox/Scenes/SessionKeys.cs`.
