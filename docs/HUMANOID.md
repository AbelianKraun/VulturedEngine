# Humanoid characters and shared clips

A clip made for one person plays on another, whatever the names, the proportions and the resting pose of their bones. Put your walks and runs in one model, and every character of the game can use them.

```
Models/Walks.glb#Walk
```

That name, a model and one of its clips, works wherever an [Animator](ANIMATION.md) names a clip: on the Animator itself, in a layer, in a blend space, in an [animator controller](ANIMATOR_CONTROLLER.md), in a cutscene, in the **Play animation** part of a state machine or behaviour tree graph and in `Animator.Play`. All the clips of the project's humanoid models together are its animation library.

## Which models are humanoid

A model is humanoid when its bones can be told from their names and their hierarchy. Mixamo, Unreal, 3ds Max Biped, Blender and VRM names work without any setup. It needs hips, a spine, a head, and the upper and lower half of each arm and leg. Shoulders, chest, neck, hands, feet, toes and fingers are used when both characters have them.

A model with other names, or one whose bones were told wrong, needs an **avatar**: a `.avatar` file that says which bone is which.

1. Select the model in **Assets** and press **Create avatar**. The file goes beside the model, and the import settings of the model name it.
2. Correct the bones. The ones that must be there have a red outline while they are missing.
3. Look at **Reference pose**. It should be a T-pose, with the arms straight out and the legs straight down. **Enforce T-pose** turns the bones into one, whatever pose the character was modelled in.
4. Select a character with that model in the scene and press **Show on the character**. It takes the reference pose, or plays any clip of the library by the avatar as it stands, before you save.
5. Press **Save avatar**.

Several models with the same bones can use one avatar: choose it under **Avatar** in the import settings of each.

**Problems** lists an avatar that lacks a required bone, names a bone that the model does not have, has its left and right swapped, or has a reference pose that is no T-pose. It also lists a model whose avatar does not fit it or is missing.

## How a clip is transferred

- **Rotations.** Each bone turns away from its reference pose as the bone of the source does from its own. Both characters stand in a T-pose there, so an arm that points forward on one points forward on the other. A spine with more or fewer bones shares the bend of the whole.
- **Hips.** They move by the ratio of the hip heights, so a character with short legs takes short steps. [Root motion](ANIMATION.md#root-motion) scales the same way.
- **Feet.** With **Plant feet**, the legs bend so that the ankles are where those of the source are, by the same ratio. A foot that stands still on one stands still on the other, even when thigh and shin have other proportions. Turn it off when the legs may only turn as the source does.
- **Parts.** A clip that moves the hips drives the whole body. One that does not, such as a wave, animates only the parts it did before, so it fits into a [layer](ANIMATION.md#layers).
- **Events** keep their names and times.

Bones that belong to no part of a person, such as those of a cape, do not move: use [spring bones](ANIMATION.md#spring-bones) for them. Morph targets are not transferred.

The clip is worked out for the skeleton of the character once, when the Animator starts or first plays it. From then on it is a clip like those the model came with, so it blends, loops, culls and costs per frame the same, and playing it allocates nothing. Two characters with the same model share the result. A long clip takes a few milliseconds: play it once at the start, or call `AddClip`, to have it ready.

## From a script

```csharp
public sealed class Guard : Behaviour
{
    private Animator _animator = null!;

    public override void Start()
    {
        _animator = App.GetAnimator(Node)!;
        _animator.Play("Models/Walks.glb#Walk");
        _animator.AddLayer("Arms").Play("Models/Gestures.glb#Wave", fade: 0.2f);
    }
}
```

`App.AnimationLibrary` holds the shared clips:

```csharp
foreach (var clip in App.AnimationLibrary.Clips("Models/Walks.glb")) Log.Info(clip);

App.AnimationLibrary.Register("Moves", model);         // a model made or loaded by the script: "Moves#Bow"
App.AnimationLibrary.Unregister("Moves");

var walk = App.AnimationLibrary.Get("Models/Walks.glb#Walk");
_animator.AddClip("my walk", walk);                    // under a name of your own
_animator.Play("my walk");
_animator.RemoveClip("my walk");                       // stops it where it plays
```

An avatar is a value that you change with `with` and its methods:

```csharp
var avatar = App.AnimationLibrary.LoadAvatar("Models/Guard.avatar");
_animator.Avatar = avatar.With(HumanoidBone.UpperChest, "spine_03") with { PlantFeet = false };
_animator.Avatar = null;                               // back to the one of the model

var made = HumanoidAvatar.Create(model);               // from the names of the bones, in a T-pose
IReadOnlyList<string> wrong = made.Problems(model);    // empty when nothing is
```

Setting `Avatar` makes the shared clips of that Animator again. `Play` throws an `ArgumentException` that says why when a clip cannot play: there is no such model or clip, or one of the two is no humanoid.

Without an Animator, `new HumanoidClip(source, "Walk").For(target)` returns the `AnimationClip` for another model.

## Bake a clip

Characters do not need a bake. Make one to edit the transferred clip in another program, or to ship it without its source.

In the inspector of the avatar, show the clip on a character and press **Bake for this model**. The file is a `.glb` with the skeleton and the clip, without meshes. It has the avatar of the target, so its clip is in the library too, and any program that reads glTF opens it. From a script, `HumanoidClip.Bake` returns the model and `GltfWriter.Write(model).Save(path)` writes it.

## From the command line

```
avatar_create {"model":"Models/Guard.glb","bones":{"UpperChest":"spine_03","LeftToes":null}}
avatar_read {"asset":"Models/Guard.glb"}
avatar_set {"asset":"Models/Guard.avatar","pose":"TPose","plantFeet":false}
animation_library {}
animation_bake {"clip":"Models/Walks.glb#Walk","model":"Models/Guard.glb","asset":"Models/GuardWalk.glb"}
component_set {"scene":"Main","nodeId":"…","component":"animator","settings":{"clip":"Models/Walks.glb#Walk"}}
```

`avatar_read` takes a model too, and shows the avatar it plays with. `offTPose` is how many degrees each limb is away from a T-pose.

## In builds and in the browser

A build ships the models whose clips the scenes, the animator controllers, the state machine and behaviour tree graphs and the scripts name. A name that a script puts together at runtime needs its model in `build.extraAssets`. The avatar of a model is built into it; a `.avatar` file ships by itself only when a script names it. The web player does the same as the desktop player.

## Example

In the Sandbox `animation` scene press **C** six times. A short figure and a tall one, which have no clips, walk beside the mannequin with its clips. **U** goes on to a run, a wave and a bow that was made for the tall one. **L** takes the T-pose out of the avatars, which shows what it is for: the arms of the tall one, modelled halfway down, then hang at the wrong angle. The code is in [AnimationScene.Humanoid.cs](../samples/Sandbox/Scenes/AnimationScene.Humanoid.cs), with the figures in [HumanoidFigure.cs](../samples/Sandbox/Scenes/HumanoidFigure.cs).
