# 2D lights and shadows

A **Light 2D** component lights the sprites and tilemaps that have `Lit` on, and a **Shadow caster 2D** component blocks it. Both work in the world's XY plane, on desktop and in the browser.

## Light a scene

1. Turn on **Take lights** on the [sprites](SPRITES.md) and `Lit` on the [tilemap layers](TILEMAPS.md) that should react.
2. Choose **+ Add → Light → 2D global** for the light that is everywhere, then **2D point** for a torch or a lamp.
3. For a night, set **Scene → Sprites → Lit by** to **Lights 2D only**, so the sun and the sky leave the sprites alone.
4. Add a **Shadow caster 2D** to what should cast a shadow.

From a script:

```csharp
Scene.Rendering.SpriteLighting = SpriteLighting.Lights2DOnly;
var torch = Scene.CreateLight2D("Torch", new(3, 2, 0), new()
{
    Color = new(1, 0.6f, 0.25f), Intensity = 2, Radius = 6, ShadowSoftness = 0.25f,
});
var light = App.GetLight2D(torch)!;
light.Settings = light.Settings with { Intensity = 2.4f };

crate.Components = crate.Components! with { ShadowCaster2D = new() };
Scene.Root.Remove(torch);
```

`node.Components = node.Components with { Light2D = ... }` adds, changes or, with null, removes the component on any node. Move the node to move the light.

## Light settings

| Setting | Effect |
| --- | --- |
| `Type` | `Point` is a disc, `Spot` a cone along the node's +X, `Global` the same light everywhere, `Freeform` a polygon, `Sprite` the shape and colours of an image |
| `Color`, `Intensity` | A white light of intensity 1 shows a sprite in its own colours |
| `Blend` | `Multiply` lights the sprite: its colour times the light. `Additive` adds the light's own colour over the sprite, like haze |
| `Radius`, `InnerRadius` | Where a point or spot light ends, and its fully lit part, in world units. For a freeform light, `Radius` is how far it spreads outside the polygon |
| `Falloff` | 1 fades evenly; higher values keep the light closer to the centre |
| `InnerAngle`, `OuterAngle` | Half-angles of a spot light: radians in scripts, degrees in the inspector |
| `Height` | How far the light is in front of the sprites, for their normal maps. A low light brings the relief out. A sprite without a normal map looks the same at any height |
| `Points` | The 3 to 64 corners of a freeform light in the node's space |
| `Cookie`, `Region`, `PixelsPerUnit` | The image of a sprite light, one of its regions, and its size. `App.GetLight2D(node).Cookie` takes a `Texture` the script owns |
| `SortingLayers` | The sorting layers the light reaches. Null reaches all of them |
| `CastShadows`, `ShadowStrength` | Whether casters block the light, and how much of it they take away |
| `ShadowSoftness` | The radius of the light source, **Light size** in the inspector. Shadows are sharp at the caster and soften with the distance. 0 keeps a sharp edge |

An ambient light per sorting layer is one global light for each layer. Lights that reach the same sprite add up.

## Shadow casters

`Shape` chooses the outline:

- `Sprite` follows the opaque pixels of the node's sprite, with its region, flips and pivot, or the bent images of its [Sprite rig](SPRITE_RIGS.md). `AlphaThreshold` says what counts as opaque, and `Tolerance` how many pixels the outline may leave the edge to have fewer corners. A sliced or tiled sprite casts its rectangle.
- `Tilemap` uses the solid tiles of the layers with `Collision` on. Neighbouring tiles join, so a floor is a few long edges per chunk of 32 x 32 tiles, and an edit rebuilds only its chunk.
- `Polygon` uses `Points`, 3 to 256 corners in the node's space. It can be concave.

With `SelfShadow` off, light passes over the caster and the shadow starts behind it, so the sprite that casts stays lit. With it on, the inside is in shadow too. `SortingLayers` names the layers the shadow falls on. A light inside a caster is blocked by its sides.

An animated sprite gets a new outline for each frame. `App.GetShadowCaster2D(node).Outline` reads the outline, and `Refresh()` traces it again after a script has drawn on the texture.

## With the scene's lights

- A lit sprite takes the scene's ambient light, sun, point, spot and area lights with their 3D shadows, plus the 2D lights that reach its sorting layer. The two sums add up.
- `Scene.Rendering.SpriteLighting = Lights2DOnly` leaves the scene's lights out for sprites and tilemaps. A layer that no 2D light reaches is then black. Meshes keep the scene's lights.
- A 2D light never lights a mesh. A 2D caster blocks only 2D lights, and the 3D shadow maps only the scene's lights.
- An unlit sprite ignores both.

## Sprites that glow

- `Sprite.Emission` is light the sprite gives off in the dark too, multiplied by `EmissionMap` (or by the sprite's own colours). Above 1 it glows with bloom. It lights nothing around it: add a Light 2D for that. A lit sprite that no light reaches shows its emission alone.
- `Sprite.Blend = Additive` adds the sprite to the picture, for flames, beams and halos.

## In the editor

A selected light shows its reach and a selected caster its outline. For a freeform light or a polygon caster, tick **Edit in the scene view**: drag a corner to move it, drag the middle of an edge to add one, and double-click a corner to remove it. A drag is one undo step, and **Esc** cancels it. **Turn into a polygon** copies the largest outline traced from a sprite so you can edit it. A polygon takes up to 256 corners: raise **Tolerance** for an outline that has more.

| CLI and MCP | Use |
| --- | --- |
| `node_add` with `primitive` `2D point light`, `2D spot light`, `2D global light`, `2D freeform light` or `2D sprite light` | Add a light |
| `component_set` with `light2D` or `shadowCaster2D` | Add or change a component |
| `presentation_set` with `spriteLighting` | `SceneAndLights2D` or `Lights2DOnly` |

## Cost and limits

Each light with shadows gets a row of a shadow map that holds, for 2,048 directions, how far the first caster is. A sprite's pixel searches that row for what covers the light source. The GPU time therefore grows with the pixels under each light, and little with the casters.

In the Sandbox `2d` scene, **N** then **Y** puts 64 lights with shadows and 2,000 casters in view. On an Intel Core i5-13600KF with an RTX 3060, in a Release build at 1280 x 720 without VSync, over three runs:

| | Median frame | GPU frame | GPU shadow map | CPU cull and batch |
| --- | --- | --- | --- | --- |
| Night level, 9 lights | 1.5 ms | 1.4 ms | 0.01 ms | 0.24 to 0.28 ms |
| 64 lights, 2,000 casters | 6.4 to 6.6 ms | 6.2 to 6.4 ms | 0.28 to 0.38 ms | 2.0 to 2.5 ms |

`RenderStats.Lights2D` and `RenderStats.ShadowEdges2D` count the lights and the edges of the last frame.

- A view draws up to 256 lights and uses up to 256 rows of the shadow map. A light needs one row for each different set of casters that its layers see. Lights beyond the rows shine without shadows, with one warning in the log.
- Lights and casters can tell apart up to 24 groups of sorting layers.
- Sprite lights share the 32 layers of the light images with the cookies of spot and area lights, at 256 x 256 pixels each.
- Lights and casters are flat: rotate them only about Z. Their Z position does not matter.

## In the browser

The components, the settings and the script API are the same, and the lights, the outlines and the shadow edges come from the same code. What differs:

- The light images have 8 layers instead of 32.
- An export may shrink a sprite's image (`WebAssetSize`), so its traced outline can be coarser.
- A [view with a target](WEB.md) draws no sprites in the browser, so it shows no 2D lights either.
- There is no `RenderStats`.

## Example

`NightLevelStation` (`samples/Sandbox/Scenes/NightLevelStation.cs`) builds a tile level at night from a `Behaviour`. In the Sandbox `2d` scene, **N** opens it, **J** makes the shadows sharp, **K** shades the statue itself, **R** puts the torches out, **I** lets the scene's lights in and **Y** adds the 64 lights and 2,000 casters. In the web sample, **8** builds a small one.
