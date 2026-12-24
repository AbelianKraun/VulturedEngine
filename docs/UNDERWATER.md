# Underwater view and caustics

When a camera goes below the surface of a **Water** component, the picture and the sound change. The sun can also throw moving light patterns, or caustics, through the waves onto what lies under the water.

Each water has its own settings, in **Water → Underwater view and caustics** or in `WaterSettings.Underwater` from a script. The view under water is on for every water. Caustics are off until you raise **Caustics**, so scenes from before keep their look.

## What changes below the surface

- The water's **Absorption** and **Deep color** fog and tint the view. Red goes first in a blue sea.
- Daylight fades with depth, and glows towards the sun.
- The surface seen from below mirrors the depths, except in a round window overhead where the sky and the land show through, bent by the waves.
- A camera that is half in shows a waterline that follows the waves across the picture. A dark rim where the water climbs the lens joins the two halves.
- The sun sends shafts of light down, specks float past, and the view sways a little.

| Setting | Meaning |
| --- | --- |
| **Underwater view** (`Enabled`) | Off, the camera sees through this water as through air |
| **Murkiness** (`Density`) | Multiplies the water's absorption under water: 0.5 sees twice as far, 2 half as far |
| **Light lost with depth** (`LightFade`) | How fast it gets dark on the way down, 0 for never |
| **Depth** (`Reach`) | How deep this water goes. 0 chooses it: all the way down for Infinite, the shorter side of the outline for the other shapes, so a cellar below a pool stays dry |
| **God rays**, **Sway**, **Floating specks** (`GodRays`, `Distortion`, `Particles`) | Strength of each. 0 removes it, and its cost |
| **Caustics** (`Caustics`) | Contrast of the light patterns, 0 to 2 |
| **Cell size** (`CausticsScale`) | Size of the bright net in metres |
| **Fade depth** (`CausticsDepth`) | Depth where the pattern has lost about two thirds of its contrast |
| **Caustics above** (`CausticsAbove`) | The fainter pattern that the water mirrors up onto undersides, hulls and walls that face the sun |
| **Muffle sound** (`MuffleSound`) | See [Sound](#sound) |

## Caustics

The patterns fall on every lit surface below the water, also when the camera is above it. They appear only where the sun reaches, so a shadow on the sea bed has none.

They move with the water. Small waves run with the wind of the realistic sea, or with the current of a river. The two strongest waves of the surface make the pattern swing. No texture is involved.

Up to four waters throw patterns in one view: the one around the camera, then the nearest.

## From a script

```csharp
public override void Start()
{
    Scene.Underwater.Entered += water => Log.Info($"Into {water.Node.Name}");
    Scene.Underwater.Left += water => _bubbles.Stop();
}

public override void Update(Time time)
{
    if (Scene.Underwater.IsSubmerged) _air -= time.Delta;   // Depth and Water say how deep, and in what
    if (App.GetSubmersion(Node.WorldMatrix.Translation) is { IsUnder: true, Depth: > 10 }) Crush();

    var lake = App.GetWater(_lake)!;
    lake.Settings = lake.Settings with { Underwater = lake.Settings.Underwater with { Caustics = 1, Density = 2 } };
}
```

- `Scene.Underwater` is about the main camera. It changes once a frame, after the scripts. Going from one water straight into another raises `Left`, then `Entered`. A handler goes away with the script that added it.
- `App.GetSubmersion(position)` answers for any point at once: the `Water` it is in and the `Depth` below the surface, waves and ripples included. `App.IsUnderwater(position)` is the short form. Of several waters it finds the one whose surface is nearest above the point.
- `WaterBody.DepthAt(position)` asks one water. It is negative above the surface, and `NaN` beside or below the water.

`Diver` in `samples/Sandbox/Scenes/WaterScene.Dive.cs` is a complete example. In the `water` scene, **K** dives to a sunken colonnade: above it, at the waterline, on the sea bed. **L** switches the caustics, **C** the murkiness and **N** the muffled sound.

## Sound

While the listener is under water, the mixer adds a low-pass to the SFX, Voice and Music buses, on top of the snapshot in effect. It fades in and out over a quarter of a second. `App.Mixer.IsUnderwater` tells when.

To choose the sound yourself, give the project's mixer a [snapshot](AUDIO.md#snapshots) named `Underwater` (`AudioMixer.UnderwaterSnapshot`). Turn off **Muffle sound** on a water that should not change the sound.

## Several views

Each view has its own eye. In a split screen one half can be under water while the other is dry. An orthographic camera has no eye that could be under water, so its picture never changes. Caustics show in all of them. `Scene.Underwater` and the sound follow the main camera and the listener.

## Limits

- A script and the sound use the strongest 96 waves of the `Realistic` sea, where the picture has all of them. In a strong wind the two can disagree about the surface by some decimetres. With `Gerstner`, `Stylized`, flowing and still water they agree.
- For the patterns, a **Mesh** water is a sloping plane inside its bounding rectangle. A winding river can throw them a little beside its banks.
- The surface mirrors and refracts what the picture already shows. Something off screen is missing from its reflection.
- Reflections, reflection probes and `DebugView` pictures of single values have no underwater fog.

## In the browser

The browser draws the same view, waterline, light patterns and sound, and scripts use the same names. These differ:

- The `Realistic` sea is [not drawn there](WEB.md#water), so it has no underwater view or patterns either. Scripts and the sound still know when the camera is in it. Use `Gerstner` or `Stylized` for a sea to dive in.
- `App.GetSubmersion` leaves out ripples, which the browser simulates only on the graphics card.
- A view that renders to a texture shows caustics, but no water and so no view from below.
