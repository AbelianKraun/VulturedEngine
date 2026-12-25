# Breakable objects

A **Breakable** object breaks into pieces when something hits it hard enough: a pane, a wall, a crate. The pieces are cut ahead of time and saved as an asset. Until the first hit the object is one mesh and one body. Then the pieces near the hit come off as bodies of their own, and the rest stays together for as long as it hangs together.

## Cut a mesh

Select an object with a **Mesh Renderer** and choose **Object → Add component → Breakable** (Physics group). Set the numbers under **Fracture** and press **Fracture mesh**:

| Setting | Meaning |
| --- | --- |
| **Piece count** | 2 to 512 Voronoi cells. A cell that falls into separate parts gives more pieces |
| **Chunks** | Groups of pieces that break off together, for masonry. 0 leaves every piece on its own |
| **Seed** | Another number cuts other pieces. The same one always cuts the same |
| **Inside texture per metre** | How often a texture repeats on the new faces inside |

The pieces go to a `.fracture` file beside the model, such as `Models/wall_mesh0.fracture`, or to `Assets/Fractures` for a built-in shape. Objects with the same mesh and scale can share it. The pieces are cut for the scale the object has, so scale it first; after a change the button lights up to cut again.

The mesh must be closed and have a thickness: a flat plane has nothing to break. With open edges the pieces are cut all the same, but some may miss a face, and the inspector says so.

## Set how it breaks

| Field | Meaning |
| --- | --- |
| **Strength** (N·s) | The impulse that tears off the piece it hits. A 5 kg ball that stops from 10 m/s gives 50 |
| **Chunk strength** | How much longer the bonds inside a chunk hold than those between chunks |
| **Radius** | The distance around a hit over which it fades to nothing |
| **Damage threshold** | The share of the strength from which a hit leaves damage. Hits above it add up until something breaks; weaker ones do nothing. What lies on it does no damage, however heavy it is |
| **Anchored sides** | Pieces on these sides stay, with everything that still hangs on them. The rest falls |
| **Density** | Of the pieces. The pieces of a dynamic body share its mass instead |
| **Surface type** | What the pieces are made of, when it is not that of the body |
| **Debris lifetime**, **Debris fade** | Seconds until pieces that came off shrink away. A lifetime of 0 keeps them |
| **Inside material** | For the new faces. Without one they look like the outside |

Anchors count while the simulation does not move the object: with a static or kinematic body, or none. A dynamic object goes on as its largest part when that is more than half of it, and falls apart completely otherwise.

**Show pieces** draws the pieces in the scene view, and **Exploded view** moves them apart. With the **Anchor brush** drag over pieces to anchor them one by one; start on an anchored one to let them go. Outlines show what is anchored. A cut that gives other pieces clears these anchors, because their numbers mean other pieces then. Anchored sides stay.

**Scene → Debris → Bodies at once** (`Scene.DebrisBudget`, 200 by default) limits what lies around. Beyond it the oldest pieces fade first.

Give the [surface type](SURFACES.md) **Breaks** sounds and a **Break prefab**, such as dust, and they play at every break.

## From a script

```csharp
public sealed class Window : Behaviour
{
    public override void Update(Time time)
    {
        if (!Input.Keyboards[0].IsKeyPressed(Key.B)) return;
        // 40 N·s into the pane, 1.5 m above its foot.
        App.GetBreakable(Node)!.Hit(Node.WorldMatrix.Translation + new Vector3(0, 1.5f, 0), new(0, 0, -40));
    }

    public override void OnBreak(BreakEvent broken) =>
        Log.Info($"{broken.Pieces.Count} pieces off, hit at {broken.Point} with {broken.Impulse.Length()} N·s by {broken.By?.Name}");
}
```

| `App.GetBreakable(node)` | |
| --- | --- |
| `Hit(point, impulse, radius, by)` | Loads the bonds as a body would, with damage |
| `Break(point, radius, impulse)` | Cuts every piece in a sphere free, however strong |
| `Shatter(impulse)` | Cuts all pieces apart; those with an anchor stay in place |
| `Repair()` | Makes it whole and removes its debris |
| `IsBroken`, `Attached`, `PieceCount`, `Damage` | What is left, and how far the weakest bond is, from 0 to 1 |
| `SetAnchored(piece, on)`, `IsAnchored(piece)` | Anchors by number |
| `Settings`, `Fracture` | The component, and the pieces |
| `Broken` | The event that `OnBreak` gets |

`Hit`, `Break` and `Shatter` return how many pieces came off. `BreakEvent` has the point, the impulse, the numbers of the pieces, the nodes of the debris, who hit it, and in `From` the debris when that broke again.

`App.Breakables.Fracture(node, settings)` cuts the mesh of a node at run time and gives it the component. It takes from a few milliseconds to about a second, so do it while the scene loads. `FractureData.Create(mesh, settings)` cuts without a node, also on another thread, and `App.Breakables.Register(name, data)` names the result for `BreakableSettings.Fracture`. `App.Breakables.Broken` tells about every object of the scene, `Debris` lists the nodes that came off and `ClearDebris()` removes them.

## What breaks it

- **Bodies** that hit it. They lose only what breaking took, so a ball flies on through a pane.
- **Explosions** from `App.Explode` and `App.Physics.Explode`. They break first, then push the pieces.
- **Scripts.**

Force zones push the pieces and never break the object. Parts of one object do not break each other.

Pieces come off with the velocity that their place in the object had. With `Hit`, what the breaking did not take pushes them on, up to 30 m/s.

## Saves and prefabs

A [saved game](SAVES.md) keeps which pieces are gone, the damage, and where the debris lies, for nodes with a **Saveable** component; its **Breakage** switch turns that off. After another fracture of the mesh the object is whole again, because the numbers mean other pieces. An instance from a prefab pool always comes back whole.

## From the command line

```powershell
& $editor call $project mesh_fracture '{"scene":"Main","nodeId":"…","pieces":60,"chunks":12,"seed":3}'
& $editor call $project component_set '{"scene":"Main","nodeId":"…","component":"breakable","settings":{"strength":80,"anchorSides":"Bottom, Left"}}'
```

`fracture_info` lists the pieces of a file with their middle, volume, chunk and neighbours, to choose `anchors` by number. `debris_budget_set` sets the budget.

## On the web

The browser draws the same pieces, and `Hit`, `Break`, `Shatter`, `Repair`, `App.Explode`, the events, sounds, prefabs and saves work. It simulates no 3D bodies, so two things differ:

- Nothing breaks an object by running into it. Call `Hit` where the game decides that something struck.
- The pieces fall, bounce, slide and come to rest on the colliders of the scene, but pass through each other and through what is left of their object. No other body or character pushes them.

A broken object stops characters, ray casts and overlaps only where pieces are left.

## Limits

- A skinned mesh breaks in its rest pose. Hide the character and spawn a breakable copy instead.
- Every piece is a convex hull for the physics, so a hollow in a piece is filled there. More pieces follow the shape better.
- Every piece that shows costs one draw, or two where its inside is open. Use fewer pieces for objects that break often.

The Sandbox `physics` scene has a pane, a wall and a crate: press **R**, then **7** to throw another ball, **8** for an explosion, **9** to shatter the crate and **0** to repair them (`BreakingYard` in `samples/Sandbox/Scenes/PhysicsScene.Breakables.cs`).
