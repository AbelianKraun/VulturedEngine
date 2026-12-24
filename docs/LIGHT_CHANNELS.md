# Light channels and IES profiles

Light channels choose which objects a light shines on and which objects cast its shadows. IES profiles give a point or spot light the shape of a real lamp. Both work in scripts, the editor, the Windows, Linux and macOS players and the browser.

## Light channels

There are 32 channels, the same numbers and names as the project's layers. An object is lit by a light when they share a channel.

| Setting | Where | Meaning |
| --- | --- | --- |
| `Channels` | Every light | The objects the light shines on |
| `ShadowChannels` | Every light | The objects that cast the light's shadows |
| `LightChannels` | Mesh renderer | The channels the object is on. Without a value it follows the node's layers |
| `Scene.Rendering.Fog.LightChannels` | Scene | The channels volumetric fog is on. The default is layer 0 |

By default a light uses all channels, so a scene saved before this setting looks the same. Changing the masks adds no draw calls: the shader compares two numbers.

```csharp
public sealed class SplitLight : Behaviour
{
    private const uint Hero = 1u << 8;

    public override void Start()
    {
        // The node keeps its layer for physics and cameras, and takes light on channel 8.
        Node.MeshRenderer!.LightChannels = Hero;

        var key = App.GetLight(Scene.Root.Find("Key light")!)!;
        key.Channels = Hero;                  // Lights only the hero.
        key.ShadowChannels = ~Hero;           // The scene shades the hero; the hero casts no shadow from this light.
    }
}
```

Set `LightChannels` to `null` to follow the layers again.

The masks apply to direct light, shadow maps, ray-traced light, volumetric fog and its [light beams](LIGHT_BEAMS.md), reflection probe captures and lightmap bakes. Bake again after you change a mask on a baked light or a static object.

- Terrain, vegetation, water, particles and sprites have no mesh renderer. They count as layer 0 (`LightChannels.Default`).
- The light of the sky and the reflections reach every object. Channels filter lights only.
- A light whose `ShadowChannels` leaves something out uses a shadow map, also when the scene has ray-traced shadows on.

## IES profiles

An IES file (`.ies`, the LM-63 format) holds the measured strength of a lamp in every direction. Lamp makers publish one for each product. The engine reads the 1986, 1991, 1995, 2002 and 2019 forms with photometric types A, B and C, and fills in the directions that a symmetric file leaves out.

Three small profiles come with the engine. They are written for it, not measured from a product:

| Key | Shape |
| --- | --- |
| `builtin:NarrowSpot` | A tight beam with a faint halo |
| `builtin:WallWasher` | Light thrown to one side, down a wall |
| `builtin:ShadedBulb` | Light above and below a shade, little through it |

```csharp
var lamp = App.GetLight(Node)!;
lamp.Profile = App.LoadLightProfile("builtin:WallWasher"); // Or an asset, "Lamps/Bollard.ies".
lamp.UseProfileIntensity = true;
```

- The lamp shines along the node's local −Z. Horizontal angle 0 of the file is local +X, and 90 is local +Y. Turn a wall washer so that its +X side faces the wall.
- Without `UseProfileIntensity`, the strongest direction of the profile has the light's `Color × Intensity`. With it, that value is also multiplied by the file's highest candela, so two lamps keep the balance their files give them. Lower `Intensity` to suit the scene's exposure.
- A spot light keeps its cone. The profile shapes the light inside it.
- `LightProfile.Create(verticalAngles, horizontalAngles, candela)` builds a profile in a script. `LightProfile` also has `MaxCandela`, `Lumens`, `BeamAngle`, `FieldAngle` and the header's `Keywords`.
- Set `Profile` to `null` for an even light.

One view shows up to 16 different profiles. Any number of lights can share one. Beyond 16, the lights that are left over shine evenly. Area and directional lights have no profile, and the `TILT` table of a file is skipped.

## In the editor

- Select a light. **Light channels** and **Casts shadows from** are layer masks. **Casts shadows from** appears when the light casts shadows.
- Select an object with a **Mesh renderer** and turn on **Own light channels** to give it channels that differ from its layers.
- **Scene → Fog light channels** sets the channels of the fog.
- Drag an `.ies` file into **Assets**, or use **Import**. The preview draws the shape of the light, with its candela, lumens and beam angle. A file that cannot be read is refused with the reason.
- Pick the file, or a built-in profile, in the **Light profile (IES)** field of a point or spot light. **Use the profile's candela** appears below it.

An export packs the profiles that its scenes use and the ones a script names in full, such as `"Lamps/Bollard.ies"`. List a profile whose name a script puts together while the game runs in the `extraAssets` of `build_export`.

```powershell
& $editor call $project asset_import_light_profile '{"source":"C:/Lamps/Bollard.ies"}'
& $editor call $project light_profile_read '{"asset":"Bollard.ies"}'
& $editor call $project component_set '{"scene":"Main","nodeId":"<id>","component":"pointLight","settings":{"profile":"Bollard.ies","useProfileIntensity":true,"channels":257}}'
& $editor call $project presentation_set '{"scene":"Main","fogLightChannels":1}'
```

## In the browser

The same masks and profiles work, with the same limit of 16 profiles. Point, spot and area lights cast no shadows in the browser, so `ShadowChannels` affects only the sun there. The browser has no ray tracing.

## Try it

The **Light profiles** view of the Sandbox `lighting` scene shows four lamps along a wall and two characters on different channels. **8** swaps the channels of the characters and **9** moves each profile to the next lamp. In the web example, **K** pressed twice gives a spot a profile and takes the sphere out of its light.
