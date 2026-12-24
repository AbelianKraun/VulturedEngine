# Compound colliders

A physics body can have several shapes: a chair is a seat, a back and four legs, a bowl is a mesh cut into convex pieces. Each shape has its own place, material, [surface type](SURFACES.md), layer, trigger flag and name, and a hit says which shape it met.

## Give a body more shapes

The **Physics body** component has one shape of its own. The **Colliders** component adds a list of them:

- on the node of the body, its shapes join the body's own;
- on a node below, they join the same body, placed by the nodes in between, until a node with a Physics body starts another one.

Set the body's **Shape** to `None` when the Colliders components bring them all. Without a body on the node or above it, Colliders do nothing.

```csharp
var chair = new Node("Chair", mesh, wood);
chair.Components = chair.Components! with
{
    Body = new() { Motion = BodyMotion.Dynamic, Shape = BodyShape.None, Density = 300 },
    Colliders = new()
    {
        Shapes =
        [
            new() { Name = "Seat", BoxSize = new(0.8f, 0.1f, 0.8f), Offset = new(0, 0.5f, 0), Surface = "Cloth.surfacetype" },
            new() { Name = "Back", BoxSize = new(0.8f, 0.8f, 0.1f), Offset = new(0, 0.95f, -0.35f) },
        ],
    },
};
App.Spawn(chair);
```

| Setting of a shape | What it does |
| --- | --- |
| `Name` | What hits and contacts call it. Without one it takes the name of its node |
| `Enabled` | A shape that is off touches nothing, is found by no query and weighs nothing |
| `Shape` | `Box`, `Sphere`, `Capsule`, `ConvexMesh`, `ConvexPieces` or, on a static body, `TriangleMesh`. The mesh shapes take the mesh the node draws |
| `BoxSize`, `Radius`, `Height`, `Offset`, `OffsetRotation` | Its size and place, in the space of its node |
| `Decomposition` | How `ConvexPieces` splits the mesh, see below |
| `IsTrigger` | Stops nothing and calls the trigger callbacks. The other shapes of the body stay solid |
| `Layer` | A collision layer of its own, or null for the body's |
| `StaticFriction`, `DynamicFriction`, `Restitution`, `Surface` | What it is made of |

A node below a body can be moved, turned and scaled. A node that is turned below one with an uneven scale skews its shape: such a shape is left out, with a warning.

**Mass.** `Mass` spreads its kilograms over the volume of the solid shapes. With `Density`, in kg/m³, the mass follows from that volume instead, and changes when shapes come, go or grow. The centre of mass and the inertia follow the shapes in both cases, unless you set `CenterOfMassOffset` or `InertiaTensor`. Where two shapes overlap, the volume counts twice.

## Change shapes while the game runs

Change the components, or the nodes and their transforms: the body follows before its next step. Or go through the body, which takes effect at once:

```csharp
PhysicsBody body = App.GetBody(chair)!;
body.FindCollider("Back")!.Enabled = false;
PhysicsCollider vase = body.AddCollider(new ColliderSettings { Name = "Vase", Shape = BodyShape.Sphere, Radius = 0.1f, Offset = new(0, 0.65f, 0) });
vase.Offset += new Vector3(0.1f, 0, 0);
vase.Destroy();
```

`PhysicsBody.Colliders` lists them all. A change of a component replaces what a script wrote to the shape it describes. `App.Physics.CreateCompound(position, rotation, dynamic)` makes a body without a node, for `AddCollider(ColliderShape, ...)`.

## Which shape was hit

| Where | What tells it |
| --- | --- |
| `Raycast`, sweeps and their `All` versions | `RaycastHit.ColliderName` and `Collider`, whose `Node` is the node that holds the shape |
| `OnCollisionEnter`, `Stay`, `Exit` | `Collision.Collider` for the other body and `OwnCollider` for this one, and the same on each `ContactPoint` |
| `OverlapSphereColliders`, `OverlapBoxColliders`, `OverlapCapsuleColliders` | Every shape. `OverlapSphere`, `OverlapBox` and `OverlapCapsule` list each body once |
| `PhysicsWorld.TriggerEntered`, `TriggerExited` | The two `PhysicsCollider`s |

`OnTriggerEnter(Node other)` and `OnTriggerExit` name only the node: they come once per pair of bodies, when the first of their shapes meet and when the last part.

## Split a mesh into convex pieces

PhysX moves only convex shapes. `ConvexMesh` wraps a mesh like foil, which closes a bowl. `ConvexPieces` cuts it into several hulls that together follow it, so a ball drops into the bowl:

```csharp
Body = new() { Motion = BodyMotion.Dynamic, Shape = BodyShape.ConvexPieces, Density = 700, Decomposition = new() { MaxHulls = 24 } }
```

| Setting | Default | What it does |
| --- | --- | --- |
| `Quality` | `Balanced` | `Fast`, `Balanced` and `Detailed` divide the longest side into 32, 64 and 128 voxels, and `Detailed` tries more cuts. Thin walls and small gaps need more |
| `MaxHulls` | 16 | The most pieces, up to 128. A simple mesh takes fewer |
| `MaxVertices` | 32 | The most vertices of one piece, up to 255 |
| `Resolution` | 0 | Voxels along the longest side, 8 to 256, in place of what the quality chooses |

The pieces count as one shape: one name, one contact, one trigger event. The mesh should be closed. An open one is taken as a shell one voxel thick.

The editor and a game run from the project keep the hulls in `Library/Assets`, and an exported build carries the hulls of every scene and prefab, so a player never splits them. A mesh that a script makes is split when its body is made: call `ConvexDecomposition.Split(mesh, settings)` on another thread first and give the hulls to `new ColliderShape.ConvexPieces(hulls)` if the wait shows. `App.RebuildMeshCollider(node)` splits the mesh again after an edit.

**Cost.** A bowl of 20,800 triangles into 16 hulls took 0.4 s with `Fast`, 0.6 s with `Balanced` and 1.1 s with `Detailed` in a Release build on a desktop CPU, and about 2.5 times that in a Debug build. The simulation pays for each hull, so use the fewest that hold.

## In the editor

**Object → Add component → Colliders** (Physics group) lists the shapes, with **Add collider**, **Duplicate** and **Remove collider**. In the inspector of either component:

- **Collider gizmo** shows handles in the scene view to move, resize and turn one shape. **Edited shape** picks which. Shapes that are off are drawn faint.
- **Fit to mesh** sizes a box, a sphere or a capsule to the mesh of the node, or to those of the nodes below when it draws none. A capsule lies along the longest side.
- A `ConvexPieces` shape shows how many hulls and vertices came out and how long it took, and the scene view draws each hull in its own colour while **Color the hulls** is on.
- **Shapes of the body** on the Physics body lists every shape with the node it comes from. Click one to select it.

From the command line, `component_set` takes `colliders` with its `shapes`. `collider_list` lists the shapes of a body, `collider_fit` fits one, `collider_split` returns the hulls and the time they took, and `physics_query` names the shapes it finds.

`ColliderFit.ToMesh(settings, mesh, scale)` does the fitting from a script.

## On the web

The browser simulates no 3D bodies, so mass, density and inertia keep their values and change nothing. The shapes are all there for `App.Physics.Raycast`, `OverlapSphere`, `OverlapSphereColliders` and the character controllers, each with its own layer, trigger flag, surface and name: `WebRaycastHit.ColliderName`, `Collision.Collider`. `GetBody(node).Colliders`, `FindCollider`, `AddCollider(ColliderSettings)` and `PhysicsCollider` work as above and write the components; the shape of the Body component itself cannot be named, switched off or given a layer there. Hulls come from the build. See [CPU queries](WEB.md#cpu-queries-and-kinematic-controller).

## Limits

- A Vehicle, a Character controller and a Ragdoll build their own shapes and take no Colliders. Rigid body 2D has its own list, see [2D physics](PHYSICS_2D.md).
- Fluids meet a mesh collider, also in pieces, as the box around it. Buoyancy takes the body as one box with the size of all its shapes and the volume they enclose.
- `TriangleMesh` stays for static bodies: it follows the mesh exactly and costs less than many hulls.

The Sandbox `physics` scene shows a chair, a tub and a bowl with balls in them: press **K**, then **T** to switch off the bottom of the tub (`CompoundYard` in `samples/Sandbox/Scenes/PhysicsScene.Compounds.cs`).
