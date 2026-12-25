# Sprite rigs

A sprite rig is a character made of several images that share a skeleton of 2D bones. Its images bend with meshes, its clips turn the bones and swap the images, and it draws, sorts and is lit like a sprite. For frame-by-frame animation, see [Sprites](SPRITES.md#animate-a-sprite).

## Put a character in a scene

A rig is a `.rig2d` asset. In **Assets**, select it and press **Add to scene**: the node gets a **Sprite rig** component, a child node for each bone and an **Animator** that plays the first clip. From a script:

```csharp
var hero = Scene.NewSpriteRig("Hero", new() { Rig = "Hero/hero.rig2d", SortingLayer = "Default" });
App.Spawn(hero);
```

`Scene.CreateSpriteRig(name, position, settings)` adds it in one call to a scene that is not running yet. Remove the node to remove the character.

| Setting | Effect |
| --- | --- |
| `Rig` | The `.rig2d` file |
| `Texture` | Another image with the same regions, for a second look of the same rig. Empty uses the rig's |
| `Tint`, `Emission`, `Blend`, `Lit`, `NormalStrength` | As on a [Sprite](SPRITES.md) |
| `SortingLayer`, `OrderInLayer` | Where the whole character sorts among the sprites. Its parts stay together |
| `Parts` | What single parts show, their order and tint, over what the rig and its clips say |

## Change parts from a script

```csharp
public override void Update(Time time)
{
    var rig = App.GetSpriteRig(Node)!;
    if (App.Input.Action("Equip").Pressed) rig.SetSprite("Hat", "crown");      // a sprite of the part or a region of the image
    if (App.Input.Action("Calm").Pressed) rig.ResetPart("Face");               // the clip decides again
    rig.SetTint("Hat", _hurt ? new(1, 0.4f, 0.4f, 1) : Vector4.One);
}
```

| Member of `SpriteRig` | Effect |
| --- | --- |
| `GetSprite`, `SetSprite` | What a part shows. `null` shows nothing |
| `GetOrder`, `SetOrder` | The order of a part among the parts. Higher is in front |
| `SetTint`, `ResetPart` | Colours a part; gives a part back to the rig and its clips |
| `FindBone(name)` | The node of a bone. Give it children, such as a lamp or a weapon, and they follow it |
| `Parts`, `Settings` | The names of the parts, and the component |
| `Rig`, `Texture`, `NormalMap`, `EmissionMap` | A rig and images made in code, in place of the assets. Another `Rig` puts the bones at its rest and starts the Animator over with its clips, so get it again with `App.GetAnimator` |
| `CreateBones()` | Adds the bone nodes that are missing |
| `ResetBones()` | Puts the bones where the rig has them at rest |

What a script sets on a part wins over the clip until `ResetPart`. The [Recorder](REWIND.md) does not record these changes; it records the clips.

## Clips

The Animator plays the clips of a rig like those of a model: crossfades, layers with masks, blend spaces, [animator controllers](ANIMATOR_CONTROLLER.md) and [events](ANIMATION.md#events) work the same. Leave the Animator's **Model** empty and it takes the rig of its node. The rotation, position and scale of bones blend. Sprites and orders change at once: while two clips blend, the one with more weight decides.

```csharp
App.GetAnimator(hero)!.Play("Cheer", 0.2f);
```

A part can also show the frames of a flipbook, because a clip can change its sprite as often as it needs. A node with a [Sprite animator](SPRITES.md#animate-a-sprite) can be a child of a bone.

## Inverse kinematics

The [constraints](ANIMATION.md#constraints) of the Animator work on the bones of a rig and keep it in its plane:

- `TwoBoneIk` bends an arm or a leg to a target. `Bend` says which side the elbow goes to when the clip leaves the limb straight.
- `ChainIk` bends a tail, a scarf or a tentacle, of 1 to 64 bones, so that its tip reaches a target. It works on models too.
- `LookAtConstraint` turns a bone to a target.

Foot placement is only for models.

```csharp
App.GetAnimator(hero)!.AddConstraint(new TwoBoneIk("Reach", "HandL") { Target = lamp });
```

## Light and shadow

With `Lit`, a rig takes [2D lights](LIGHTS2D.md) and its normal map turns with the bones. A **Shadow caster 2D** on its node with the shape `Sprite` follows the bent outline.

## Make a rig in the editor

Select an image that is [cut into regions](SPRITES.md#cut-an-image-into-regions), one for each piece of the character, and press **Make a sprite rig**. The **Rig editor** opens with one bone and a part for each region. **New asset → Sprite rig** starts an empty one, and **Edit → Rig editor…** opens the window. It saves by itself and has its own undo.

- **Bones.** Turn on **Draw new bones** and drag over the picture: each bone hangs from the selected one. Drag an end or the middle of a bone to move it. With **Keep images in place** the images stay; without it they go along. Drag the image of the selected part to place it. Below are the names, parents, exact values and the parts with their bone, image and order. Characters that are in a scene already keep the places of their bones, because the scene may pose them: press **Bones to rest** in the inspector of their Sprite rig.
- **Mesh.** Select a part and press **Generate mesh**. **Spacing** is the distance between vertices and **Bends with** names the bones. Left alone, a part bends with its bone and those below it, up to the bones that carry other parts. A part that shows nothing at rest asks which image to edit. Drag a vertex, double-click to add one, press **Delete** to remove it.
- **Weights.** The colours show how much the selected bone moves each vertex. Paint with **Add**, **Subtract** or **Smooth**. **Automatic weights** shares the vertices by distance, and **Falloff** is how wide the change from one bone to the next is. The picture shows the pose of **Animate**, so go there and bend the elbow first.
- **Animate.** Choose or add a clip, move the time on the dopesheet and drag a bone: its line turns it and its start moves it. **Key what moves** keys it at once. Without it, **Key the pose** keys all the bones you moved in one undo step, with their scale where you changed it, and **Esc** during a drag puts back only that bone. Drag keys to move them, **Ctrl** to select several or to place them between frames, **Delete** to remove them. The panel on the side keys the image and the order of the selected part and adds events.

In every mode the wheel zooms and the right or middle button moves the view.

## File format

A `.rig2d` file is JSON, so a script or another tool can write one. Lengths are in world units, angles in degrees counterclockwise and mesh points in pixels from the lower left corner of the region, with Y up.

```json
{
  "texture": "hero.png",
  "normalMap": "hero_n.png",
  "pixelsPerUnit": 100,
  "bones": [
    { "name": "Upper", "position": [0, 1], "rotation": -90, "length": 0.4 },
    { "name": "Lower", "parent": "Upper", "position": [0.4, 0], "length": 0.4 }
  ],
  "parts": [
    {
      "name": "Arm", "bone": "Upper", "sprite": "arm", "order": 2,
      "sprites": [
        {
          "region": "arm", "position": [0.4, 0], "rotation": 90,
          "mesh": {
            "vertices": [[0, 0], [20, 0], [0, 80], [20, 80]],
            "triangles": [0, 1, 2, 2, 1, 3],
            "weights": [{ "bone": "Upper", "values": [0, 0, 1, 1] }, { "bone": "Lower", "values": [1, 1, 0, 0] }]
          }
        }
      ]
    }
  ],
  "clips": [
    {
      "name": "Wave", "loop": true, "duration": 1,
      "bones": [{ "bone": "Lower", "ease": "Smooth", "rotation": [{ "time": 0, "angle": 0 }, { "time": 0.5, "angle": 60 }, { "time": 1, "angle": 0 }] }],
      "parts": [{ "part": "Arm", "sprites": [{ "time": 0, "sprite": "arm" }], "order": [{ "time": 0, "order": 5 }] }],
      "events": [{ "name": "Waved", "time": 0.5 }]
    }
  ]
}
```

| Object | Fields |
| --- | --- |
| Rig | `texture`, `normalMap` and `emissionMap`, relative to Assets, and `pixelsPerUnit`. 1 to 256 `bones`, up to 256 `parts`, from back to front, and `clips` |
| Bone | `name`, `parent`, and its `position`, `rotation` and `scale` in the space of the parent. It points along its own +X for `length`, which only the editor and the automatic weights use |
| Part | `name`, the `bone` it hangs from, the `sprite` it shows at rest and its `order`. Without an order it is its place in the list |
| Sprite of a part | `region` of the texture, a `name` when it differs from the region, and where the pivot of the region is on the bone: `position`, `rotation`, `scale`. A region that is not in the list shows on the bone without an offset |
| Mesh | Up to 4,096 `vertices`, `triangles` of three vertex numbers, and `weights` with a value per vertex for each bone. A vertex uses its four largest, scaled to add up to 1; one without any follows the bone of the part. Without a mesh the image is a stiff rectangle |
| Clip | `loop`, `duration` (at least the last key), tracks for `bones` and `parts`, and `events` |
| Track of a bone | `ease` (`Linear`, `Step` or `Smooth`) and keys for `rotation` (`time`, `angle`), `position` and `scale` (`time`, `x`, `y`). A value takes the place of the bone's own. A step of more than half a turn goes the long way round |
| Track of a part | Keys for `sprites` (`time`, `sprite`; null shows nothing) and `order` (`time`, `order`) |

A rig with an unknown or repeated name does not load, and the message says which. [Problems](EDITOR.md#find-and-fix-problems) lists the missing images and regions.

## Make a rig in code

`SpriteRigAsset` is the same data as C# records. `RigMeshes` makes the meshes: `FromTexture` traces the visible pixels, `FromOutline` fills an outline with or without holes, and `Rectangle` makes a grid.

```csharp
var rig = SpriteRigAsset.Parse(json);                               // or new SpriteRigAsset { Bones = […], Parts = […], Clips = […] }
rig = rig.WithMesh("Arm", RigMeshes.FromTexture(atlas, "arm", spacing: 10)).AutoWeights("Arm", atlas.Sprites);
var node = Scene.NewSpriteRig("Hero", new(), rig, atlas);
App.Spawn(node);
```

A rig does not change after it is made. To change one, make another with `with` and assign it to `App.GetSpriteRig(node)!.Rig`.

## Tools

| CLI and MCP | Use |
| --- | --- |
| `sprite_rig_read`, `sprite_rig_set` | Read a rig, and create or change one |
| `sprite_rig_bone`, `sprite_rig_part` | Add, move, rename or remove a bone or a part |
| `sprite_rig_mesh` | Generate a mesh, change its vertices, share out or paint its weights |
| `sprite_rig_key` | Set, move or remove the keys of a clip |
| `sprite_rig_create`, `sprite_rig_bones` | Put a rig in a scene, and add the bones its node lacks. `rest: true` also puts the others at the rest pose |

```powershell
& $editor call $project sprite_rig_set '{"asset":"hero.rig2d","settings":{"texture":"hero.png"}}'
& $editor call $project sprite_rig_bone '{"asset":"hero.rig2d","action":"Add","bone":"Arm","parent":"Root","head":[0.2,1],"tip":[0.6,1]}'
& $editor call $project sprite_rig_key '{"asset":"hero.rig2d","clip":"Wave","time":0.5,"bone":"Arm","rotation":60}'
```

## Cost

The GPU bends the vertices. Rigs that share the images, `Blend` and `Lit` draw in one call when no other sprite sorts between them: the crowd of the Sandbox station, 200 rigs, takes two calls together with the rest of the picture. `RenderStats.Sprites` counts a rig as one. The CPU places the bones and builds the vertices of the visible rigs every frame.

## In the browser

The rig, its clips, the constraints and the script API run the same code, and the vertex shader bends the same vertices. In `samples/Web`, **4** adds a rig made in code.

## Example

The Sandbox `2d` scene has a character drawn in code (`samples/Sandbox/Scenes/PuppetStation.cs`). It breathes, blinks and waves, one arm follows a firefly and the scarf follows the breeze. **1** opens the station, **2** swaps the hat, **3** the face, **4** the clip, **5** turns the reaching arm on and off and **6** adds 200 characters.
