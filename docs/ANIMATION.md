# Animation

An **Animator** component plays the clips of a glTF model on the nodes and skins under its node. It can play one clip, as before, or blend several. Desktop and web player share the code, so everything here works in both.

Get the running Animator with `App.GetAnimator(node)`. Clips, blend spaces, layers and bones are named by strings; a clip's name is the one in the glTF file. A character with the bones of a person also plays the clips of others, by names such as `Models/Walks.glb#Walk`: see [Humanoid characters](HUMANOID.md).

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

To let transitions choose what plays instead of a script, use an [animator controller](ANIMATOR_CONTROLLER.md).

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

## Constraints

Clips know nothing of the scene: a walk made for a flat floor cuts through steps, and a hand passes beside the handle. Constraints correct the pose after the clips are blended, so a foot stands on the step, a hand reaches the handle and a head turns to what matters.

| Constraint | What it does |
|---|---|
| `TwoBoneIk` | bends an arm or a leg so that its last bone reaches `Target` |
| `ChainIk` | bends a tail, a tentacle or a rope of bones so that its last bone reaches `Target` |
| `LookAtConstraint` | turns a head, or a chain of bones up from it, to face `Target` |
| `FootPlacement` | stands the feet on the ground under them, with the hips and soles to match |

Write them in the Animator component, or add them to a running Animator from a script:

```csharp
private TwoBoneIk _reach = null!;

public override void Start()
{
    var animator = App.GetAnimator(Node)!;
    _reach = animator.AddConstraint(new TwoBoneIk("Reach", "Hand.R") { Target = Scene.Root.Find("Handle"), Weight = 0 });
    animator.AddConstraint(new LookAtConstraint("Gaze", "Head", bones: 2) { Target = Scene.Root.Find("Bird") });
    animator.AddConstraint(new FootPlacement("Feet", ["Foot.L", "Foot.R"]));
}

public override void Update(Time time) => _reach.Weight = MathF.Min(1, _reach.Weight + time.Delta * 3);

public override void Stop() => App.GetAnimator(Node)?.RemoveConstraint(_reach);
```

`FindConstraint<FootPlacement>("Feet")` gets one that the component made. Bones and names are fixed when a constraint is created; everything else can change at any time. `Weight` goes from 0, the animation alone, to 1. Raise and lower it over a few frames so that a limb does not jump. An unknown bone or a name already in use throws an `ArgumentException`; in a component, a constraint that the model has no bones for is logged and left out.

**Order.** Constraints run in the order of `Constraints`, each on the result of those before it, once a frame: after `Update`, tweens and physics, and before `LateUpdate`. So a target moved in `Update` is reached in the same frame, and `LateUpdate` reads the final pose. If `LateUpdate` moves a target, call `animator.SolveConstraints()` to apply them again.

**Two-bone IK.** Name the last bone: the hand or the foot. The two bones above it bend, and joints between them, such as twist bones, are not supported. The elbow or knee keeps the direction it has in the clip unless `Pole`, a node, says where to point it. `Bend` is the direction for a limb that the clip leaves straight. `MatchRotation` goes from 0 to 1 and gives the hand the target's rotation. A target out of reach straightens the limb towards it.

**Chain.** `ChainIk("Tail", "Tail.5", bones: 4)` turns the four bones above `Tail.5`, starting from the animated pose. `Bend` is the side a straight chain gives way to when the target comes near. A target out of reach straightens the chain towards it.

**Look-at.** `Bones` is how many bones share the turn, counting up from the named one: 2 is head and neck. `Forward` is the way the bone faces with the model at rest, +Z by default. `MaxYaw` and `MaxPitch` limit the turn in degrees, and `Smoothing` is the time in seconds to follow a target. When the target leaves the scene or becomes null, the gaze returns to the animation.

**Foot placement.** The clip must walk on a flat floor at the height of the Animator's node. Each foot keeps its height over that floor, now over the ground below it. The hips move until the lower foot reaches. `StepHeight` is how far the ground may be above or below the node, `MaxTilt` limits how far the soles follow a slope, `FootHeight` is the ankle's height over the sole (0 takes it from the model) and `LayerMask` picks the collision layers to stand on. The character's own colliders are ignored. While a character controller on the node or above it is in the air, the feet follow the clip. `FeetOnGround` and `PelvisOffset` tell what it did.

- On desktop the feet stand on physics colliders and on the terrain.
- In the browser they stand on the box, sphere, capsule and mesh colliders of **Body** components and on the terrain.

**Holding objects.** Every bone is a node, so parent an object to it: `Node.Find("Hand.R")!.Add(sword)`, or drag it onto the bone in the **Hierarchy**. It follows the pose, constraints included. For a two-handed tool, give it a child node at the second grip and make that the `Target` of the other hand.

## Spring bones

Hair, tails, straps and capes that no clip moves swing by themselves with the **Spring bones** component. It takes chains of bones and lets them lag behind the character, hang, blow in the wind and stay out of its body.

```csharp
Node.Components = Node.Components! with
{
    SpringBones = new()
    {
        Chains = [new() { Root = "Hair*", Stiffness = 2, StiffnessCurve = [new(0, 1.3f), new(1, 0.5f)] }],
        Colliders =
        [
            new() { Bone = "Head", Radius = 0.12f },
            new() { Bone = "UpperArm.L", EndBone = "LowerArm.L", Shape = SpringColliderShape.Capsule, Radius = 0.06f },
        ],
    },
};

var springs = App.GetSpringBones(Node)!;                          // from the next frame
springs.Settings = springs.Settings with { Wind = new(6, 0, 0) }; // the chains keep swinging through the change
springs.Weight = 0.5f;
springs.Reset();
```

Put it on the node of the Animator, or above it. Without an Animator the chains are plain nodes below the component, such as a tail of separate meshes; a script or a tween may still move them, and the swing comes on top. Setting `SpringBones` to null removes it, and the bones go back to their pose.

**Chains.** `Root` is the first bone that swings, with everything below it. `*` and `?` stand for any text and any letter: `Hair*` starts a chain at each topmost bone that fits. `Exclude` names bones that stay as animated. The root of another chain further down starts new settings there. `Bones` lists what was found; a name that fits nothing is logged.

| Setting | What it does |
|---|---|
| `Stiffness` | how fast the chain springs back to the animated pose, in swings per second; 0 hangs loose |
| `Damping` | 0 swings for long, 1 comes back without passing the pose |
| `Drag` | how hard the air holds the chain; the wind pushes through it |
| `Gravity`, `GravityDirection` | a pull in m/s² on top of the hang that the pose already has |
| `MoveInertia`, `TurnInertia` | how much of the node's movement and turning the chain lags behind, from 0 to 1 |
| `MaxAngle` | the furthest each bone bends from its pose, in degrees |
| `Stretch` | how much longer or shorter a bone may get; 0 keeps the lengths |
| `Radius` | how far the bones keep from the colliders |

`StiffnessCurve`, `DampingCurve`, `DragCurve`, `GravityCurve` and `RadiusCurve` multiply their setting along the chain, from the first bone at 0 to the last at 1.

**Colliders.** Spheres, and capsules from a bone to another or to an offset, move with the bones that carry them. An empty `Bone` is the component's node. `Ground` adds a floor at `GroundHeight` over the node. They hold the ends of the bones and not the space between them, so a long bone can still cut a corner. Chains do not touch each other.

**Wind.** `Wind` blows on this component. The [Wind zones](WIND.md) the node is in reach it as well, scaled by `WindInfluence`, and with `GlobalWind` so does the scene's wind with its gusts. `springs.Wind` is what the chains felt in the last frame.

**Order and time.** The chains swing after the clips and the constraints, once a frame, and before `LateUpdate`, which reads the final pose. They move in steps of 1/120 s of game time, so a pause holds them, slow motion slows them, and the same movement gives nearly the same swing at any frame rate. A frame longer than a tenth of a second counts as one. When the node moves more than `TeleportDistance` in a frame, 3 m by default, the chains start over at rest; call `Reset()` after a shorter jump. A hidden node does not simulate.

## Morph targets

A mesh with morph targets (blend shapes) changes its shape by weight: a smile, a blink, a flexed muscle. The importer keeps their names, the weights the file starts with and the weight channels of its clips. A name comes from `extras.targetNames`; a target without one is called by its number, such as `Target 3`.

```csharp
var face = App.GetMorphTargets(Node)!;   // the targets of every mesh on this node and below it
foreach (var name in face.Names) Log.Info(name);
face["smile"] = 0.8f;                    // or face[0], face.Set("smile", 0.8f)
face.Clear("smile");                     // hands it back to the clip, the expression and the component
face.Play("Surprised");                  // a saved expression, with its own blend time
face.Play("Angry", blend: 0.4f, weight: 0.7f);
face.Stop(0.3f);
```

A name reaches every mesh below the node that has it, so the head, the lashes and the teeth of a character move together. A weight usually goes from 0 to 1; less and more are allowed.

**The component.** **Morph targets** keeps the weights a scene starts with and its named expressions. A script changes them through `Node.Components` or `face.Settings`, and `SaveExpression("Smirk", 0.3f)` keeps the weights of the moment as an expression. Setting `MorphTargets` to null removes the component.

**What wins.** Each step replaces what the ones before it give a target:

1. the weight in the model file,
2. the component, the nearest one above the mesh first, or the timeline that keys it,
3. the clips and layers of the Animator,
4. the expression, by its share while it blends,
5. what a script set.

**Clips and layers.** A clip that keys a mesh's weights holds all targets of that mesh, as glTF stores them. Crossfades and blend spaces mix the weights, and an additive layer adds them. The mask of a layer picks a mesh by the name of its node. While such a clip plays or previews, the component's weights for that mesh do not show.

**Blinking and speech.** Two small helpers set weights for you. Call `Update` in every frame.

```csharp
_blink = new EyeBlink(face) { MinPause = 2, MaxPause = 6 };   // finds the blink targets by their usual names
_mouth = new Visemes(face, ["aa", "ih", "ou", "ee", "oh"]);

_blink.Update(time.Delta);
_mouth.Open = loudness;       // 0 to 1
_mouth.Shape = 1.5f;          // halfway from "ih" to "ou"; or _mouth.Show("oh", 0.8f)
_mouth.Update(time.Delta);
```

`EyeBlink.Blink()` closes the eyes at once, and a `seed` repeats the same pauses. `Stop()` on either gives its targets back. The helpers do not read sound: give `Visemes` the value your lip-sync data or loudness meter gives you.

**On the timeline.** `Scene.Timeline.MorphTracks` keys the weights of a node beside the transform tracks. Weights go in a line from key to key, and a target that a key does not name counts as 0 there.

**Making targets in code.** `MeshData.AddMorphTarget("bulge", vertex => ...)` adds a target to a finished mesh and works out its normals. A mesh whose number of vertices changes loses its targets.

**Cost and limits.** A mesh blends at most 32 targets at a time (`MorphTargets.MaxActive`), however many it has. With more weights above 0, the 32 that move the mesh furthest draw and the others show nothing until they are among them. A mesh whose weights are all 0 costs what it costs without targets. On the desktop the skinning compute pass adds the targets before the joints turn the vertices, so shadows, motion vectors, ray-traced effects and picking see the morphed shape. In the browser the CPU adds them, only when a weight changes, and the vertex shader skins the result. Baked lighting uses the shape without weights.

## Characters that are far away or not seen

An animator whose model no camera sees leaves its bones alone. Its time, fades, events and root motion go on, and the pose is right again in the frame that shows it. A shadow or a reflection in the picture counts as seen, and so do cameras that render to a texture.

`Culling` chooses per animator what happens out of sight:

| Value | Out of sight |
|---|---|
| `Automatic` | as `Pose`, but as `Always` when something other than a mesh hangs from a bone, such as a light, a collider or a script |
| `Always` | poses as if it were seen |
| `Pose` | leaves the bones; time, events and root motion go on |
| `Completely` | stops the clips too, with no events and no root motion |

At a distance a character can take fewer poses:

```csharp
var animator = App.GetAnimator(Node)!;
animator.UpdateRates = [new(20, 20), new(60, 8)]; // from 20 m 20 poses a second, from 60 m 8
animator.HoldPose = false;                        // blend between them; true holds each one
```

Blended poses show the movement one interval late. Constraints and spring bones run with the poses. When a model comes back into view its springs first swing for half a second unseen, which settles all but very loose chains. The distance is measured as the picture shows it: a narrow lens brings the character closer, and the tier's `lodBias` moves every distance.

The `animationPoses` of a [quality tier](QUALITY.md) limits how many characters of a scene take a new pose in one frame. When more are due, those that wait longest for their size in the picture go first.

`UpdateState`, `ViewDistance`, `Visible` and `PoseIsCurrent` tell what an animator did in the last frame, and `Scene.Animation` counts them: `Posed`, `Reduced`, `Culled`, `Stopped`. `Scene.Animation.Enabled = false` poses everyone every frame. Before a script reads the bones of a character that may be out of sight, call `animator.RefreshPose()`. A script on the character's node finds them right in `OnAnimationEvent` without that.

`Bounds` is the box around the skinned meshes in the pose they show. `MotionBounds` is a ball that holds every pose of the clips now playing. Culling tests the ball, because it stays right while the bones rest. [Performance](PERFORMANCE.md#animated-characters) has measurements with 500 characters, and [Hitboxes](HITBOXES.md) tell which bone a shot hits. A [Ragdoll](RAGDOLLS.md) takes the bones over from the clips when the character falls or flinches, after the constraints and before the spring bones.

## In the editor

The Animator card has the clip or blend space to start with, the starting parameters, blend spaces, layers with their masks, constraints, and root motion. Without a blend space or layers the preview shows the chosen clip; otherwise pick one in **Preview** to scrub it. **Events of** the clip adds a marker at the preview time. In Play the card shows what is playing, with sliders for the parameters and the weights of layers and constraints; they change only the running scene.

**When not seen**, **Update rates** and **Hold between poses** set what the character does out of sight and far away. They work in Play; the preview always takes every pose.

**Constraints** adds one on the bones that its usual names suggest (hand, head, foot). Pick bones by name and targets among the scene's nodes. The preview applies them to the skin as you move a target or edit a value, with feet on the authored colliders and the terrain; bone nodes, and what is parented to them, move only in Play.

**Object → Add component → Spring bones** has the chains and colliders. **Add chain** proposes a pattern when bones are called hair, tail, cape and the like, and **Add body colliders** makes spheres and capsules for the head, torso, arms and legs that it knows by name. With the node selected, the viewport draws the chains with their radius and the colliders. The preview swings an Animator's skin as you scrub, play the clip or move the node; chains of plain nodes swing only in Play.

**Edit → Face…**, or the button on the Morph targets card, opens the Face panel for the selected object. It lists the targets of its meshes with a slider each and a search field. Right-click a slider to reset it, or use **Reset all**. **Save these weights** keeps them under a name with a blend time; click a saved expression to load it into the sliders, and save again under the same name to change it. **Key at** puts the weights on the scene's timeline at the time chosen in the Scene inspector, which also lists the face's keys. Every step can be undone. The clips of a model file stay as they are.

From the command line, `face_targets` lists targets and expressions, `face_set` gives weights, `face_expression_save` keeps an expression and `face_key` adds a key.

From the command line, `component_set` takes `blendSpaces`, `blendSpace`, `parameters`, `layers`, `constraints`, `rootMotion`, `rootBone`, `culling`, `updateRates` and `holdPose`, or `springBones` with its `chains` and `colliders`, `asset_animation_events` replaces a clip's events, and `asset_model_inspect` lists clips, events and bones.

The **animation** Sandbox scene has a mannequin that uses all of this: **T** changes its pace and **G** makes it wave. Another one walks over blocks with constraints: **F** fades its foot placement, **K** makes an arm point at the lantern its head follows, and **C** looks closer. A third runs up and down the path with a cape and a ponytail on spring bones: **B** blows a wind at them, **J** jumps back with a `Reset`, and **C** again looks closer at it. A third **C** turns to a crowd whose colours show who takes fewer poses, **O** switches that off, and a click on the character in front names the bone it hits. The last view shows two heads with morph targets: a script takes one through expressions while it blinks and talks, and the other moves by its clip and a layer.
