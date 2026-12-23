# Animation

An **Animator** component plays the clips of a glTF model on the nodes and skins under its node. It can play one clip, as before, or blend several. Desktop and web player share the code, so everything here works in both.

Get the running Animator with `App.GetAnimator(node)`. Clips, blend spaces, layers and bones are named by strings; a clip's name is the one in the glTF file.

## Play and crossfade

```csharp
var animator = App.GetAnimator(Node)!;
animator.Play("Walk");                         // at once
animator.Play("Swing", fade: 0.2f);            // over 0.2 s, while Walk plays on underneath
animator.Play("Run", fade: 0.3f, sync: true);  // starts at Walk's fraction of the cycle and stays in step
```

`Play` also takes a clip index and sets `Playing`. A new fade may start before the last one ends. A fade runs in real time: `Speed` changes how fast the clips play, not how long the fade takes. `Select`, `Seek`, `Advance`, `Loop` and `Speed` work as they always did, on the base layer.

## Blend spaces

A blend space mixes clips by one or two parameters. Its clips play in step, whatever their lengths, so the feet of a walk and a run land together.

```csharp
animator.AddBlendSpace(new()
{
    Name = "Locomotion",
    ParameterX = "speed",
    Points = [new() { Clip = "Idle", X = 0 }, new() { Clip = "Walk", X = 1.4f }, new() { Clip = "Run", X = 4 }],
});
animator.Play("Locomotion", fade: 0.2f);
animator.SetFloat("speed", velocity.Length());
```

With one parameter, the two clips around the value share the weight. Set `ParameterY` as well for a 2D space, such as strafing by direction, and place each clip with `X` and `Y`. The engine does not smooth parameters: change them gradually if the input jumps.

## Layers

Layers apply over the base layer in order. Each has its own clip or blend space, `Weight`, `Speed` and `Loop`.

```csharp
var arms = animator.AddLayer("Upper body");
arms.Mask = animator.Model.CreateMask("Spine");  // Spine and every bone below it
arms.Play("Wave", fade: 0.2f);
arms.Stop(fade: 0.2f);                           // back to the pose below

var breath = animator.AddLayer("Breath", additive: true);
breath.Play("Breath");
```

An additive layer adds the difference between its clip and that clip's first frame, for breathing and aim offsets. `mask.Set("Arm.L", 0.5f)` gives a bone and those below it a partial weight, and `children: false` changes one bone alone. A clip moves only the bones it has keys for; the others keep the pose below.

## Events

A marker on a clip calls `OnAnimationEvent` on the behaviours of the Animator's node, on the main thread and before `Update`.

```csharp
public override void OnAnimationEvent(AnimationEvent marker)
{
    if (marker.Name == "footstep" && marker.Weight > 0.3f) _step.Play();
}
```

- A marker is reported once each time playback passes it: on a long frame, when the clip loops and in reverse. `Seek` and `Select` skip what they jump over.
- Clips that play in step, in a blend space or a synced fade, report only the markers of one, so a walk half blended into a run does not sound two steps. It is the heaviest one as the pass begins, and it reports until that pass ends. In a plain fade both clips report.
- `Weight` is how much of the clip was showing.

Mark events in the editor, in the Animator's clip timeline. They are kept in the model's import settings, so they survive a reimport and apply to every Animator that plays the model. A script adds its own to one Animator with `AddEvent(clip, seconds, name)` and removes them with `RemoveEvents`. Code that is not a behaviour can use `animator.EventRaised`.

## Root motion

By default a walk clip that moves its root bone moves the character away from its node. With root motion the bone stays in place and its movement over the ground, and its turn about Y, go where you choose:

| Mode | The motion |
|---|---|
| `Off` | stays in the pose |
| `Script` | is in `animator.RootMotion` each frame, for the script to use |
| `Node` | moves the Animator's node |
| `Character` | walks the character controller on the node or its nearest ancestor that has one, with collisions and gravity |

```csharp
animator.UseRootMotion(RootMotionMode.Node);              // the topmost joint of the skin
animator.UseRootMotion(RootMotionMode.Script, "Hips", vertical: true);
```

Bob and lean stay in the pose. Pass `vertical: true` for clips that climb; with `Character` it has no effect, since gravity moves the controller up and down. With `Character`, turn off the controller's **Keyboard** setting, which would walk it a second time. Only the base layer gives root motion.

## In the editor

The Animator card has the clip or blend space to start with, the starting parameters, blend spaces, layers with their masks, and root motion. Without a blend space or layers the preview shows the chosen clip; otherwise pick one in **Preview** to scrub it. **Events of** the clip adds a marker at the preview time. In Play the card shows what is playing, with sliders for the parameters and layer weights; they change only the running scene.

From the command line, `component_set` takes `blendSpaces`, `blendSpace`, `parameters`, `layers`, `rootMotion` and `rootBone`, `asset_animation_events` replaces a clip's events, and `asset_model_inspect` lists clips, events and bones.

The **animation** Sandbox scene has a mannequin that uses all of this: **T** changes its pace and **G** makes it wave.
