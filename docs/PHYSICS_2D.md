# 2D physics

Bodies, joints, queries and a platformer character that live in the XY plane, for games made of [sprites](SPRITES.md) and [tilemaps](TILEMAPS.md). The same components and the same C# run on desktop and in the browser. A scene without them pays nothing: its 2D world is made when the first component appears or a script first uses `App.Physics2D`.

The 2D world is separate from the 3D one. A **Rigid body 2D** never meets a **Physics body**, and [force zones](EDITOR.md) and water do not move it.

## Components

**Rigid body 2D** makes a node solid and lets it move. X, Y and the rotation about Z follow the body; Z, the scale and the parent stay yours.

| Setting | Effect |
| --- | --- |
| `Motion` | Dynamic falls and is pushed. Kinematic goes where its node goes, or at the velocity a script sets, and pushes others. Static stays |
| `Mass` | Kilograms, spread over the colliders |
| `GravityScale` | Share of the scene's gravity |
| `LinearDamping`, `AngularDamping` | How fast motion and spin die down |
| `FixedRotation` | The body never turns |
| `Continuous` | For bullets: also stops at other moving bodies. Static and kinematic bodies stop everything at any speed without it |
| `CanSleep`, `StartAsleep` | A body at rest is not simulated until something touches it |
| `Layer`, `CollidesWith` | The project's layers and collision matrix, shared with 3D physics |
| `Colliders` | One or more shapes |

A collider is a `Box`, `Circle`, `Capsule`, `Polygon` or `Edge`, with an `Offset` and an `Angle`. A polygon may be concave: it is cut into convex pieces. An edge is a line of points for ground, open or closed with `Loop`; things slide over its corners without catching. `Friction` and `Bounce` are its material. `IsTrigger` stops nothing and calls the trigger callbacks. `OneWay` stops only what comes down on its upper side.

**Joint 2D** ties two bodies, or one body to the world when `BodyB` is empty. Without `BodyA` it takes the body on its own node.

| `Kind` | Holds | Uses |
| --- | --- | --- |
| `Hinge` | One point | `Limit` and `Motor` in degrees |
| `Distance` | A rod of `Length`, or a rope between `Lower` and `Upper` with `Limit` | `ConnectedAnchor` |
| `Spring` | A spring of `Length` at rest | `Frequency`, `DampingRatio` |
| `Slider` | A line along `Axis`, without turning | `Limit` and `Motor` in metres |
| `Wheel` | A wheel on a suspension along `Axis` | `Frequency`, `DampingRatio`, `Motor` in degrees per second |
| `Fixed` | Position and angle | |

Above `BreakForce` newtons the joint breaks and raises `App.Physics2D.JointBroken`. `CollideConnected` lets the two bodies touch.

**Character 2D** is a capsule that walks, jumps and slides along walls. Its node is at the feet. It stands on ground up to `SlopeLimit`, climbs edges up to `StepOffset`, keeps to the ground downhill within `GroundSnap`, rides on moving platforms and pushes bodies with up to `PushForce`. `CoyoteTime` lets it jump just after leaving an edge, and `JumpBuffer` keeps a jump asked for just before landing; 0 turns either off.

While `Keyboard` is on, which is the default, A, D and the arrows walk, Space jumps, and S or down drops through a one-way platform. The keys are read every frame and replace what a script asked with `Move`, so turn it off to drive the character yourself.

The scene's gravity is `Scene.Gravity2D`, by default (0, -9.81). Use (0, 0) for a game seen from above.

## From a script

```csharp
public sealed class Cannon : Behaviour
{
    public override void Start()
    {
        var ball = Scene.CreateBody2D("Ball", Node.Transform.Position, new()
        {
            Continuous = true,
            Colliders = [new() { Shape = Collider2DShape.Circle, Radius = 0.2f, Bounce = 0.5f }],
        });
        App.GetBody2D(ball)!.LinearVelocity = new(12, 3);
    }

    public override void Update(Time time)
    {
        var from = new Vector2(Node.Transform.Position.X, Node.Transform.Position.Y);
        if (App.Physics2D.Raycast(from, Vector2.UnitX, 20, out var hit)) Log.Info($"{hit.Node?.Name} is {hit.Distance:0.0} m away");
    }
}
```

- `App.GetBody2D(node)`, `App.GetJoint2D(node)` and `App.GetCharacter2D(node)` return the running objects. Changing the component changes them too, and removing the component or the node removes them.
- A body has `LinearVelocity`, `AngularVelocity`, `ApplyForce`, `ApplyImpulse`, `ApplyTorque` and their variants at a point. Moving the node of a body moves the body.
- A character has `Move(speed)`, `Jump()`, `DropThrough()`, `Velocity`, `IsGrounded`, `Ground` and `GroundNormal`.
- A joint has the type of its kind, such as `HingeJoint2D` with `Angle`, `SetLimits` and `SetMotor`. Scripts work in radians there; the components are in degrees.
- `App.Physics2D` also makes bodies, joints and characters without nodes: `CreateBody`, `CreateHingeJoint` and the rest.

**Queries.** `Raycast`, `ShapeCast`, `CircleCast` and `BoxCast` return the nearest hit; `RaycastAll` and `ShapeCastAll` fill a list you keep, nearest first. `OverlapPoint`, `OverlapCircle`, `OverlapBox` and `OverlapShape` list the colliders in a place. A `QueryFilter2D` selects layers, includes triggers, or ignores a body.

**Callbacks.** `OnCollisionEnter`, `OnCollisionStay`, `OnCollisionExit`, `OnTriggerEnter` and `OnTriggerExit` are the ones of 3D physics, with the same rules: both scripts hear of a pair at most once per step, and every enter gets one exit. See [Lifecycle, collisions and timers](EDITOR.md#lifecycle-collisions-and-timers).

**Order.** The world advances 60 times a second: `FixedUpdate`, then the step, then the callbacks. Nodes are drawn between the last two steps, so motion stays smooth at any frame rate. [Saves](SAVES.md) keep the velocity of dynamic bodies.

**Outlines.** `PhysicsDebugDraw2D.AddWorld(App.Physics2D, lines)` lists every collider and joint as line segments, for `DebugDraw.Line` or a tool of your own.

## Tilemaps

The solid tiles of a tilemap stop 2D bodies and characters without a component. All the layers with `Collision` on make one static body, which `App.Physics2D` queries return with the map's node. Contacts use the outline around touching tiles rather than each tile, so nothing catches on the seams of a flat floor. A tile with `OneWay` works for bodies as well as for characters. Painting or erasing tiles updates the outline.

Name a [surface type](SURFACES.md) on a collider or a tile to give it friction, bounce, footsteps and impact sounds.

## In the editor

Add the components from **Add component → Physics**. Select a node to see its outlines, and turn on **Collider gizmo** in the inspector to drag them:

- The sides and corners of a box, the radius of a circle, the ends of a capsule, and the centre of any shape.
- The points of a polygon or an edge. Drag a small point between two others to add one, and Ctrl+click a point to remove it.

**Scene → 2D physics** has the gravity. From the command line use `component_set` with `rigidBody2D`, `joint2D` or `character2D`, and `physics_2d_set` for the gravity.

A node takes one mover: a Rigid body 2D and a Character 2D exclude each other and the 3D body, character, vehicle and ragdoll.

## Why the solver is part of the engine

The alternatives were Box2D v3 and the 3D engine with two axes locked.

- **Box2D** is native code. The browser player links no native libraries, so it would need a second build of Box2D for WebAssembly, or a second solver that behaves differently there.
- **PhysX with locked axes** has no edges with smooth corners, no one-way platforms and no 2D shapes, costs a 3D solve for each contact, and does not run in the browser.

A managed solver is one implementation for both players, with no package to track. It follows the published design of Box2D v3: soft contacts solved in four substeps, a relaxing pass and a separate pass for bounce, with continuous collision by conservative advancement. The sources are in [CREDITS](../CREDITS.md#techniques-and-references). Two runs with the same steps on the same machine give the same result.

## Cost

Times for one step of 1/60 s, with sleeping turned off so that every body is simulated. The desktop times are a Release build on a machine that was also running other work.

| Desktop | Median |
| --- | --- |
| 250 mixed bodies in a pile | 0.32 ms |
| 500 | 0.75 ms |
| 2,000 | 3.5 to 4.0 ms |
| 2,016 boxes in a pyramid | 5.7 to 6.5 ms |

The browser interprets the engine's code, which makes it far slower. Release web player under Node on the same machine:

| Browser runtime | Median | 95th percentile |
| --- | --- | --- |
| 50 mixed bodies in a pile | 1.8 ms | 3.4 ms |
| 100 | 4.1 ms | 5.4 ms |
| 200 | 9.2 ms | 25.0 ms |
| 400 | 19.5 ms | 22.2 ms |

Keep a browser game to about 100 bodies in motion at once. Sleeping bodies do not count, so a level can hold many more at rest.

## Limits

- Bodies keep to the world's XY plane. A node turned about X or Y does not tilt its shape.
- Wind, explosions, buoyancy and vehicles act on 3D bodies only.
- The solver runs on one thread.

## Examples

`samples/Sandbox/Scenes/Physics2DStation.cs` builds a yard from script in the `2d` scene with **E**: crates, a hinge bridge, a cart, a spring, a pendulum, and a character on a tile level. A, D, Space and S move the character, **K** throws a ball, **F** cuts the bridge or ties it again, and **Z** turns the gravity over. In the web sample, **7** drops crates, then throws a disc at them.
