# Light beams in volumetric fog

Point and spot lights that cast shadows also cast them in [volumetric fog](EDITOR.md): the beam of a spot light through a barred window splits into shafts, and a pillar leaves a dark wedge behind it. The fog reads the shadow maps that already shade the surfaces, so a beam needs no map of its own. Cookies and [IES profiles](LIGHT_CHANNELS.md) shape the beam in the air as they shape the light on a wall.

## Make a beam

1. Turn on the scene's fog, or put a local fog volume where the beam should show.
2. Turn on **Cast shadows** of the light.

| Setting | Where | Meaning |
| --- | --- | --- |
| `FogScattering` | Point and spot lights | How much of the light the fog scatters. 1 is physical, 0 hides the beam, more makes it stand out. Surfaces do not change |
| `Scene.Rendering.Fog.BeamQuality` | Scene | `Off`, `Low`, `Medium` (the default) or `High`: how finely the fog follows the shadows |

```csharp
public sealed class WindowBeam : Behaviour
{
    public override void Start()
    {
        Scene.Rendering.Fog.Enabled = true;
        Scene.Rendering.Fog.BeamQuality = FogBeamQuality.High;

        var lamp = App.GetLight(Node)!;
        lamp.CastShadows = true;
        lamp.FogScattering = 2;
    }

    public override void Update(Time time)
    {
        // A flicker of the beam alone; the light on the floor stays.
        App.GetLight(Node)!.FogScattering = 2 + MathF.Sin((float)time.Total * 3);
    }
}
```

With `Off`, and for a light without a shadow map, the light shines through walls in the fog. A light has no map when **Cast shadows** is off, even if ray tracing shades it, and when it is beyond the scene's shadow budgets or the shadow distance of spot lights.

## In the editor

- **Scattering in fog** of a point or spot light.
- **Scene → Fog light beams**, in the image and post-processing section.
- **Fog light beams** of a Post volume, for a place that needs finer or no beams.

```powershell
& $editor call $project component_set '{"scene":"Main","nodeId":"<id>","component":"spotLight","settings":{"castShadows":true,"fogScattering":2}}'
& $editor call $project presentation_set '{"scene":"Main","fog":true,"fogBeams":"high"}'
```

## Quality and cost

The fog is a grid of 160 × 90 × 48 cells. The quality is the most samples of a light's shadow map in one cell: 2, 4 or 8. A cell takes one sample for each 8 cm of its depth inside the cone, so thin cells near the camera take fewer. The [quality tiers](QUALITY.md) with half the fog grid take 2 at most.

Median GPU time of the fog scattering pass at 1280 × 720 on a GeForce RTX 3060, in the **Light beams** view with one shadowed point light and seven shadowed spot lights:

| Quality | Fog scattering |
| --- | --- |
| Off | 0.28 ms |
| Low | 0.32 ms |
| Medium | 0.35 ms |
| High | 0.40 ms |

The maps themselves cost the same as without fog.

## Steady when the camera moves

The samples move inside each cell from frame to frame, by another amount in every cell, and the fog blends about ten frames. That turns the steps between cells into a smooth edge. The blend keeps its history where a shadow edge crosses a cell, so the edge does not flicker.

- The shadow of a moving object in the fog trails it by about 0.3 seconds at 60 frames per second.
- A cell is wider far from the camera. Bars thinner than a cell blur into one beam, also with `High`.
- The tip of a narrow cone shows the cells of the grid. Hide it in a lamp or outside the picture.

Area lights do not scatter in the fog. The sun has shafts of its own from its shadow cascades.

## In the browser

`FogScattering` works. The browser has no shadow maps for point and spot lights, so it keeps `BeamQuality` and does nothing with it: every light shines through walls in the fog. The export report warns about lights that cast shadows.

## Try it

Press **6** in the Sandbox `lighting` scene for the **Light beams** view. Its script, [LightingScene.Beams.cs](../samples/Sandbox/Scenes/LightingScene.Beams.cs), makes the lights and the fog. **7** changes the quality, **0** swaps between a plain beam, a cookie and a light profile, **Comma** changes how much of the window light the fog scatters and **Z** adds six shadowed spots.
