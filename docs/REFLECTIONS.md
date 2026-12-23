# Reflections and reflection probes

A surface reflects its surroundings from the first of these sources that has an answer at the pixel:

1. A **Mirror** draws its own planar reflection.
2. **Ray-traced reflections**, on desktop with `Rendering.RayTracing.Reflections`, where the ray finds geometry.
3. **Screen-space reflections**, with `Rendering.ScreenSpace.Reflections`, where the ray finds something that is on screen. They fade out as the surface gets rougher.
4. **Reflection probes** that reach the surface.
5. The **sky** with its clouds.

Screen-space reflections fade in over what lies below them, and ray-traced reflections return to it where the ray leaves the scene. A sharp reflection of something on screen therefore stays sharp, and the probe fills the rest. Probes change only reflections: the diffuse ambient light still comes from the sky, the baked lightmaps or ray-traced global illumination.

## Add a probe to a room

1. Add an empty object in the middle of the room, at about eye height, and give it the component **Reflection probe** (Rendering group).
2. Set **Size** and **Offset** so that the blue box in the Scene View fits the walls. The paler box around it is the edge of **Blend distance**.
3. Leave **Box projection** on. Reflections then meet the walls where they are, instead of floating infinitely far away.
4. Open the **Bake** panel, choose **Bake reflection probes** and save the scene.

The probe takes a picture in six directions from its object. An unbaked probe takes it when the scene loads, on desktop. A second picture follows the first one, so that metal in the room reflects the room too.

| Setting | Effect |
| --- | --- |
| Mode | **Baked** keeps one picture. **Realtime** takes new ones while the probe's volume is in view |
| Shape, Size or Radius, Offset | The volume in which surfaces use the probe. It follows the object's position, rotation and scale |
| Blend distance | Metres outside the volume over which the probe fades out |
| Box projection, Projection size, Projection offset | The box that reflections meet. A projection size of 0 uses the volume itself; set another one (drawn in yellow) when the volume is larger or smaller than the room |
| Priority | Which probe counts first where volumes overlap. Of equal ones, the smaller volume does |
| Intensity | Multiplies the picture. 0 makes the place reflect black |
| Layers in the picture | The render layers the picture shows. Leave out the objects that move |
| Resolution | Pixels along an edge of the cube, a power of two from 16 to 512 |
| Pictures per second | For Realtime. 0 starts a new picture as soon as the last one is complete |
| Near distance, Far distance | What the picture includes, in metres from the probe |

**How probes blend.** At each pixel the renderer takes the first two probes that reach it, by priority and then by volume. The first counts with its weight, the second with its weight in what the first left, and the sky fills the rest. Inside a room whose volume covers it, nothing of the sky remains. A small probe for an alcove can lie inside the probe of the hall: it wins there, and its blend distance leads over to the hall.

**Several frames per picture.** A first picture takes one frame. Later ones draw `Rendering.ReflectionProbeFaceBudget` faces per frame (Scene inspector, **Reflection probes → Faces per frame**, 1 by default), one probe at a time, and the old picture stays until the new one is complete. With 0 no new pictures are taken.

## Bake from the command line

```powershell
& $editor call $project component_set '{"scene":"Main","nodeId":"…","component":"reflectionProbe","settings":{"size":{"x":8,"y":3,"z":6}}}'
& $editor call $project reflections_bake '{"scene":"Main"}'
```

`reflections_bake` opens an editor window by itself, takes the pictures, stores them and closes. It needs a Vulkan display. The pictures are one file beside the scene, `Main.<hash>.probes`, compressed: about 270 KB for a 128 px probe. Exports include the bake that each scene uses. Commit the file with the scene, as you do for lightmaps.

## Change probes from a script

```csharp
public sealed class Elevator : Behaviour
{
    private ReflectionProbe _probe = null!;

    public override void Start()
    {
        var node = Scene.CreateReflectionProbe("Cabin", new(0, 1.5f, 0), new()
        {
            Size = new(2, 3, 2), BlendDistance = 0.2f, Mode = ReflectionProbeMode.Realtime, UpdateRate = 5,
        });
        _probe = App.GetReflectionProbe(node)!;
    }

    public void Repainted() => _probe.Capture();
    public void Stop() => _probe.Settings = _probe.Settings with { Mode = ReflectionProbeMode.Baked };
}
```

- `Scene.CreateReflectionProbe` adds a node with the component, and `App.GetReflectionProbe(node)` returns its `ReflectionProbe`. Assign `Settings` to change it, hide the node to switch it off, and set `Components` without `ReflectionProbe` to remove it.
- `Capture()` takes a new picture, whatever the mode. A probe that moves carries its picture along, so call it after a move. Another resolution, layer mask or distance takes a new one by itself.
- `HasPicture`, `CaptureCount` and `WeightAt(position)` read its state. `App.GetReflectionProbes(position)` returns the probes a surface there reflects, with their weights.

The Sandbox scene `reflections` has two rooms with a chrome ball and a rough floor. Press X to go there, J for box projection, K to hide the probes, L to paint a wall and capture again, and N for realtime. The script is `ReflectionProbeDemo` in `samples/Sandbox/Scenes/ReflectionsScene.Probes.cs`.

## Limits and cost

- A view reads at most the 16 probes nearest to its camera.
- A picture taken in one frame, as the first one and every bake are, has the shadows of the lamps nearest to the probe. One that takes several frames has the shadows of the lamps nearest to the camera, within the same budgets.
- A complete picture costs six small views of the scene with their shadows. Keep Realtime for the few probes that need it, and lower the resolution first.
- All pictures share one resolution in GPU memory, the largest one in use. A probe takes 1 MB at 128 px and 17 MB at 512 px, so one large probe makes the others larger too.
- Pictures show no water, fluids, volumetric fog, or subsurface scattering. They show no screen-space or ray-traced effects either.
- Box projection assumes a box-shaped room. Furniture in the picture is projected on the walls, and in rooms of another shape reflections shift.
- In the web player, probes reflect their baked pictures with the same blend and box projection. The browser takes no pictures: Realtime keeps the baked one, `Capture()` does nothing, `HasPicture` stays false without a bake, and the sky shows there. It holds the pictures of 42 probes, and views into textures use the 16 probes nearest to the main camera. The build report warns about realtime and unbaked probes.
