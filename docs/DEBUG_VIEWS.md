# Debug views

A debug view shows one value of the scene in place of the lit picture. Use it to find a wrong normal map, an oversized texture, too many layers of particles or too many lights. The scene view's toolbar, scripts, `render_capture` and the command line use the same names. To follow a frame draw by draw and look into its targets, use the [Frame Debugger](FRAME_DEBUGGER.md).

| Name | What it shows |
| --- | --- |
| `Lit` | The normal picture |
| `Unlit` | Base colour and emission, without light or fog |
| `LightingOnly` | All the light on neutral grey: no textures, metal or emission |
| `Wireframe` | The edges of every triangle |
| `LitWireframe` | The edges of the triangles over the lit scene |
| `Normals` | World normals after normal mapping: X, Y and Z from -1 to 1 as red, green and blue |
| `Depth` | Distance on a logarithmic scale: black at the near plane, white at the far one |
| `MotionVectors` | Screen motion since the last frame: hue is direction, full brightness at 32 pixels |
| `Roughness`, `Metallic` | The value from black (0) to white (1), after maps, layers, decals and weather |
| `AmbientOcclusion` | The material's occlusion times the screen-space occlusion, if the scene has that on |
| `Overdraw` | How many times a pixel is shaded: every layer adds light |
| `LightComplexity` | Point, spot and area lights and projectors that reach a pixel: dark 0, blue 1, green 4 to 5, red 8 and more |
| `GroundMarks` | Depth of the [marks in soft ground](GROUND_MARKS.md): blue shallow, red 15 cm, white on a raised rim |
| `ShadowCascades` | The sun shadow cascade: red, green, blue and yellow from the nearest; darker in shadow, grey beyond the shadow distance |
| `MipLevel` | The mip of the base texture: blue 0, red 8 and more |
| `TexelDensity` | Texels of the base texture per metre: blue 16, green 256, red 4096 |
| `TextureStreaming` | The loaded mip level of a [streamed texture](TEXTURE_STREAMING.md) against the one the pixel needs: green equal, yellow to red blurred, cyan to blue finer than seen. Grey for a texture that stays whole |
| `LightmapDensity` | Texels of the baked lightmap per metre: blue 1, red 128 |
| `MeshLod` | The [level of detail](MODELS.md#levels-of-detail) of each mesh: blue for the full mesh, then cyan, green, yellow and red for the fourth and simpler ones. Grey for a mesh without levels |

Grey in `MipLevel`, `TexelDensity` and `LightmapDensity` means that the surface has no texture or lightmap. A material with a shader of its own is grey in `MipLevel` and `TexelDensity` too, because no single texture stands for it.

## Turn one on

From a script, for the whole scene or for one view:

```csharp
Scene.Rendering.DebugView = DebugView.Overdraw;
Scene.Views[1].DebugView = DebugView.Lit; // This view keeps its picture; null follows the scene.
```

Scenes do not save the setting, so a game never ships with one by accident. [`DebugViewDemo`](../samples/Sandbox/Scenes/DebugViewDemo.cs) in the Sandbox's lighting scene steps through all of them with **U** and **Y**, and **X** adds a corner view that stays lit.

For a single run, `--debug-view overdraw` works for the Sandbox and for `play` and `edit` of the editor. It wins over the scene and its views, except in the editor, where it sets the scene view only. `render_capture` takes `"debugView"`, where `Lit` overrides a view that a script sets, together with any of its [cameras and angles](EDITOR.md#capture-pictures-of-a-scene). Upper and lower case and dashes do not matter: `lit-wireframe` is `LitWireframe`. For the scene view, see [Choose what the scene view shows](EDITOR.md#choose-what-the-scene-view-shows).

## What to know when you read them

- The views that show a value skip the sky, clouds, liquids, outlines, lens effects, custom post passes, exposure, bloom and tone mapping. A roughness of 0.5 reads 128 in a screenshot. `LitWireframe` and `LightingOnly` keep them, because they are lit pictures.
- Particles, trails, flames, rain and electric arcs show only in `Overdraw`, `Lit`, `LitWireframe` and `LightingOnly`.
- Transparent surfaces blend their value with what is behind them, sorted by distance also in a scene with [weighted blended transparency](TRANSPARENCY.md). `Lit` and `LitWireframe` show the average.
- `MotionVectors` covers opaque surfaces, which are the ones motion blur reads.
- `MipLevel` is computed from the texture coordinates. Anisotropic filtering can read a sharper mip on a surface seen at a low angle.
- `Overdraw` counts the layers that pass the depth test, in the order the scene draws them.
- Planar mirrors draw as plain surfaces in the views that show a value.
- Wireframes need a GPU that can draw triangle edges, as every desktop GPU does. Without it they show the lit scene and log a warning.

## Cost

The lit picture pays nothing. The views are variants of the scene's own pipelines, chosen by a shader constant that the driver removes from the lit ones. A variant is built the first time it is drawn, so the first frame of a view takes longer.

In the browser some views do nothing: see [Debug views](WEB.md#debug-views) in the web guide.
