# Transparency

Set how a scene blends its transparent meshes in **Scene → Transparency → Blending**, or from a script with `Scene.Rendering.Transparency`. It applies to materials whose alpha mode is **Blend**.

| Mode | How it blends | Use it for |
| --- | --- | --- |
| **Sorted** (default) | Draws each object over the ones behind it, ordered by the distance of its centre | Panes and bottles that stand apart, surfaces that are nearly opaque |
| **Weighted blended** (`WeightedBlended`) | Averages the colours of all the layers in a pixel. Nearer and more opaque layers count more | Glass that crosses, long panes with objects on both sides, glass inside glass |

In **Sorted**, a pane that crosses another is drawn entirely in front of it or entirely behind it, and the two can swap as the camera moves. In **Weighted blended** the order of the objects does not matter, so there is no wrong order and no swap.

## From a script

```csharp
public override void Update(Time time)
{
    // Sort in the open, average inside the greenhouse.
    Scene.Rendering.Transparency = _inGreenhouse ? TransparencyMode.WeightedBlended : TransparencyMode.Sorted;
}
```

For a place in the scene, put a **Post volume** there and tick **Blending**: the mode changes when the volume counts for half at the camera. Each view with a camera of its own follows the volumes at that camera.

The setting is saved with the scene and works the same on desktop and in the browser. The editor CLI and MCP set it with `transparency` in `presentation_set`.

## What to expect from the average

- One transparent layer looks the same in both modes.
- Several layers cover the scene behind them by the right amount, but their mixed colour is an approximation. A nearly opaque layer in front still lets some colour of the layers behind it through. Keep such scenes in **Sorted**.
- It needs two more images the size of the view, and only while the view has such meshes to draw. Objects with the same mesh and material can share a draw call, because their order is free.

## With the rest of the picture

| Feature | In **Weighted blended** |
| --- | --- |
| Opaque objects | Hide the transparent layers behind them, as before |
| Fog, lights, received shadows | Each layer is lit and fogged at its own distance before the average |
| Shadows | Transparent meshes cast none, in both modes |
| Water | Drawn before transparent meshes in both modes, so a pane blends over the water |
| Refracting materials (**Transmission**) | Stay sorted and are drawn before the average. A transparent mesh always blends over them, also when it is behind them |
| Sprites, particles, trails, flames, rain, snow and world text | Drawn after the average in their usual order, so they blend over the transparent meshes, as in **Sorted** |
| Shader assets, layered and displaced materials | Take part in the average |
| Emitting planes of area lights | Take part in the average |
| Mirrors, reflection probes, views, view textures and [photos](PHOTO_MODE.md) | Follow the mode of the scene. A view with a camera of its own follows the post volumes there |
| Screen-space reflections | Show the averaged glass, because they read the finished scene of the last frame |
| Ray-traced reflections, shadows and global illumination | Contain opaque objects only, in both modes |
| Bloom, depth of field, tone mapping and other post-processing | Receive the averaged picture |
| [Debug views](DEBUG_VIEWS.md) | **Lit** and **Lit wireframe** show the average. The others draw the transparent meshes sorted |

## Example

In the Sandbox `materials` scene, **T** flies to three crossing panes, a long pane among balls, a hologram that cuts through a pane, and a refracting ball. **O** switches the mode from a Behaviour, `samples/Sandbox/Scenes/GlassStation.cs`. In the [web example](WEB.md), **W** does the same.

The technique is McGuire and Bavoil's weighted blended order-independent transparency. See [Credits](../CREDITS.md).
