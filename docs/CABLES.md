# Cables

The **Cable** component is a rope, a wire or a chain between two points. A simulated cable swings, lies on what it meets and pulls the bodies at its ends: it holds a hanging crate, tows a car or lifts a load on a winch. A static one only sags, and costs nothing per frame.

## Hang one

In the editor, choose **Object → Add component → Cable** on an empty node. The node is the start of the cable. Drag the round handle in the viewport to move the end, or choose the nodes that hold them in **Start held by** and **End held by**. A start that a node holds has a handle too. The viewport shows the cable at rest. The Mesh renderer that comes with the component has the material.

From a script:

```csharp
var hook = new Vector3(0, 5, 0);
Node rope = Scene.CreateCable("Rope", hook, crateTop, new CableSettings { Slack = 0 }, material);
Cable cable = App.GetCable(rope)!;
cable.Attach(CableEnd.End, crate, new Vector3(0, 0.5f, 0));   // in the crate's axes
```

An end is held by a point of a node, by a point beside the cable's own node, or by nothing. When the node, or a parent of it, has a dynamic body, the body feels the pull. An end whose node leaves the scene hangs free, also when the cable was at rest. The bodies that hold a cable do not collide with it.

| Setting | What it does |
| --- | --- |
| `Mode` | `Simulated` or `Static` |
| `Length`, `Slack` | Metres without load. With `Length` 0 the cable is longer than the distance between its ends by `Slack` |
| `Segments` | Links of the chain, up to 128. The joints collide, so keep a link shorter than what the cable lies on |
| `MassPerMeter`, `Stiffness` | Kilograms per metre, and the newtons that would double the length. The default hardly gives; a few hundred is a rubber band |
| `BendStiffness`, `Damping` | 0 is a rope and 1 a thick hose, and the share of speed lost per second |
| `Collide`, `LayerMask`, `Friction` | What the cable lies on, and how it slides there |
| `BreakTension` | Newtons that break the cable where the pull is strongest. 0 never does |
| `Wind`, `WindInfluence`, `GlobalWind` | A wind of its own, the share of the scene's [wind](WIND.md) that it feels, and whether that includes the global wind or only the Wind zones |
| `Radius`, `Sides`, `Smoothness`, `MetersPerV` | The tube: its thickness, its roundness, rings per link, and the metres one repeat of the texture covers |

## Drive it from a script

```csharp
cable.ReelSpeed = 1;                         // metres per second
cable.Length = 2;                            // winds in or out to 2 m
cable.AttachAt(CableEnd.Start, position);    // a point of the world
cable.Detach(CableEnd.End);                  // lets go
Node half = cable.Cut(0.5f)!;                // two cables; this one keeps the start
cable.Pin(8, position);                      // holds a joint; Pin(8, node, offset) follows a node
cable.Unpin(8);

float pull = cable.Tension;                  // newtons in the last physics step
ReadOnlySpan<Vector3> points = cable.Points; // the joints, from start to end
int nearest = cable.NearestPoint(hit, out float distance);
cable.Broken += half => Log.Info("It broke.");
cable.Air = myWind;                          // any IWind in place of the scene's
```

`Settings` replaces every setting at once, also between `Static` and `Simulated`. Cutting a static cable makes two simulated ones. `Reset` puts the cable back at rest.

## 2D

With `In2D` the same component works in the [2D physics](PHYSICS_2D.md) world: it stays at the depth of its node, collides with 2D colliders except one-way platforms, and pulls Rigid body 2D nodes.

## Cost

200 cables of 16 links, in a Release build on a machine that was also running other work:

| | Physics step | Tubes, per frame |
| --- | --- | --- |
| Swinging, or holding a moving crate | about 3 ms | about 3 ms |
| At rest | 0.2 ms | 0.05 ms |
| Static | 0.01 ms | 0.05 ms |

A cable at rest sleeps until an end, something it touches, the wind or its settings change. Neither mode allocates memory per step or frame. A static cable builds its tube again only when an end moves or its settings change.

## Limits

- Cables do not collide with each other or with themselves, and a thin object can pass between two joints.
- Force zones do not push cables. Wind zones do.
- [Save games](SAVES.md) do not hold the shape, the pins or the halves of a cut cable: after loading, a cable starts at rest.
- In the browser nothing simulates 3D bodies, so a cable swings there but pulls none. See [the web player](WEB.md).

The Sandbox shows them in the `physics` scene: press **Y**, then **G** for the winch and **J** to cut a rope.
