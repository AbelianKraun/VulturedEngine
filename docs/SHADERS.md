# Custom shaders

A **shader asset** is a GLSL file that says what the surface of a material looks like. You write one function. The engine adds its lighting, shadows, fog, instancing and skinning, and the inspector shows the parameters you declare.

## Make one

In the **Assets** tab choose **New**, then **Shader**. You get `Name.shader.glsl` and its twin for the browser, `Name.shader.wgsl`. Select the shader and choose **Create material**, or pick it as **Custom shader** in a material or a **Surface material** component.

```glsl
#pragma parameter float amount = 0.4 range(0, 1)
#pragma parameter color glow = (6, 1.2, 0.1, 1)
#pragma parameter texture pattern

void surface(inout SurfaceInput i, inout SurfaceOutput o) {
    float left = texture(pattern, i.uv).r - parameters.amount;
    o.alpha = left > 0.0 ? 1.0 : 0.0;
    o.emissive += parameters.glow.rgb * (1.0 - smoothstep(0.0, 0.06, left));
}
```

The Sandbox has a dissolve, a hologram and a wobble in `samples/Sandbox/Assets/Shaders`. Run the `materials` scene and press **9** to see them.

### Parameters

A line `#pragma parameter <type> <name> = <default> range(<lowest>, <highest>)` declares one. The default and the range are optional.

| Type | In the shader | Default |
| --- | --- | --- |
| `float` | `parameters.name` | `0.5`. With a `range` the inspector shows a slider |
| `vec2`, `vec3`, `vec4` | `parameters.name` | `(0, 1, 0)` |
| `color` | `parameters.name`, a linear `vec4` | `(1, 0.5, 0.2)` or with an alpha. Values above 1 glow |
| `toggle` | `parameters.name`, a `bool` | `true` or `false` |
| `texture` | `texture(name, uv)` | White. Four at most. The import settings of the image decide how it is read: set **Color space** to linear for a mask or noise |

Two more lines change the mode:

- `#pragma unlit` draws `o.albedo + o.emissive` without lights or shadows. Fog still applies.
- `#pragma bounds 0.5` says how many metres `vertexOffset` can push the mesh out, so that it is not culled at the edge of the screen.

### The surface function

`o` starts with what the material would draw, so a shader changes only what it needs.

| `SurfaceInput i` | |
| --- | --- |
| `uv` | The material's UV transform is applied |
| `worldPosition`, `worldNormal`, `worldTangent` | In metres, and unit vectors |
| `viewDirection` | From the surface to the camera |
| `color` | The mesh's vertex color, white without one. `o.albedo` and `o.alpha` already have it |

| `SurfaceOutput o` | |
| --- | --- |
| `albedo`, `emissive` | Linear colours |
| `normal` | In tangent space. `(0, 0, 1)` is the mesh's own |
| `metallic`, `roughness`, `occlusion` | 0 to 1 |
| `alpha` | With alpha mode Mask, what is below the cutoff is a hole, also in the shadow. With Blend, how opaque the surface is |

`shaderTime` is the time in seconds.

### The vertex stage

Both functions are optional and take a `VertexInput` with `position`, `normal`, `uv` and `tangent`, in the object's own space and after skinning.

```glsl
vec3 vertexOffset(VertexInput i) { return i.normal * sin(shaderTime + i.position.y) * 0.1; }
vec2 vertexUv(VertexInput i, vec2 uv) { return uv + vec2(0.0, shaderTime * 0.1); }
```

The shadow follows the offset. The whole file is also compiled for the vertex stage when it has one of these functions. Put functions that only a fragment can call, such as `dFdx`, between `#ifdef CUSTOM_FRAGMENT` and `#endif`.

## Set the values

A value comes from the first of these that sets it: the object, the material instance, its parents, the shader's default. Each parameter follows its parent on its own.

- **On a material**, edit the rows under **Custom shader**. An instance has a checkbox on each row.
- **On one object**, open **Material overrides** in its **Mesh renderer** and tick the parameter.

```csharp
var burning = App.CreateShaderMaterial("Shaders/dissolve.shader.glsl", Vector4.One);
burning.AlphaMode = AlphaMode.Mask;
burning.Parameters!.SetFloat("amount", 0.3f);          // every object with this material
App.SetShaderParameter(Node, "amount", 0.8f);          // this object only
App.SetShaderParameter(Node, "glow", new Vector4(0, 2, 6, 1));
var drawn = App.GetShaderParameter(Node, "amount");    // the value it draws with
App.ResetShaderParameter(Node, "amount");              // the material's again

var calm = App.CreateMaterialInstance(burning);
calm.Parameters!.SetFloat("amount", 0.1f);
calm.Parameters.Reset("amount");
```

`Material.Parameters` is null for a material without a custom shader. `Parameters.Definitions` lists what the shader declares. A name the shader does not declare logs a warning once.

From the CLI or MCP, `shader_create` writes a starter, `shader_inspect` compiles a shader and returns its parameters and errors, and `material_asset_write` takes `"settings":{"shader":"Shaders/dissolve.shader.glsl","shaderParameters":{"amount":0.3,"glow":{"x":6,"y":1,"z":0,"w":1}}}`.

## Errors and reload

Save the file and it reloads, in the scene view and in Play. Values keep their names, so a parameter you add or remove does not disturb the others.

When a shader does not compile, its objects draw a magenta and black checker. **Problems** and the inspector show each error with its line, and a click opens it. Fix the file and the objects come back. A shader with an error does not block Play.

## In the browser

WebGPU reads WGSL, and nothing the engine ships turns GLSL into WGSL. Write the same functions in `Name.shader.wgsl`, beside the GLSL file. The parameters, their defaults and the `#pragma` lines come from the GLSL file, so the twin does not repeat them.

```wgsl
fn vertexOffset(i: VertexInput) -> vec3f { return i.normal * sin(shaderTime() + i.position.y) * 0.1; }
fn vertexUv(i: VertexInput, uv: vec2f) -> vec2f { return uv + vec2f(0.0, shaderTime() * 0.1); }
fn surface(i: ptr<function, SurfaceInput>, o: ptr<function, SurfaceOutput>) {
    let left = textureSample(pattern, patternSampler, (*i).uv).r - parameters.amount;
    (*o).alpha = select(0.0, 1.0, left > 0.0);
}
```

- A texture parameter `name` comes with `nameSampler`. A toggle is a `u32`: write `parameters.name != 0u`. `shaderTime()` is a function.
- Without a twin the browser draws the plain surface of the material, and the build report names the shader and the file to write.
- The export checks that the twin has the same functions with the right types, that its brackets match and that it declares no bindings. The full check is the browser's own compiler. An error there is logged with the twin's line, and the object draws the checker.
- The browser compiles a shader when an object first needs it, about a second for each on an RTX 3060. The object appears when its shader is ready.
- A surface with a custom shader does not draw Dynamic layers, a toon ramp texture, height relief or triplanar mapping in the browser.

## Exports

An export compiles the shaders of every scene, prefab, script and material it packs, and the surface graphs. The player loads the result and never compiles them.

- A shader that does not compile stops the export with its file and line.
- Compiled shaders are kept by content in the project's `Library`. A shader that did not change is not compiled again.
- The desktop player leaves out the native GLSL compiler, 7 MB, when nothing needs it. It stays, with a note in the build report, when a script calls `App.CreateGraphMaterial`, `CreateCustomMaterial` or `CreateCustomPostPass`, which compile text the export cannot know.
- A shader named only by a text a script builds at run time is not found. Add it to `build.extraAssets`.

On an RTX 3060, a game with three shaders and one graph starts and draws its first frame in 3.4 s with cooked shaders and 5.7 s without (median of 8 runs each, driver cache warm).

## Limits

- Ray-traced reflections and the inverted-hull outline draw the base material, without the shader.
- Objects draw in one instanced call when they share the shader's values. Each different set of values is a call of its own.
- Triplanar mapping does not reach a custom shader: `i.uv` is always the mesh's.
- Clear coat, sheen, anisotropy, iridescence, transmission and subsurface scattering do not reach a custom shader.
- A material has a custom shader or a surface graph. With both, the shader draws.
