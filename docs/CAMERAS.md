# Virtual cameras and camera shake

A **Virtual camera** component describes a shot: a lens, where the camera stands and what it looks at. A scene can hold many of them. The scene's camera director, `App.Cameras`, shows the one with the highest priority through the main camera and blends when that changes. **Camera shake** moves the picture for explosions, blows and landings.

The same components and script calls work on desktop, in the editor's Play and in the browser.

## Blend between two cameras

```csharp
using System.Numerics;
using Vultured;
using Vultured.Animation;

public sealed class Shots : Behaviour
{
    private Node _orbit = null!, _crane = null!;

    public override void Start()
    {
        _orbit = Scene.CreateVirtualCamera("Orbit", Vector3.Zero, new()
        {
            Priority = 20, Body = VirtualCameraBody.ThirdPerson, FollowNode = Node.Id.ToString(), Distance = 4,
        });
        _crane = Scene.CreateVirtualCamera("Crane", new Vector3(6, 5, 6), new()
        {
            LookAtNode = Node.Id.ToString(), DeadZone = new(0.2f, 0.2f), SoftZone = new(0.7f, 0.7f),
        });
        App.Cameras.SetBlend(_orbit, _crane, seconds: 1.5f, EaseType.CubicInOut);
    }

    // The higher priority wins, and the director blends to it.
    public void ShowCrane(bool on) => App.GetVirtualCamera(_crane)!.Priority = on ? 30 : 10;

    public void Explode(Vector3 position) => App.Shake(position, strength: 0.8f, radius: 30);
}
```

While a virtual camera is live, the director moves the main camera after the scripts' `LateUpdate`, so nothing else can. When no virtual camera is left, the main camera stays where it is and scripts own it again.

If the main camera has a [Camera 2D](SPRITES.md#2d-camera), the rule is the same. A live virtual camera says where the picture is, and the Camera 2D neither follows nor confines it; its pixel grid, its `Upscale` and its own `Shake` still apply. When the last virtual camera goes, the Camera 2D moves back to its target with its own smoothing.

Put the component on its own node, not on the main camera's: the director moves both. The editor refuses to add a Virtual camera to a node with a Camera.

To take a camera out, clear `Enabled`, hide its node or remove the component. Between equal priorities the live camera stays. An additive scene has its own director for its own main camera.

## Choose where the camera stands

| `Body` | The camera |
| --- | --- |
| `Fixed` | Stands at its node |
| `Follow` | Keeps `FollowOffset` from the followed node |
| `ThirdPerson` | Orbits a pivot at `FollowOffset`, at `Distance`, turned by `Yaw` and `Pitch`, with `Shoulder` metres to the right |
| `FirstPerson` | Stands at `FollowOffset` in the followed node and looks along `Yaw` and `Pitch` |
| `Dolly` | Rides the Spline path of `PathNode`, or the line from `DollyStart` to `DollyEnd` |

- `Space` measures the offset and the yaw from the world's axes, or from the way the target faces. `TargetHeading` swings the camera round behind the target, with `HeadingDamping`.
- `Damping` is the time in seconds to make up 99% of the distance, sideways, upwards and forwards. The result does not depend on the frame rate.
- `CollisionRadius` keeps the third-person camera out of walls: a sphere of that radius has to fit between the pivot and the camera. The camera comes closer at once and goes back over `CollisionReturn` seconds. `CollisionLayers` chooses the physics layers that stop it, and the target's own bodies never do.
- `DollyPosition` runs from 0 to 1. `DollySpeed` moves it in metres per second, and `DollyToTarget` rides to the point nearest the followed node.
- Call `Orbit(yaw, pitch)` on `App.GetVirtualCamera(node)` with a mouse or stick movement to turn a third-person or first-person camera, and `Snap()` after you teleport the target.

## Keep the target in the picture

`LookAtNode` turns the camera to a node. `ScreenPosition` is where on the screen the node belongs; 0,0 is the top-left corner.

- Within the **dead zone** the node moves without turning the camera.
- Between the two zones the camera turns after it over `AimDamping` seconds.
- The node never leaves the **soft zone**.

Both zones are shares of the screen around `ScreenPosition`. Select the node in the editor to see them in the scene view.

## Control the blends

`App.Cameras.Settings` holds the time and curve of every blend. `Blends` holds rules for pairs of cameras: a rule that names both cameras counts first, then one that names the camera it goes to, then one that names the camera it leaves. Zero seconds cut. The settings are saved with the scene; the editor shows them in **Scene → Cameras**.

| Member | Meaning |
| --- | --- |
| `Live` | The virtual camera shown or blended to |
| `IsBlending`, `BlendProgress` | Whether a blend runs, and the share of its time gone |
| `BlendTo(node, seconds, ease)` | Shows a camera whatever the priorities, until `Release` |
| `Release(seconds, ease)` | Goes back to the highest priority |
| `SetBlend(from, to, seconds, ease)` | Adds or replaces the rule for a pair; null stands for any camera |

Both cameras of a blend keep moving while it runs. A change in the middle of a blend starts from the picture on the screen.

## Shake the camera

- `App.Shake(strength)` shakes the camera wherever it is.
- `App.Shake(position, strength, radius)` fades with distance, for explosions.
- Both reach a main camera with a Camera 2D too. They also turn the picture; for pixel art use `App.GetCamera2D(node).Shake`, which stays on the pixel grid.
- A **Camera shake source** component keeps the strength, radii and time on a node. Call `App.GetShakeSource(node)!.Emit(scale)`, or turn on **Shake when it appears** for an explosion prefab.

Shakes add up to a trauma between 0 and 1, which fades with game time. The camera moves by the square of the trauma, so 0.3 is a tap and 1 is the most the scene allows. `App.Cameras.Settings` sets that most: `ShakeOffset`, `ShakeAngle` and `ShakeFrequency`. The `ShakeGain` of a virtual camera scales what reaches it. Each call returns a `CameraShake`, whose `Position` you can move and which `Stop()` ends.

The shake is only in the picture: a script reads the main camera without it.

### Let players turn it down

Shake makes some players ill. The [settings menu](PLAYER_SETTINGS.md) has a row for it. In a menu of your own, offer `App.ShakeScale`, from 0 (off) to 1. It holds for every scene and stays with the [player's settings](SAVES.md#keep-the-players-settings).

## Edit cameras

Add **Virtual camera** or **Camera shake source** from the Rendering group of **Add component**. The inspector shows the fields of the chosen body. The scene view draws the lens, the orbit, the dolly's path, the zones and the radii of a shake source.

```powershell
& $editor call $project component_set '{"scene":"Main","nodeId":"<id>","component":"virtualCamera","settings":{"priority":20,"body":"ThirdPerson","followNode":"<id>"}}'
& $editor call $project cameras_set '{"scene":"Main","settings":{"blendSeconds":0.5,"blendEase":"CubicOut"}}'
```

## In the browser

Everything above works. The browser has no PhysX, so the third-person camera looks for walls with five rays against the nodes with a Physics body instead of a sphere sweep. A pole thinner than the space between the rays can be missed.

## Example

Run `dotnet run --project samples/Sandbox -- --scene actors` and press **T**: a camera orbits a running character. **B** blends to the next camera and **N** sets off a blast. The script is `CameraDirectorDemo` in [ActorsScene.Cameras.cs](../samples/Sandbox/Scenes/ActorsScene.Cameras.cs).
