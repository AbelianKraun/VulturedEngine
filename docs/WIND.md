# Wind

A scene has one wind, `Scene.Wind`. Grass, plants, cloth, particles, force zones, fog and water read it, so they agree about the air at a place.

It has two parts that add up:

- the **global wind**: a velocity along X and Z, with optional gusts and turbulence. While the scene has weather, the weather's wind takes the place of the velocity.
- **Wind zones**: a component that moves the air inside a box, a sphere or a cylinder.

## Read the wind

```csharp
Vector3 wind = Scene.Wind.At(position);                       // m/s: global wind, gusts and zones
Vector3 felt = Scene.Wind.At(position, Node.LayerMask);       // without zones for other layers
Vector3 fans = Scene.Wind.At(position, global: false);        // the zones alone
Vector3 mean = Scene.Wind.Mean;                               // the global wind without gusts
```

`At` answers for the current moment, allocates nothing and can be called from several threads. It costs a few sines for each zone that holds the point. Zones count as they stood when the frame, the physics step or the drawing began. If a script moves a zone and needs the new wind at once, it can ask that zone: `App.GetWindZone(node).At(position)`.

A system that simulates something takes the interface `IWind`, whose only member is that query. `Scene.Wind` implements it, and a test can pass any other:

```csharp
public interface IWind
{
    Vector3 At(Vector3 position, uint layers = uint.MaxValue, bool global = true);
}
```

Of scenes loaded together, the active one gives the global wind and all of them their zones.

## Change the wind

```csharp
Scene.Wind.Velocity = new(6, 2);
Scene.Wind.Settings = new() { Gustiness = 0.4f, GustFrequency = 0.3f, Turbulence = 0.1f };

var fan = Scene.CreateWindZone("Fan", new(0, 1, 0), new() { Size = new(4, 3, 10), Strength = 12 });
fan.Transform.Rotation = turned;                              // the zone follows its node
fan.Visible = false;                                          // off
App.GetWindZone(fan)!.Settings = new() { Mode = WindZoneMode.Vortex, Lift = 3, Pull = 2 };
fan.Components = null;                                        // gone
```

`Scene.Wind.Velocity` is the same value as `Scene.Lighting.WindVelocity`. Scenes from before wind zones load with the wind they had, without gusts.

| Zone mode | Volume | Air |
| --- | --- | --- |
| `Directional` | box of `Size` | along `Direction` in the node's axes |
| `Radial` | sphere of `Radius` | away from the centre, or into it with a negative `Strength` |
| `Vortex` | cylinder of `Radius` and `Height` around the node's Y axis | around the axis, up by `Lift` and inwards by `Pull` |

`Strength` is a speed in m/s. `Falloff` is the share of the way from the edge to the centre over which the wind rises to full strength. `Gustiness`, `GustFrequency` and `Turbulence` work as for the global wind. `LayerMask` chooses the nodes that feel the zone.

## What follows it

| Consumer | Wind it takes |
| --- | --- |
| Dense grass, terrain grass and plants | everything, on the terrain's layer. The waves travel with the global wind; the wind at each blade sets how far and where it bends |
| Cloth | zones. `ClothSettings.GlobalWind` adds the global wind and `WindInfluence` scales both |
| Particles | zones, which carry them up to the speed of the air. `ParticleSettings.GlobalWind` and `WindInfluence` as for cloth |
| Force zones | everything, with `Mode = Wind` and `FollowWind`: bodies, characters and particles speed up by `Strength` in m/s² until they are as fast as the air there |
| Clouds, rain and snow | the global wind without gusts |
| Volumetric fog | the weather's wind, or the global wind with `Fog.FollowWind`; otherwise its own `Wind` |
| Realistic ocean | its own wind, or the global wind with `WaterSettings.FollowWind`, in steps of 0.5 m/s and 5° |

Cloth and particles ignore the global wind until you ask, so scenes from before keep their look. Cloth also still feels `SoftWorld.Wind`, a uniform wind on top. Liquid (the Fluid component) and flames do not feel the wind.

The shaders read the 16 zones nearest to the main camera. Scripts, physics and particles read them all.

## See it

`Scene.Wind.ShowArrows` draws arrows through the zones and on a level grid ahead of the camera, longer and redder as the wind gets faster. In the editor, turn on **Scene → Wind → Show wind arrows**.

The `weather` Sandbox scene has a wind field on key 5: the `MovingFan` script rolls a fan past a meadow, a flag and seeds. F switches the fan, N changes the zone's mode, G shows the arrows and H brings paper boxes in a force zone that follows the wind. In the `water` scene H makes the ocean follow the weather's wind, and in the `atmosphere` scene G starts a breeze that the fog drifts with. Their scripts are in [WindFollowers.cs](../samples/Sandbox/Scenes/WindFollowers.cs).

## On the web

The browser runs the same query and zones. Particles, characters in force zones, clouds, rain, snow and fog follow the wind as on desktop. The browser has no grass, plants or cloth, and `ShowArrows` draws nothing there.
