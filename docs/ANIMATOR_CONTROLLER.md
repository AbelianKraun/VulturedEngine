# Animator controllers

An animator controller is a state machine for an [Animator](ANIMATION.md): states play clips, and transitions between them read parameters. A script says how fast the character goes and that it jumps; the controller decides which clip shows and how it blends. It is a `.animator` file under `Assets/`, and the desktop and web players run it with the same code.

## Start one

1. In the asset browser choose **New → Animator controller**, which starts with one idle state, or use `animator_controller_set` from the command line.
2. Select the character and set **Controller** on its Animator card. The clip and blend space fields go away, because the controller chooses what plays.
3. Press **Open in Animator**, or double-click the asset.

## What it holds

**Parameters** are a float, an int, a bool or a trigger. A trigger stays on until a transition uses it, so a jump asked for in the middle of a blend comes after it.

**States** play one of these:

- a clip of the model, or one of another character such as `Models/Walks.glb#Walk`, see [Humanoid characters](HUMANOID.md)
- a blend space over one or two parameters, as in [Blend spaces](ANIMATION.md#blend-spaces)
- a state machine of its own, such as `Air` with `Rise`, `Fall` and `Land` in it
- nothing, for a layer that shows only now and then

A state has a speed and can loop. The entry state is where the machine starts. A path names a nested state: `Air/Land`.

**Transitions** go from one state to another, or from **Any state** of the machine. A transition starts when all of these are true:

- its conditions hold: greater or less than, equal or not for ints, on or off for bools, set for triggers
- the state has played for its exit time, if it has one. It counts passes of the clip: 0.9 is shortly before the end

The first one in the list that may start wins. Those from any state come before the others, and those of an outer machine before those of a nested one. A layer starts at most one a frame. **Blend** is the length of the crossfade in seconds, and **Keep in step** starts the new clip at the same fraction of its cycle.

**Interrupted by** says what may start another transition during the blend: nothing, the transitions of the state being left, those of the state being entered, or both. The state being left can interrupt only with transitions that stand before this one and have no exit time.

**Layers** apply over the base in order, each with a machine, a weight and a mask of bones. An additive layer adds its clip's change from the first frame.

## From a script

```csharp
public sealed class Hero : Behaviour
{
    private Animator _animator = null!;

    public override void Start() => _animator = App.GetAnimator(Node)!;

    public override void Update(Time time)
    {
        _animator.SetFloat("speed", _speed);
        _animator.SetBool("grounded", _onGround);
        if (_jumped) _animator.SetTrigger("jump");
    }

    public override void OnAnimationState(AnimatorStateChange change)
    {
        if (change.Enters("Air")) _whoosh.Play();
        if (change.Exits("Air")) _thud.Play();
    }

    public override void OnAnimationEvent(AnimationEvent marker)
    {
        if (marker is { Name: "footstep", State: "Run" }) _step.Play();
    }
}
```

`OnAnimationState` and `OnAnimationEvent` run on the behaviours of the Animator's node, before `Update`. From another node, subscribe to `animator.StateChanged`. An event's `State` is the state whose clip holds the marker.

| Call | Effect |
| --- | --- |
| `SetFloat`, `SetInt`, `SetBool`, `SetTrigger`, `ResetTrigger` | Set a parameter; `GetFloat`, `GetInt`, `GetBool` read it |
| `animator.StateMachine` | The machine of the base layer; other layers have theirs at `animator.FindLayer("Arms")!.Machine` |
| `machine.State`, `IsIn("Air")`, `Passes` | The state it is in, and how much of it has played |
| `machine.Transition` | The blend under way with `From`, `To` and `Progress`, or null |
| `machine.History` | The last 32 changes with their reasons |
| `machine.Play("Air/Land", fade: 0.1f)` | Goes to a state whatever the transitions say |
| `animator.SetController(App.LoadAnimatorController("Hero.animator"))` | Gives an Animator another controller; null takes it away |

During a transition `State` is already the new state. `AnimatorController` is a record, so a script can also build one, or change one with `with`, and pass it to `SetController`.

## The Animator window

**Edit → Animator…** opens it too.

- Right-click the canvas to add a state. Drag from the dot of a state to another state to connect them. Drag a state to move it, and double-click a nested machine to go into it. The path above the canvas leads back out.
- The left side has the layers and the parameters with their starting values. The right side has what is selected: a state, a transition with its conditions, or the controller.
- **Preview model** is the model or sprite rig whose clips and bones the lists offer. The game does not read it.
- A blend space shows as a plot. Drag a clip to move its point, or drag anywhere else to move the cross and see each clip's share.
- **Play preview** plays the state on the selected character in the scene view, or on the first one that uses this controller. The scene does not change.
- The window has its own undo, with 100 steps. A change is saved to the file at once. If another program leaves the file so that it cannot be read, the window says why and takes no changes until it can. The Logic graph window works the same way.

### While the game plays

Choose a character at the top of the window, or select it in the Hierarchy. The canvas marks its state with the progress of the clip, and the transition that blends with a dot that moves along the arrow. The parameters show their values, and you can change them until Stop. **Last changes** lists the character's transitions with their reasons, for example `speed > 0.1 (0.25)`. States and transitions cannot be edited during Play.

## Problems

The [Problems list](EDITOR.md) warns about a clip or a mask bone that the model lacks, a clip of another character that cannot play on it, a state that no transition leads to, and a transition that can never start. They do not block Play: a state with a missing clip shows the pose of the layers below. A component whose controller file is missing or cannot be read is an error.

## From the command line

`animator_controller_read` returns a controller with its states and problems. `animator_controller_set` changes the fields you give, and creates the file if there is none. Use `component_set` to set `controller` on `animator`.

## Example

View 5 of the **animation** Sandbox scene (press **C** five times) has a runner that a controller takes through idle, walk, run and a jump. **N** changes its pace and **M** makes it jump. The four plates light up with the state it is in, and its arms cheer on a layer of their own when it lands. The code is in `samples/Sandbox/Scenes/AnimationScene.Controller.cs`.
