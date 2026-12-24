# Hitboxes

Which part of a character a shot hits: the head, a hand, a boot. The **Hitboxes** component hangs capsules, spheres and boxes on the bones of an animated model. `App.Hitboxes` casts rays and shapes at them and says which bone was hit, what the hitbox is called and its damage group.

Hitboxes only answer questions. They push nothing and never enter the physics simulation, so they cost nothing until a script asks.

## Make them

```csharp
App.Hitboxes.Fit(Node); // one per limb, sized from the skin; Node has the Animator

App.Hitboxes.Set(Node, App.Hitboxes.Get(Node, "Head")! with { Radius = 0.14f });
App.Hitboxes.Set(Node, new() { Name = "Tank", Bone = "Spine", Shape = HitboxShape.Box, BoxSize = new(0.3f, 0.5f, 0.2f), Offset = new(0, 0.1f, -0.2f), Group = "Weak spot" });
App.Hitboxes.Remove(Node, "Tank");
```

`Fit` measures the vertices that follow each bone. It leaves fingers and other small bones to the bone above them, and gives out the groups `Head`, `Body`, `Arms` and `Legs` by the bones' names. A group is any text, so change it to what your damage rules need. `Set` replaces the hitbox of the same name or adds one.

The same data is in `Node.Components.Hitboxes`. Assign it to replace everything, or null to remove the component. `Enabled` on a hitbox takes a lost limb out of the queries, and `Enabled` on the component takes out the character.

`Offset` and `OffsetRotation` place the shape from its bone, in metres of the model. The scale of the node carries over.

## Shoot

```csharp
if (App.Hitboxes.Raycast(muzzle, direction, 100, out var hit))
{
    var damage = hit.Group switch { "Head" => 100, "Body" => 40, _ => 20 };
    Log.Info($"{hit.Node.Name} hit on the {hit.Bone} at {hit.Distance:0.0} m");
}
```

| Query | What it finds |
|---|---|
| `Raycast`, `SphereCast`, `CapsuleCast`, `BoxCast` | the nearest hitbox on the way |
| the same with `All` | every hitbox on the way, nearest first |
| `OverlapSphere`, `OverlapCapsule`, `OverlapBox` | every hitbox touched, such as by an explosion |

A `HitboxHit` has the `Node` with the component, the `Bone`, the `Name`, the `Group`, `Point`, `Normal`, `Distance` and `BoneNode`, to which a script can attach an arrow. A `HitboxFilter` picks layers and one group, and `Ignore` leaves out the shooter with all it carries.

Walls belong to physics, so ask both and take the nearer:

```csharp
var range = App.Physics.Raycast(muzzle, direction, 100, out var wall) ? wall.Distance : 100;
if (App.Hitboxes.Raycast(muzzle, direction, range, out var hit, new HitboxFilter { Ignore = Node })) Damage(hit);
```

A character controller or a body around the character is a wall too: give it a layer that the physics ray leaves out.

A character with a [Ragdoll](RAGDOLLS.md#hits) flinches where it was hit: `App.GetCharacterRagdoll(hit.Node)?.Hit(hit, direction * 12)`.

## When the bones are right

A query sees the bones where they are at that moment. In `Update` the clips have moved for this frame, but constraints and spring bones have not. Shoot in `LateUpdate` to hit exactly what the frame shows.

A character that nobody sees has bones from an earlier moment. A query brings each one it may hit up to date first, so shots at characters off screen are right. `RefreshCulled = false` in the filter skips that. A character with a lower [update rate](ANIMATION.md#characters-that-are-far-away-or-not-seen) is hit where the picture shows it, which can be a few frames behind its clips. `App.Hitboxes.Refresh(node)` or `Animator.RefreshPose()` poses either of them for the current moment.

`App.Hitboxes.Draw()` draws the hitboxes for one frame, coloured by group.

## In the editor

**Object → Add component → Hitboxes** goes on the node of the Animator. **Make from the skeleton** makes them all; **Fit to the bone's skin** on one hitbox sizes only that one. **Hitbox gizmo** shows handles in the scene view that size, move and turn the **Edited hitbox**. The shapes follow the pose of the preview.

From the command line, `hitbox_fit` takes `scene`, `nodeId` and an optional `name`, and `component_set` takes `hitboxes`.

Clicking in the scene view picks a skinned model by its triangles in the pose it shows, with or without hitboxes. `Scene.Raycast` does the same from a script.

## In the browser

`App.Hitboxes` is the same code in the web player, with the same results.

The **animation** Sandbox scene has a target to shoot at: press **C** three times, click on it, and press **I** to see its hitboxes.
