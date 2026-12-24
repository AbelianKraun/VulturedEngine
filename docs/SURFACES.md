# Surface types

A **surface type** says what something is made of: how it grips and bounces, how a step, a knock and a slide on it sound, which particles fly off it and what mark a hit leaves. Name it on a collider, a tile or a terrain layer, and hits and footsteps play the right sound without a script.

## Make one

In the **Assets** tab choose **New**, then **Surface type**. The file ends in `.surfacetype`, and the inspector edits it:

| Setting | Meaning |
| --- | --- |
| **Tag**, **Tint** | A word and a colour for your scripts, such as `Flammable`. The engine does not use them |
| **Friction**, **Bounce** | While they are set, they replace the values of whatever names the type |
| **Footsteps**, **Impacts**, **Slides**, **Breaks** | Sounds, with a range for volume and pitch, a mixer bus and the distance up to which they keep their volume. Each time one plays at random, never the same twice in a row when there are several |
| **Impact prefab**, **Footstep prefab** | A prefab, usually particles, that appears with its Y axis along the surface's normal and goes back to its pool after **Prefab lifetime** |
| **Break prefab** | The same for a [Breakable](BREAKABLES.md) object, where it breaks, with its Y axis against the hit. `App.Surfaces.Break` plays it from a script |
| **Impact decal** | The mark a hit leaves |

Then pick it as **Surface type** on what is made of it:

| On | Where | From a script |
| --- | --- | --- |
| A 3D body | **Physics body**, or one of its colliders, which comes first | `BodySettings.Surface`, `PhysicsMaterial.Surface` |
| A 2D collider | **Rigid body 2D → Colliders** | `Collider2DSettings.Surface`, `PhysicsMaterial2D.Surface` |
| A tile | The tileset's tile | `TileDefinition.Surface` |
| A painted [terrain layer](TERRAIN.md) | **Scene → Terrain**, on the layer. The layer that covers most of a point decides there | `LandscapeLayer.Surface` |

## What plays by itself

When two bodies hit each other faster than 1 m/s and at least one of them has a surface, the scene plays a hit: louder with the speed, up to full volume at 8 m/s.

- **The sound** is that of the body that came, and else of the one that was struck.
- **The prefab** is that of the struck one, and else of the one that came.
- **The decal** is that of the struck one, and only on a 3D body that does not move.

While bodies slide on each other their slide sound loops, with volume and pitch that follow the speed.

A falling pile of crates cannot flood the mixer. When many bodies hit in the same frame the hardest hits play first. At most 12 play in a second, the same pair waits 0.12 seconds, and at most 16 steps and hits sound at once. **Scene → Surface effects**, or `Scene.SurfaceEffects` in a script, has these numbers.

## Pairs with an effect of their own

A **response** says what happens when surface A meets surface B, in either order, from a speed up. Leave a side empty for anything.

```csharp
Scene.SurfaceEffects = Scene.SurfaceEffects with
{
    Responses =
    [
        new() { A = "Metal.surfacetype", B = "Glass.surfacetype", MinSpeed = 4, Sounds = new() { Clips = ["shatter.wav"] }, Prefab = "Shards.prefab.json" },
        // Nothing sounds on snow.
        new() { A = "Snow.surfacetype", Sounds = new() },
    ],
};
```

The response that names more of the pair wins, then the one with the highest speed that was reached. What it leaves out still comes from the two types. An empty sound set means silence.

## Footsteps

```csharp
public sealed class Steps : Behaviour
{
    private Vector3 _last;

    public override void Update(Time time)
    {
        // A step every 80 cm.
        if (Vector3.Distance(Node.Transform.Position, _last) < 0.8f) return;
        _last = Node.Transform.Position;
        App.Surfaces.Footstep(Node);
    }
}
```

`Footstep(node)` finds what a 3D or 2D character stands on. For any other node it looks half a metre down from its position. It returns what it played, or null in the air and on ground without a surface.

With an animated character you need no script: an [animation event](ANIMATION.md#events) named `footstep` plays a step for the character that the model belongs to. **Footstep event** in the scene settings has the name.

## Bullets and other hits

```csharp
if (App.Physics.Raycast(new Ray(muzzle, aim), 100, out var hit))
{
    App.Surfaces.Impact(hit, by: "Bullet.surfacetype");
    if (hit.Surface?.Tag == "Flammable") Ignite(hit.Point);
}
```

`Impact` takes the hit of a raycast or a shape cast, in 3D and 2D. It always plays, whatever the limits say; when all voices are taken the oldest gives way. `speed` lowers the volume and selects the responses. Without it the hit has full strength.

`Surface` is also on every `RaycastHit`, `RaycastHit2D` and `WebRaycastHit`. A `Collision` has the `Surface` of the other side, and each `ContactPoint` also has `OwnSurface` for this one. Each is null when nothing names a type.

## Types from a script

```csharp
App.Surfaces.Types.Register("ice", new() { Friction = 0.02f, Footsteps = new() { Clips = ["ice.wav"] } });
App.GetBody(node)!.Surface = "ice";
```

`Surface` in the Body component is what a body starts with: set it before the node joins the scene. In a running scene set `Surface` of the body, as above. A 2D collider takes a new `Surface` as soon as its component changes.

`Types.Get(name)` returns the type behind an asset key or a registered name. `Register` with a name already in use replaces the type for everything that carries it, friction and bounce included, from the next physics step: this is how a pond freezes. `Remove` brings the asset back.

`App.Surfaces.Played` is raised after each step, hit and start of a slide, with the surfaces, nodes, speed, clip, voice and prefab. Use it for camera shake or enemies that hear.

## Soft ground

`Marks` makes a surface soft: feet, wheels and bodies then press [marks](GROUND_MARKS.md) into the terrain layers and meshes that carry it. `SurfaceMarks.Snow`, `Mud` and `Sand` are ready to use.

## From the command line

`surface_type_set` creates or changes a type, `surface_type_read` reads it and `surface_effects_set` changes the scene settings. `component_set`, `tileset_set` and `terrain_set` take `surface`.

A build carries every surface type of the project, with its sounds, images and prefabs.

## Limits

- Marks are 3D decals; a hit in 2D leaves none.
- A vehicle's tyres do not read the surface: their grip stays that of the vehicle.
- A character's landing plays no hit by itself. Call `Footstep` with a higher `volume` when it lands.
- In the browser the 2D world works in full. In 3D the browser does not simulate bodies, so friction, bounce and the hits and slides that play by themselves need the desktop player. `Footstep`, `Impact`, `Under`, the queries and the animation event work there.

## Example

In the Sandbox `physics` scene **U** opens four floors under a walking character; **I** drops crates and balls, **H** shoots and **O** freezes the water. The script is `SurfaceWalk` in `samples/Sandbox/Scenes/PhysicsScene.Surfaces.cs`. In the `2d` scene the yard behind **E** has grass, wooden planks and crates.
