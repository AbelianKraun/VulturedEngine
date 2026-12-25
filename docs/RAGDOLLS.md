# Ragdolls

A character that a hard hit knocks over, that lies where it fell, gets up again, and flinches when a light hit lands. The **Ragdoll** component puts bodies on the bones of an animated model and joints between them. `App.GetCharacterRagdoll(node)` lets the character fall and gets it up.

It works with any skinned model that has an Animator. **Humanoid ragdoll** is another component: it draws a mannequin of its own and never stands up.

## Make one

An empty component is enough: the scene then makes the ragdoll from the model as it starts. To tune it, make a `.ragdoll` asset with the wizard.

1. Select the node of the Animator and choose **Object → Add component → Ragdoll**.
2. Open **Create a ragdoll**. It lists the parts of a body with the bone found for each.
3. Correct a bone that is wrong. **No body** leaves a part out, such as the hands of a character seen from afar.
4. Press **Create ragdoll**. The file goes beside the model.

The bones are found by their names and by what carries what. Names from Mixamo, Unreal, Blender, 3ds Max Biped and VRM are known, and so are others that say the part in English. A model without such names, such as a snake, gets a body for each larger bone.

| What | How the wizard decides |
|---|---|
| **Bodies** | Sized to the vertices that follow the bone most. Arms, legs, neck and head get capsules; the pelvis, spine, chest and feet get boxes. Fingers and other small bones belong to the bone above them |
| **Joints** | Knees and elbows bend one way only. Shoulders and hips swing in a cone that points ahead and down. The spine, neck, hands and feet give a little to every side |
| **Masses** | From the volume of each body, at 985 kg/m³. **Total mass** sets the sum instead. No bone gets less than about 1 % of the whole, because joints between very unequal bodies shake |
| **Collisions** | Limbs collide with each other, except those a joint connects and those that already touch at rest |

Two characters with the same model can use the same file.

## Tune it

Below the wizard, **Edited body** picks a bone. Its fields change the shape, the mass and the reach of its joint. **Ragdoll gizmo** shows handles in the scene view that size, move and turn the body; a click on another body picks that one.

At the joint of the edited body the gizmo draws the orange cone of the swing, the blue arc of the twist, and in white where the bone is now. For a knee or an elbow the blue arc is the way it bends. **Middle** turns the cone and the arc away from the pose at rest.

Nothing reaches the file before **Save ragdoll**. Your changes stay while you select other objects, and the editor asks about them before it closes. The same fields appear when you select the `.ragdoll` file in **Assets**.

| Setting of the component | What it does |
|---|---|
| **Follow animation** | Bodies move with the clips, so moving things hit the limbs. Without it they exist only while the character reacts or lies |
| **Knockdown impulse**, **Reaction impulse** | How hard a moving body has to hit, in N·s, to knock the character over or make it flinch. 0 never does |
| **Reaction time**, **Reaction strength** | How long a flinch lasts and how hard the limbs pull back |
| **Joint friction** | 0 falls like a rag, 10 like a tin soldier |
| **Get up after** | Seconds the character lies still before it gets up by itself. 0 waits for a script |
| **Get up time** | Seconds from the lying pose to the animation |
| **Get up from the back**, **Get up from the front** | Clips that start on the ground. They play once, then the base layer goes back to what it played |

The masses and sizes are for the model at scale 1. A character twice as large weighs eight times as much and needs harder hits.

## From a script

```csharp
var ragdoll = App.GetCharacterRagdoll(Node)!;

ragdoll.Fall();                                       // with the speed the animation had
ragdoll.Fall(new Vector3(0, 40, -200), "Chest");      // and a push, in N·s

if (ragdoll.IsSettled) ragdoll.GetUp();               // moves Node to where the character lies

ragdoll.Struck += hit => Log.Info($"{hit.By?.Name} hit the {hit.Bone}, fell: {hit.Fell}");
ragdoll.StateChanged += before => _walks = ragdoll.State == RagdollState.Animated;
```

`State` is `Animated`, `Reacting`, `Ragdoll` or `GettingUp`. `Position`, `IsFaceUp` and `GetBody(bone)` tell how the character lies, `BoneOf(body)` names the bone that a physics ray found, and `Reset()` gives it back to the animation at once.

While the character lies, its node stays where it fell over. The clips stand still, with their events and root motion. A [character controller](ENGINE.md) on the node or above it takes its capsule out of the way, and `Move` does nothing until `GetUp`. Stop whatever else moves the node, such as a NavAgent.

`GetUp` sets the node on the ground under the pelvis and turns it along the body. Without clips to get up with, the pose blends straight into the animation, which looks best when it is quick.

### Hits

`Hit` makes part of the character swing with a blow and come back to the animation, which goes on underneath. A [hitbox query](HITBOXES.md) says which bone it was:

```csharp
if (App.Hitboxes.Raycast(muzzle, direction, 100, out var hit) && App.GetCharacterRagdoll(hit.Node) is { } ragdoll)
    ragdoll.Hit(hit, direction * 12);
```

An arm, a leg or the head moves alone. A blow to the trunk moves everything above the pelvis. `RagdollReach.Bone` moves only the bone and what it carries, `RagdollReach.UpperBody` always the whole upper body. The pelvis and the other limbs stay with the clips.

A body that hits the character does the same without a script, and so does `App.Explode`. An explosion that knocks the character over throws it as one body of its weight.

### Make a ragdoll in the game

```csharp
App.Ragdolls.Create(node, new RagdollFitOptions { Mass = 80 }, "guard");   // wizard, name and component in one

var bones = RagdollFit.FindBones(model);
bones[RagdollPart.Chest] = "spine_02";
var profile = RagdollFit.Create(model, new() { Bones = bones });

var head = profile.Find(RagdollPart.Head)!;
App.Ragdolls.Register("guard", profile.With(head with { Mass = 6, Joint = head.Joint! with { SwingY = 15 } }));
```

`Ragdoll.Draw()` on a character draws its bodies and joints for one frame.

## Cost

Bodies that follow the animation are kinematic and cheap, but the character needs its pose in every frame. With **Culling** set to **Automatic** it therefore takes poses while nobody looks. For a crowd turn **Follow animation** off: such a character is [culled](ANIMATION.md#characters-that-are-far-away-or-not-seen) as any other, `Hit` and `Fall` still work, and only bodies and explosions no longer do anything to it by themselves.

While a character flinches, falls or gets up, it is posed in every frame whoever looks. Once it lies still, it is culled again.

## Saves and pools

The [Saveable](SAVES.md) component keeps how a character lies, bone by bone with its speed. One that was flinching or getting up comes back animated. A [pooled](EDITOR.md) instance comes back on its feet.

## From the command line

`ragdoll_bones` shows what the wizard finds in a model. `ragdoll_create` makes the asset and the component; `bones` corrects single parts. `ragdoll_read` and `ragdoll_set` read and change an asset. `component_set` takes `characterRagdoll`.

```
ragdoll_create {"scene":"Main","nodeId":"…","mass":80,"bones":{"Chest":"spine_02","LeftHand":null}}
ragdoll_set {"asset":"Guard.ragdoll","bone":"head","body":{"mass":6},"joint":{"swingY":15}}
```

## In the browser

The web player has no rigid bodies, so characters stay animated: `Fall`, `Hit` and `GetUp` return false, `Available` is false, `State` stays `Animated`, and no body or explosion moves them. Everything that is only data works, with the same results: `RagdollFit`, `App.Ragdolls`, the `.ragdoll` assets, `Profile`, `IsFaceUp` and `Draw`. Check `Available` to play a clip in place of the fall. The build report names each character this concerns.

## Example

The Sandbox `physics` scene has a training ground: press **Enter**, then **7** to throw the balls again, **8** to punch, **9** to let the first mannequin fall or get it up, and **0** to see the bodies (`KnockdownScript` in `samples/Sandbox/Scenes/PhysicsScene.Ragdolls.cs`).
