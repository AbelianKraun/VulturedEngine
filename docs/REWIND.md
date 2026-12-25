# Rewind, replay and motion recording

`App.Recorder` keeps the last stretch of the game. A script can run time back and let the game go on from there, play the recording as a ghost or as an instant replay, and save it as an animation clip or a replay file. The editor records during Play with the same code.

A recorder stores positions. To store the input of a player and let the game make everything happen again, use a [play session](SESSIONS.md).

## Run time back

```csharp
public sealed class Rewinder : Behaviour
{
    public override void Start()
    {
        App.Recorder.Start();
        App.Recorder.BeginReached += App.Recorder.Resume;
    }

    public override void Update(Time time)
    {
        var held = Input.Keyboards[0].IsKeyPressed(Key.R);
        if (held && App.Recorder.State == RecorderState.Recording) App.Recorder.Rewind(speed: 2);
        else if (!held) App.Recorder.Resume();
    }
}
```

| Member | What it does |
|---|---|
| `Start(nodes)` | Forgets what it has and records after every fixed step: the nodes with everything below them, or the whole scene when none is named |
| `Rewind(speed)` | Stops the game and runs the picture back. `Speed` changes the pace, also to 0 or forward |
| `Seek(seconds)` | Shows one moment between `Begin` and `End` |
| `Resume()` | The game goes on from the moment that is shown. What came later is forgotten |
| `Cancel()` | Back to the present, as if nothing had been shown |
| `Capture(from, to, nodes)` | Copies a stretch out as a `Recording` |
| `Stop()`, `Clear()` | Stops recording and keeps what there is, or forgets it |
| `RewindStarted`, `BeginReached`, `EndReached`, `Resumed` | Events. `Resumed` says how many seconds were taken back |

Times are seconds of game since `Start`. While the past is shown, `App.Time.IsHeld` is true, `time.Delta` is 0 and no fixed step runs, in every loaded scene. `Update` still runs, so a script can read input, and `time.UnscaledDelta` goes on.

`App.CreateRecorder(new() { Seconds = 10, Budget = 4 << 20 })` makes another recorder with nodes of its own. A rewind of it takes back only those nodes.

## What goes back

- Transforms, parents and `Visible`.
- Bodies in 3D and 2D, characters, vehicles and ragdolls, with their velocities.
- Characters that fell or are getting up. A flinch from a hit is not kept: that moment shows the animation alone.
- Animators with their layers, fades and parameters and the state and blend of an animator controller, sprite animators, path followers, tweens of a **Transform tween** component, navigation agents and the timeline of the scene.
- The sculpting of the terrain, with its collision, shadows, plants and navigation, unless the terrain was resized or replaced since.
- The dialogue variables, and the conversation with its line, its choices and how much of it was read, also when it is over by now. A **Dialogue** component with **Once** that started later may start again.
- Breakable objects: pieces return to the object they came off.
- Timers from `App.After` and `App.Every` of recorded nodes. A timer that ended since is back, and one that was made since is gone. A timer in real time (`unscaled: true`) stays.
- Behaviours that implement `IRecordable`, with what they write:

```csharp
public sealed class Health : Behaviour, IRecordable
{
    private int _points = 100;

    public void Record(RecordWriter state) => state.Write(_points);
    public void Restore(RecordReader state) => _points = state.ReadInt();
}
```

`Restore` runs for every moment that is shown, so it should only put values back. Other fields keep their present value.

Nodes that were spawned later are hidden while an earlier moment is shown, and destroyed when the game goes on from it. What scripts spawn while the past is shown, such as a marker, stays visible.

The terrain and the dialogues go back only with a recorder of the whole scene. One that was started with nodes leaves them alone.

While the past is shown the player cannot advance a dialogue or choose an answer. After `Resume` its line is not spoken again. A conversation that a cutscene holds stays with the cutscene, which does not go back.

## What does not go back

| | While the past is shown | After `Resume` |
|---|---|---|
| Particles, trails, decals, ground marks, weather | Stand still | Go on from the present |
| Cloth, soft bodies, fluids, cables | Stand still | Go on from the present |
| Sounds and music | Play on | Play on |
| Painted and dynamic textures, terrain layers and holes | Keep what was painted or cut | Keep what was painted or cut |
| Cutscenes | Stand still | Go on from the present |
| [State machines and behaviour trees](LOGIC_GRAPHS.md) | Stand still | Go on from the present |
| Tweens a script started, ECS entities | Stand still | Go on from the present |
| Nodes that were destroyed | Stay away | Do not come back |
| `App.Time.Total` | Stands still | Goes on, it never runs back |
| `await App.Delay` | Waits | Waits for the time it had left |

To take a sound along, pause it on `RewindStarted` and play it on `Resumed`. Hide a node instead of destroying it when it must be able to return.

The events that tell of a change, such as `CharacterRagdoll.StateChanged` and `OnAnimationState`, are not raised for a change that a rewind makes. A script that keeps such a state for itself should record it.

The game does not repeat itself exactly after a rewind. Positions and velocities return, but not the contacts the physics engine keeps between steps, so a stack that falls again falls much the same way, not to the millimetre. A vehicle with the PhysX backend starts its engine and wheels over and takes a moment to reach the same speed. The raycast backend returns in full.

## Replay

```csharp
var lap = App.Recorder.Capture(nodes: car);
var ghost = App.Replay(lap, new() { Material = glass, Loop = true });
ghost.Ended += () => Log.Info("The ghost is home.");
```

| `Mode` | Plays on |
|---|---|
| `Ghost` | Copies of the nodes that only look like them. They collide with nothing and run no scripts |
| `InPlace` | The recorded nodes, while the rest of the game goes on. Their bodies push what they meet |
| `WholeScene` | The recorded nodes while the game stands still. The present comes back at the end |

`Speed` is 1 for real time, 0.25 for slow motion and negative for backwards; it can change while the replay plays, like `Cursor` through `Seek`. `Source` names another node to play the part of the recorded one. `Started` and `Ended` are events, and `Stop()` ends it. A looping replay ends only with `Stop()`.

The camera is free unless `Cameras` is true: the player or a [virtual camera](CAMERAS.md) can look at an instant replay from elsewhere, because cameras move in real time while the game is held. With `Cameras` the main camera and the virtual cameras move as they did.

Only one thing at a time can hold the game: a replay of the whole scene ends a rewind and another such replay that show the same nodes, and a rewind ends them too.

A replay does not give `IRecordable` behaviours their state, and leaves the terrain and the dialogues as they are now; a dialogue waits while the game stands still. A ragdoll cannot be a ghost, and the ghost of a character that fell keeps the pose of its clip: save them as a clip.

## Save a recording

- `App.SaveClip(recording, "Clips/crash.glb")` writes a model with one clip that has the name of the file. It is an asset like any other model: place it, and play the clip with an [Animator](ANIMATION.md) or in a cutscene. Bones that animators moved are part of the clip, and so is the fall of a character with a Ragdoll component. A **Humanoid ragdoll** becomes a model of its own, so capture it alone. To use the clip in an [animator controller](ANIMATOR_CONTROLLER.md), give the controller to the saved model. When the model is a person, any other can play the clip as `Clips/crash.glb#crash`, see [Humanoid characters](HUMANOID.md). Keys that a straight line between their neighbours gives to within 0.5 mm and 0.05 degrees are left out.
- `App.SaveReplay(recording, "Replays/lap.replay")` writes a replay file. `App.LoadReplay` reads it, and `App.Replay` plays it on the nodes with the same IDs or on `Source`. Name the file in a string literal of a script, so that an export packs it.
- `recording.ToSequence()` gives a timeline for `Scene.Timeline`.

`Recording.Save` and `Recording.Load` take any stream, for example to keep the ghost of a best lap.

## In the editor

During Play, the circle in the toolbar turns recording on and off. A row below the toolbar shows the recording of the active scene:

- Drag in the strip to look back. This pauses the game. **Run back** and **Run forward** play the recording while the game is paused.
- **Resume** or **Step** goes on from the moment that is shown. The arrow button returns to where the game was paused.
- The two mark buttons choose the stretch to save, from here on and up to here.
- **Save…** writes the selection, an object of the running scene or the whole scene, as a clip or a replay file under `Assets/`. The hierarchy cannot be used during Play, so select before it or choose the object in the dialog, which also lists what scripts spawned.

The recording ends with Play and with a change of the active scene. Scenes that were loaded additively stand still while you look back, and do not go back.

## Memory

A recorder keeps 60 seconds and at most 32 MB unless you choose otherwise. When one of the two limits is reached, the oldest second goes. A frame holds only what a prediction from the two frames before it got wrong, and every sixtieth frame is complete.

One minute at 60 steps a second takes:

| Scene | Memory |
|---|---|
| 1,000 nodes that stand still | 1.8 MB |
| The same with a pile of 100 boxes, pushed every 5 seconds | 5.7 MB |
| The same with 100 more nodes that never stop | 10.6 MB |
| 20 nodes that never stop | 1.0 MB |

So 32 MB hold about 3 minutes of the third scene and more than 5 of the second. Set `Seconds` for that much. `Recorder.Bytes` tells what a recording takes now. The two seconds unpacked for the picture come on top. Recording the 1,200 nodes of the third scene took 0.13 to 0.14 ms a step, in three runs of a Release build on a desktop computer that was busy with other work. Each spawn or destruction starts a new complete frame with a list of the nodes, which takes about 70 KB in a scene of 1,000 nodes. A game that fires ten shots a second there and removes them again keeps about 20 seconds in 32 MB. Sculpting takes 4 KB for each 32 by 32 samples that a frame changes. To need less, name the nodes that matter in `Start`, or record every other step with `StepInterval = 2`: nodes are blended between frames.

## In the browser

Recording, rewinding, ghosts and replays work as on desktop for what the browser simulates: transforms, characters, 2D physics, breakable objects, animators, followers, tweens, agents, timers and `IRecordable`. It simulates no 3D bodies, vehicles or ragdolls, so those stay where their nodes are. `App.LoadReplay` reads files of the package. `App.SaveClip` and `App.SaveReplay` throw `NotSupportedException`, because there is no project folder; `Recording.Save` writes to a stream.
