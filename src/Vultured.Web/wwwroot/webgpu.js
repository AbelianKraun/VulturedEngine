import { createFrameCapture } from "./frames.js";
import { webGpuProblem } from "./page.js";

const msPerNanosecond = 1e-6;
// The Frame struct of mesh.wgsl, followed by its 16 lights and the waters that throw light patterns (GpuUnderwater).
const frameBytes = 1376 + 16 * 128 + 784;
// Frame.light_masks.w (the channels that cast the sun's shadow) and DrawData.layers.w (a surface's light channels), as uint indices.
const sunShadowChannelsWord = 127;
const lightChannelsWord = 47;
// WeatherRendering.DepthSize: the precipitation occlusion map, drawn while rain, snow, wetness or snow cover is above zero.
const weatherSize = 512;
// CloudShadowMap.Size, and the float index of cloud_shadow.x (the shadows' strength) in the frame, zero while they are off.
const cloudShadowSize = 512;
const cloudShadowFloat = 128;
// The float index of weather_volume.y (the map's depth range) in the frame, zero while the weather leaves surfaces dry.
const weatherRangeFloat = 101;
// FogMath.Slices: the depth of the froxel grid, with one more slice for the integrated near plane.
const fogSlices = 48;
const fogUniformBytes = 1168;
// WebGpuRenderer.LightImageSize, LightImageLayers and LightCubeSlots: spot cookies and area-light images one layer each,
// then the point cookie cubes six layers each.
const lightImageSize = 256;
const lightImageLayers = 8 + 4 * 6;
// WebGpuRenderer.DecalImageSize and DecalImageLayers: the albedo layers, then as many normal map layers.
const decalImageSize = 128;
const decalImageLayers = 2 * 32;
// DecalBatcher.TileCount: each tile's first and one-past-last index, before the decal indices.
const decalTileHeaderBytes = 32 * 18 * 2 * 4;
// DecalBatcher.GpuDecal.
const decalBytes = 144;
const ltcSize = 64;
const hdrFormat = "rgba16float";
// PostUniforms.BloomLevels: the bloom chain halves the HDR image this many times.
const bloomLevels = 5;
// Uniform slots of the post chain, one per pass, at WebGPU's uniform offset alignment.
const postSlot = 256;
// Bloom down and up, the bloom added to HDR, tone mapping, FXAA, then the sun mask, god rays and lens flare.
const postPasses = 2 * bloomLevels + 4;
const sunPostSlot = 2 * bloomLevels + 1;
const depthFormat = "depth32float";
// WaterDraw in WebGpuRenderer.Water.cs, the 128 x 128 ripple grid of water_ripple.comp.
const waterUniformBytes = 128;
// WaterSurfaceUniforms.View.X as a float index: above zero for the water the camera is in.
const waterViewFloat = 28;
const rippleBytes = 128 * 128 * 8;
const rippleGroups = 128 / 8;
// CloudNoise.ShapeSize and DetailSize with their Worley cells, and CloudConstants (cloud_history.glsl).
const cloudNoise = [{ size: 128, cells: 16, shape: 1 }, { size: 32, cells: 8, shape: 0 }];
const cloudUniformBytes = 96;
const cloudHistoryValidFloat = 19;
// IblMaps.EnvironmentSize, PrefilterSize with its eight roughness mips, IrradianceSize and BrdfSize.
const environmentSize = 256;
const prefilterSize = 128;
const prefilterMips = 8;
const irradianceSize = 32;
const brdfSize = 128;
// ScreenSpaceHistory.Uniforms, and the most HDR history mips the reflections blur through (ScreenSpacePasses).
const screenUniformBytes = 240;
const reflectionHdrMips = 7;
// The float index of the frame's screen_space vector.
const frameScreenSpaceFloat = 120;
const identity = new Float32Array([1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1]);

const srgbToLinear = value => value <= 0.04045 ? value / 12.92 : ((value + 0.055) / 1.055) ** 2.4;
const linearToSrgb = value => value <= 0.0031308 ? 12.92 * value : 1.055 * value ** (1 / 2.4) - 0.055;
const linearBytes = Float32Array.from({ length: 256 }, (_, value) => srgbToLinear(value / 255));

export function nextMip(source, width, height, srgb) {
    const w = Math.max(1, width >> 1);
    const h = Math.max(1, height >> 1);
    const rgba = new Uint8Array(w * h * 4);
    for (let y = 0; y < h; y++) {
        const firstY = Math.floor(y * height / h);
        const endY = Math.floor((y + 1) * height / h);
        for (let x = 0; x < w; x++) {
            const firstX = Math.floor(x * width / w);
            const endX = Math.floor((x + 1) * width / w);
            const count = (endX - firstX) * (endY - firstY);
            for (let c = 0; c < 4; c++) {
                const linear = srgb && c < 3;
                let sum = 0;
                for (let sy = firstY; sy < endY; sy++) {
                    for (let sx = firstX; sx < endX; sx++) {
                        const value = source[(sy * width + sx) * 4 + c];
                        sum += linear ? linearBytes[value] : value;
                    }
                }
                rgba[(y * w + x) * 4 + c] = Math.round(linear ? 255 * linearToSrgb(sum / count) : sum / count);
            }
        }
    }
    return { width: w, height: h, rgba };
}

// The average colour of the transparent layers over the scene, by how much of it they cover (weighted_transparency.frag).
const weightedComposite = `
@group(0) @binding(0) var layer_colors: texture_2d<f32>;
@group(0) @binding(1) var layer_weights: texture_2d<f32>;
@vertex fn corner(@builtin(vertex_index) i: u32) -> @builtin(position) vec4f {
    return vec4f(select(-1.0, 3.0, i == 1u), select(-1.0, 3.0, i == 2u), 0, 1);
}
@fragment fn average(@builtin(position) position: vec4f) -> @location(0) vec4f {
    let pixel = vec2i(position.xy);
    let sum = textureLoad(layer_colors, pixel, 0);
    if sum.a >= 1.0 { discard; }
    return vec4f(sum.rgb / max(textureLoad(layer_weights, pixel, 0).r, 1e-7), 1.0 - sum.a);
}
`;

// Canvas2D: logical units from the top left to clip space; sRGB vertex colours become linear for blending.
const canvasCode = `
struct Transform { scale: vec2f, translate: vec2f };
struct Out { @builtin(position) clip: vec4f, @location(0) uv: vec2f, @location(1) color: vec4f };
@group(0) @binding(0) var<uniform> transform: Transform;
@group(0) @binding(1) var atlas: texture_2d<f32>;
@group(0) @binding(2) var atlas_sampler: sampler;
@vertex fn canvas_vertex(@location(0) position: vec2f, @location(1) uv: vec2f, @location(2) color: vec4f) -> Out {
    let c = color.rgb;
    let linear = select(c / 12.92, pow((c + 0.055) / 1.055, vec3f(2.4)), c > vec3f(0.04045));
    return Out(vec4f(position * transform.scale + transform.translate, 0, 1), uv, vec4f(linear, color.a));
}
@fragment fn canvas_fragment(input: Out) -> @location(0) vec4f {
    return input.color * textureSample(atlas, atlas_sampler, input.uv);
}

// Canvas2D.DrawBlurredBackground: image_blur.frag. Mode 0 is one axis of a Gaussian of radius values.z, 1 the dual Kawase
// downsample and 2 its upsample, at offset values.z in source texels. Works on the sRGB picture through sRGB views.
struct Blur { values: vec4f };
struct BlurOut { @builtin(position) clip: vec4f, @location(0) uv: vec2f };
override blur_mode: i32 = 0;
@group(0) @binding(0) var<uniform> blur: Blur;
@group(0) @binding(1) var blur_source: texture_2d<f32>;
@group(0) @binding(2) var blur_sampler: sampler;
@vertex fn blur_vertex(@builtin(vertex_index) index: u32) -> BlurOut {
    let corner = vec2f(f32((index << 1u) & 2u), f32(index & 2u));
    return BlurOut(vec4f(corner * 2 - 1, 0, 1), vec2f(corner.x, 1 - corner.y));
}
fn blur_tap(uv: vec2f) -> vec4f { return textureSampleLevel(blur_source, blur_sampler, uv, 0); }
@fragment fn blur_fragment(input: BlurOut) -> @location(0) vec4f {
    let uv = input.uv;
    let texel = 1 / vec2f(textureDimensions(blur_source));
    let center = blur_tap(uv);
    let v = blur.values;
    if (blur_mode == 0) {
        let sigma = max(0.5, v.z / 3);
        var total = 1.0;
        var sum = center;
        for (var i = 1; i <= i32(ceil(v.z)); i++) {
            let weight = exp(-0.5 * pow(f32(i) / sigma, 2)) * clamp(v.z + 1 - f32(i), 0, 1);
            let step = f32(i) * texel * v.xy;
            sum += weight * (blur_tap(uv - step) + blur_tap(uv + step));
            total += 2 * weight;
        }
        return sum / total;
    }
    let d = texel * v.z;
    let diagonal = blur_tap(uv + d) + blur_tap(uv - d) + blur_tap(uv + vec2f(d.x, -d.y)) + blur_tap(uv + vec2f(-d.x, d.y));
    if (blur_mode == 1) { return (4 * center + diagonal) / 8; }
    let axial = blur_tap(uv + vec2f(2 * d.x, 0)) + blur_tap(uv - vec2f(2 * d.x, 0))
              + blur_tap(uv + vec2f(0, 2 * d.y)) + blur_tap(uv - vec2f(0, 2 * d.y));
    return (axial + 2 * diagonal) / 12;
}
// canvas_straight.frag: blending leaves the colour multiplied by the alpha, and materials take it without.
@fragment fn straight_fragment(input: BlurOut) -> @location(0) vec4f {
    let color = blur_tap(input.uv);
    return vec4f(select(vec3f(0), min(color.rgb / color.a, vec3f(1)), color.a > 0), color.a);
}
// One mip level from the one above it.
@fragment fn half_fragment(input: BlurOut) -> @location(0) vec4f { return blur_tap(input.uv); }`;

/** The largest area of the source's shape in the middle of the target. A pixel of rounding is no bar, as on desktop. */
export function fitInside(sourceWidth, sourceHeight, width, height) {
    const [wide, high] = [height * sourceWidth / sourceHeight, width * sourceHeight / sourceWidth];
    if (Math.abs(wide - width) <= 2 || Math.abs(high - height) <= 2) return [0, 0, width, height];
    const [fitWidth, fitHeight] = wide < width ? [Math.round(wide), height] : [width, Math.round(high)];
    return [Math.floor((width - fitWidth) / 2), Math.floor((height - fitHeight) / 2), fitWidth, fitHeight];
}

export async function createRenderer(canvas, code, videos, reportError, profile, taps = []) {
    const adapter = await navigator.gpu?.requestAdapter();
    // Opaque surfaces sample 25 textures: 16 frame-wide (shadows, ground marks, cloud shadows, light images, fog, LTC, weather, cloud noise, image-based
    // lighting, reflection probes, screen-space AO and reflections, decal images), 5 material maps, the height map and toon
    // ramp, and the 2 arrays of Dynamic layers, nine above WebGPU's default per-stage limit.
    const sampledTextures = 25;
    const problem = webGpuProblem({
        secure: isSecureContext, gpu: navigator.gpu, adapter,
        sampledTextures: adapter?.limits.maxSampledTexturesPerShaderStage, needed: sampledTextures,
    });
    if (problem) throw new Error(problem);
    const timed = profile && adapter.features.has("timestamp-query");
    // The desktop build's BC7 and BC5 textures upload as they are wherever the adapter samples BC formats.
    const blockCompression = adapter.features.has("texture-compression-bc");
    const device = await adapter.requestDevice({
        requiredFeatures: [...(timed ? ["timestamp-query"] : []), ...(blockCompression ? ["texture-compression-bc"] : [])],
        requiredLimits: { maxSampledTexturesPerShaderStage: sampledTextures },
    });
    const context = canvas.getContext("webgpu");
    if (!context) throw new Error("Could not create the WebGPU canvas.");
    const format = navigator.gpu.getPreferredCanvasFormat();
    // Canvas2D blends in linear light through an sRGB view of the swapchain, as the desktop sRGB swapchain does.
    const overlayFormat = `${format}-srgb`;
    context.configure({
        device, format, alphaMode: "opaque", viewFormats: [overlayFormat],
        usage: GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.COPY_SRC | GPUTextureUsage.TEXTURE_BINDING,
    });
    device.addEventListener("uncapturederror", event => reportError(event.error));

    const shader = device.createShaderModule({ label: "Vultured Web lighting", code });
    const compilation = await shader.getCompilationInfo();
    const errors = compilation.messages.filter(message => message.type === "error");
    if (errors.length) throw new Error(errors.map(message => `WGSL line ${message.lineNum}: ${message.message}`).join("\n"));
    const vertex = GPUShaderStage.VERTEX;
    const fragment = GPUShaderStage.FRAGMENT;
    const compute = GPUShaderStage.COMPUTE;
    const uniform = { binding: 0, visibility: vertex | fragment | compute, buffer: { type: "uniform" } };
    const makeLayout = entries => device.createBindGroupLayout({ entries });
    // The sun shadow map and the light images, read by surfaces and by the fog inject pass.
    const lightingEntries = visibility => [
        uniform,
        { binding: 1, visibility, texture: { sampleType: "depth" } },
        { binding: 2, visibility, sampler: { type: "comparison" } },
        { binding: 6, visibility, texture: { viewDimension: "2d-array" } },
        { binding: 7, visibility, sampler: {} },
        { binding: 24, visibility, texture: { viewDimension: "cube" } },
        { binding: 42, visibility, texture: {} },
        { binding: 41, visibility, buffer: { type: "read-only-storage" } },
    ];
    const frameLayout = makeLayout([
        ...lightingEntries(fragment),
        { binding: 4, visibility: fragment, texture: { viewDimension: "3d" } },
        { binding: 5, visibility: fragment, sampler: {} },
        { binding: 8, visibility: fragment, texture: { viewDimension: "2d-array" } },
        { binding: 9, visibility: fragment, sampler: {} },
        { binding: 16, visibility: vertex | fragment, texture: { sampleType: "depth" } },
        { binding: 17, visibility: fragment, buffer: { type: "read-only-storage" } },
        { binding: 28, visibility: fragment, buffer: { type: "read-only-storage" } },
        // The surface graphs' node table (SurfaceGraph.Pack).
        { binding: 32, visibility: fragment, buffer: { type: "read-only-storage" } },
        { binding: 29, visibility: fragment, texture: { viewDimension: "2d-array" } },
        { binding: 3, visibility: fragment, sampler: {} },
        { binding: 18, visibility: fragment, texture: { viewDimension: "3d" } },
        { binding: 19, visibility: fragment, texture: { viewDimension: "3d" } },
        { binding: 23, visibility: fragment, texture: { viewDimension: "cube" } },
        { binding: 25, visibility: fragment, texture: {} },
        { binding: 33, visibility: fragment, buffer: { type: "uniform" } },
        { binding: 34, visibility: fragment, texture: { viewDimension: "cube-array" } },
        { binding: 26, visibility: fragment, texture: { sampleType: "unfilterable-float" } },
        { binding: 27, visibility: fragment, texture: { sampleType: "unfilterable-float" } },
        { binding: 43, visibility: fragment, texture: {} },
    ]);
    const lightingLayout = makeLayout(lightingEntries(compute));
    // Draws the map at binding 42, so it cannot bind the frame's group.
    const cloudShadowLayout = makeLayout([
        uniform,
        { binding: 3, visibility: fragment, sampler: {} },
        { binding: 18, visibility: fragment, texture: { viewDimension: "3d" } },
        { binding: 19, visibility: fragment, texture: { viewDimension: "3d" } },
    ]);
    const fogStorage = { access: "write-only", format: "rgba16float", viewDimension: "3d" };
    const injectLayout = makeLayout([
        { binding: 10, visibility: compute, storageTexture: fogStorage },
        { binding: 11, visibility: compute, texture: { viewDimension: "3d" } },
        { binding: 12, visibility: compute, buffer: { type: "uniform" } },
        { binding: 13, visibility: compute, sampler: {} },
    ]);
    const integrateLayout = makeLayout([
        { binding: 14, visibility: compute, texture: { viewDimension: "3d" } },
        { binding: 15, visibility: compute, storageTexture: fogStorage },
    ]);
    const globalLayout = makeLayout([uniform]);
    const postLayout = makeLayout([
        { binding: 20, visibility: fragment, buffer: { type: "uniform" } },
        { binding: 21, visibility: fragment, texture: {} },
        { binding: 22, visibility: fragment, sampler: {} },
    ]);
    // The tone map pass reads all of PostUniforms and the colour table.
    const toneLayout = makeLayout([
        { binding: 21, visibility: fragment, texture: {} },
        { binding: 22, visibility: fragment, sampler: {} },
        { binding: 23, visibility: fragment, texture: {} },
        { binding: 25, visibility: fragment, buffer: { type: "uniform" } },
    ]);
    const drawLayout = makeLayout([
        uniform,
        ...[1, 2, 3, 4, 5].map(binding => ({ binding, visibility: fragment, texture: {} })),
        { binding: 6, visibility: fragment, sampler: {} },
        // The sampler of each map above and of the height map, which follow their textures.
        ...[140, 141, 142, 143, 144, 145].map(binding => ({ binding, visibility: fragment, sampler: {} })),
        // The height map of parallax relief and the toon ramp.
        { binding: 8, visibility: fragment, texture: {} },
        { binding: 9, visibility: fragment, texture: {} },
        { binding: 7, visibility: vertex, buffer: { type: "read-only-storage" } },
        // Dynamic layers: values and per-vertex UVs, the layer textures and the tiled textures, each as an array.
        { binding: 120, visibility: vertex | fragment, buffer: { type: "read-only-storage" } },
        { binding: 121, visibility: fragment, texture: { viewDimension: "2d-array" } },
        { binding: 122, visibility: fragment, texture: { viewDimension: "2d-array" } },
    ]);
    // A custom shader's draws: its parameters, then up to four textures and their samplers, in place of the height map, the
    // toon ramp and the Dynamic layers, so that a surface stays within the limits above.
    const customTextures = 4;
    const customDrawLayout = makeLayout([
        uniform,
        ...[1, 2, 3, 4, 5].map(binding => ({ binding, visibility: fragment, texture: {} })),
        ...[140, 141, 142, 143, 144].map(binding => ({ binding, visibility: fragment, sampler: {} })),
        { binding: 7, visibility: vertex, buffer: { type: "read-only-storage" } },
        { binding: 120, visibility: vertex, buffer: { type: "read-only-storage" } },
        { binding: 160, visibility: vertex | fragment, buffer: { type: "uniform" } },
        ...Array.from({ length: customTextures }, (_, i) => [
            { binding: 161 + i, visibility: fragment, texture: {} },
            { binding: 161 + customTextures + i, visibility: fragment, sampler: {} },
        ]).flat(),
    ]);
    // The terrain's draws: a custom shader's bindings with its settings and texture arrays in the place of the parameters
    // and textures.
    const terrainDrawLayout = makeLayout([
        uniform,
        ...[1, 2, 3, 4, 5].map(binding => ({ binding, visibility: fragment, texture: {} })),
        ...[140, 141, 142, 143, 144].map(binding => ({ binding, visibility: fragment, sampler: {} })),
        { binding: 7, visibility: vertex, buffer: { type: "read-only-storage" } },
        { binding: 120, visibility: vertex, buffer: { type: "read-only-storage" } },
        { binding: 160, visibility: fragment, buffer: { type: "uniform" } },
        ...[161, 163, 164].map(binding => ({ binding, visibility: fragment, texture: { viewDimension: "2d-array" } })),
        { binding: 162, visibility: fragment, texture: { sampleType: "uint" } },
        ...[165, 166].map(binding => ({ binding, visibility: fragment, sampler: {} })),
    ]);
    // Which precipitation a draw is and the view depth it fades against, read while the depth is attached read-only.
    const precipitationLayout = makeLayout([
        { binding: 30, visibility: vertex | fragment, buffer: { type: "uniform" } },
        { binding: 31, visibility: fragment, texture: { sampleType: "depth" } },
    ]);
    // World text: its fog and distance range, and one font's signed distance atlas.
    const worldTextLayout = makeLayout([
        { binding: 110, visibility: fragment, buffer: { type: "uniform" } },
        { binding: 111, visibility: fragment, texture: {} },
        { binding: 112, visibility: fragment, sampler: {} },
    ]);
    // Particles: the camera axes their quads face and the depth they fade against, read while the depth is attached
    // read-only; then one sprite and its sampler.
    const particleLayout = makeLayout([
        { binding: 130, visibility: vertex, buffer: { type: "uniform" } },
        { binding: 131, visibility: fragment, texture: { sampleType: "depth" } },
    ]);
    const particleSpriteLayout = makeLayout([
        { binding: 132, visibility: fragment, texture: {} },
        { binding: 133, visibility: fragment, sampler: {} },
    ]);
    // Sprites: the colours, the normal map and the emission of one batch, each with its sampler.
    const spriteLayout = makeLayout([
        { binding: 134, visibility: fragment, texture: {} },
        { binding: 135, visibility: fragment, sampler: {} },
        { binding: 136, visibility: fragment, texture: {} },
        { binding: 137, visibility: fragment, sampler: {} },
        { binding: 138, visibility: fragment, texture: {} },
        { binding: 139, visibility: fragment, sampler: {} },
        // rect_light names the toon ramp, though a sprite never takes that branch.
        { binding: 9, visibility: fragment, texture: {} },
    ]);
    // The 2D lights, the outlines of the freeform ones and the shadow map (Light2DRenderer).
    const light2DLayout = makeLayout([
        { binding: 150, visibility: fragment, buffer: { type: "read-only-storage" } },
        { binding: 151, visibility: fragment, buffer: { type: "read-only-storage" } },
        { binding: 152, visibility: fragment, texture: { sampleType: "depth" } },
    ]);
    // The parts and bones of the frame's sprite rigs (SpriteSkinBuffers).
    const spriteSkinLayout = makeLayout([{ binding: 153, visibility: vertex, buffer: { type: "read-only-storage" } }]);
    // One water surface: its values and ripple grid, flow and normal maps, the opaque snapshot it refracts, the wave tables.
    const waterLayout = makeLayout([
        { binding: 40, visibility: vertex | fragment, buffer: { type: "uniform" } },
        { binding: 41, visibility: vertex | fragment, buffer: { type: "read-only-storage" } },
        { binding: 42, visibility: fragment, texture: {} },
        { binding: 43, visibility: fragment, texture: {} },
        { binding: 44, visibility: fragment, sampler: {} },
        { binding: 45, visibility: fragment, texture: {} },
        { binding: 46, visibility: fragment, texture: { sampleType: "depth" } },
        { binding: 47, visibility: fragment, sampler: {} },
        { binding: 48, visibility: vertex | fragment, buffer: { type: "uniform" } },
    ]);
    const rippleLayout = makeLayout([
        { binding: 70, visibility: compute, buffer: { type: "read-only-storage" } },
        { binding: 71, visibility: compute, buffer: { type: "storage" } },
        { binding: 72, visibility: compute, buffer: { type: "uniform", hasDynamicOffset: true } },
    ]);
    // The cloud march, its temporal filter and the sky read the history constants, the scene depth, the clouds of one
    // frame and of the previous one, and their distances, which hold floats WebGPU does not filter.
    const cloudLayout = makeLayout([
        { binding: 50, visibility: fragment, buffer: { type: "uniform" } },
        { binding: 51, visibility: fragment, texture: { sampleType: "depth" } },
        { binding: 52, visibility: fragment, texture: {} },
        { binding: 53, visibility: fragment, texture: { sampleType: "unfilterable-float" } },
        { binding: 54, visibility: fragment, texture: {} },
        { binding: 55, visibility: fragment, texture: { sampleType: "unfilterable-float" } },
        { binding: 56, visibility: fragment, sampler: {} },
        { binding: 57, visibility: fragment, sampler: { type: "non-filtering" } },
    ]);
    const noiseLayout = makeLayout([
        { binding: 60, visibility: compute, buffer: { type: "uniform" } },
        { binding: 61, visibility: compute, storageTexture: { access: "write-only", format: "rgba8unorm", viewDimension: "3d" } },
    ]);
    // The face and roughness of one image-based lighting draw, and the cube or mip it reads.
    const iblFace = { binding: 80, visibility: fragment, buffer: { type: "uniform", hasDynamicOffset: true } };
    const iblSampler = { binding: 83, visibility: fragment, sampler: {} };
    const iblFaceLayout = makeLayout([iblFace]);
    const iblCubeLayout = makeLayout([iblFace, { binding: 81, visibility: fragment, texture: { viewDimension: "cube" } }, iblSampler]);
    const iblLevelLayout = makeLayout([iblFace, { binding: 82, visibility: fragment, texture: { viewDimension: "2d-array" } }, iblSampler]);
    const emptyLayout = makeLayout([]);
    // The screen-space passes: their constants, then the images each one reads (ScreenSpacePasses' descriptor sets).
    const screenEntry = (binding, texture) => ({ binding, visibility: fragment, ...(texture ? { texture } : { buffer: { type: "uniform" } }) });
    const unfilterable = { sampleType: "unfilterable-float" };
    const depthTexture = { sampleType: "depth" };
    const screenLayouts = {
        gtao: makeLayout([screenEntry(90), screenEntry(91, depthTexture)]),
        trace: makeLayout([screenEntry(90), screenEntry(91, depthTexture), screenEntry(92, depthTexture), screenEntry(93, unfilterable),
            screenEntry(94, unfilterable), screenEntry(95, {}), { binding: 98, visibility: fragment, sampler: {} }]),
        filter: makeLayout([screenEntry(90), screenEntry(91, depthTexture), screenEntry(92, depthTexture), screenEntry(96, unfilterable),
            screenEntry(97, unfilterable)]),
        upsample: makeLayout([screenEntry(90), screenEntry(91, depthTexture), screenEntry(96, unfilterable)]),
        base: makeLayout([screenEntry(100, depthTexture)]),
        reduce: makeLayout([screenEntry(101, unfilterable)]),
    };
    const pipelineLayout = (...bindGroupLayouts) => device.createPipelineLayout({ bindGroupLayouts });
    const geometryLayout = pipelineLayout(frameLayout, drawLayout);
    const shadowLayout = pipelineLayout(globalLayout, drawLayout);
    const customGeometryLayout = pipelineLayout(frameLayout, customDrawLayout);
    const customShadowLayout = pipelineLayout(globalLayout, customDrawLayout);
    const terrainGeometryLayout = pipelineLayout(frameLayout, terrainDrawLayout);
    const terrainShadowLayout = pipelineLayout(globalLayout, terrainDrawLayout);
    const attributes = [
        ["float32x3", 0], ["float32x3", 12], ["float32x2", 24], ["float32x4", 32],
        ["uint16x4", 52], ["float32x4", 60], ["unorm8x4", 48],
    ].map(([format, offset], shaderLocation) => ({ format, offset, shaderLocation }));
    const buffers = [{ arrayStride: 76, attributes }];
    const blend = {
        color: { srcFactor: "src-alpha", dstFactor: "one-minus-src-alpha" },
        alpha: { srcFactor: "one", dstFactor: "one-minus-src-alpha" },
    };
    // A captured frame counts the triangles of a strip its own way.
    const pipeline = async descriptor => Object.assign(await device.createRenderPipelineAsync(descriptor), { strip: descriptor.primitive?.topology === "triangle-strip" });
    const canvasShader = device.createShaderModule({ label: "Vultured Web Canvas2D", code: canvasCode });
    const canvasLayout = makeLayout([
        { binding: 0, visibility: vertex, buffer: { type: "uniform" } },
        { binding: 1, visibility: fragment, texture: {} },
        { binding: 2, visibility: fragment, sampler: {} },
    ]);
    const canvasVertex = {
        module: canvasShader, entryPoint: "canvas_vertex", buffers: [{
            arrayStride: 20, attributes: [
                { format: "float32x2", offset: 0, shaderLocation: 0 },
                { format: "float32x2", offset: 8, shaderLocation: 1 },
                { format: "unorm8x4", offset: 16, shaderLocation: 2 },
            ],
        }],
    };
    const blurLayout = makeLayout([
        { binding: 0, visibility: fragment, buffer: { type: "uniform" } },
        { binding: 1, visibility: fragment, texture: {} },
        { binding: 2, visibility: fragment, sampler: {} },
    ]);
    const additive = { color: { srcFactor: "one", dstFactor: "one" }, alpha: { srcFactor: "one", dstFactor: "one" } };
    const postPipeline = (entryPoint, targetFormat, targetBlend, layout = postLayout) => pipeline({
        label: `Vultured Web ${entryPoint}`, layout: pipelineLayout(layout),
        vertex: { module: shader, entryPoint: "post_vertex" },
        fragment: { module: shader, entryPoint, targets: [{ format: targetFormat, blend: targetBlend }] },
    });
    // The pipelines of surfaces, for front faces wound each way, from the engine's module or a custom shader's.
    const bothFaces = ["ccw", "cw"];
    // The terrain is solid: no pixel of it is cut out, and its broad slopes need more bias against their own shadow.
    const depthPipelines = (label, entryPoint, module = shader, layout = shadowLayout, faces = bothFaces, solid = false) => Promise.all(faces.map(frontFace => pipeline({
        label, layout,
        vertex: { module, entryPoint, buffers },
        fragment: solid ? undefined : { module, entryPoint: "shadow_fragment", targets: [] },
        primitive: { frontFace, cullMode: "back" },
        depthStencil: { format: depthFormat, depthWriteEnabled: true, depthCompare: "less", depthBias: 1, depthBiasSlopeScale: solid ? 3 : 1 },
    })));
    const surfacePipelines = (blended, module = shader, layout = geometryLayout, faces = bothFaces) => Promise.all(faces.map(frontFace => pipeline({
        label: blended ? "Vultured Web transparent" : "Vultured Web opaque", layout,
        vertex: { module, entryPoint: "vertex_main", buffers },
        fragment: { module, entryPoint: "fragment_main", targets: [{ format: hdrFormat, blend: blended ? blend : undefined }],
            constants: { opaque_pass: blended ? 0 : 1 } },
        primitive: { frontFace, cullMode: "back" },
        depthStencil: { format: depthFormat, depthWriteEnabled: !blended, depthCompare: "less" },
    })));
    // Transparent surfaces that add to the weighted sums: colour adds up, alpha keeps what still shows of the scene.
    const weightedPipelines = (module = shader, layout = geometryLayout, faces = bothFaces) => Promise.all(faces.map(frontFace => pipeline({
        label: "Vultured Web weighted transparency", layout,
        vertex: { module, entryPoint: "vertex_main", buffers },
        fragment: { module, entryPoint: "weighted_fragment", constants: { opaque_pass: 0 }, targets: [
            { format: hdrFormat, blend: { color: additive.color, alpha: { srcFactor: "zero", dstFactor: "one-minus-src-alpha" } } },
            { format: "r16float", blend: additive },
        ] },
        primitive: { frontFace, cullMode: "back" },
        depthStencil: { format: depthFormat, depthWriteEnabled: false, depthCompare: "less" },
    })));
    const weightedLayout = makeLayout([0, 1].map(binding => ({ binding, visibility: fragment, texture: { sampleType: "unfilterable-float" } })));
    const weightedShader = device.createShaderModule({ label: "Vultured Web weighted transparency composite", code: weightedComposite });
    const hullPipelines = (module = shader, layout = geometryLayout, faces = bothFaces) => Promise.all(faces.map(frontFace => pipeline({
        label: "Vultured Web inverted hull outlines", layout,
        vertex: { module, entryPoint: "hull_vertex", buffers },
        fragment: { module, entryPoint: "hull_fragment", targets: [{ format: hdrFormat }] },
        primitive: { frontFace, cullMode: "front" },
        depthStencil: { format: depthFormat, depthWriteEnabled: true, depthCompare: "less" },
    })));
    // The screen prepass: roughness and normals over a depth of its own (ScreenSpacePasses.BeginPrepass).
    const prepassPipelines = (module = shader, layout = geometryLayout, faces = bothFaces) => Promise.all(faces.map(frontFace => pipeline({
        label: "Vultured Web screen prepass", layout,
        vertex: { module, entryPoint: "vertex_main", buffers },
        fragment: { module, entryPoint: "prepass_fragment", targets: [{ format: "rgba8unorm" }] },
        primitive: { frontFace, cullMode: "back" },
        depthStencil: { format: depthFormat, depthWriteEnabled: true, depthCompare: "less" },
    })));
    const [water, underwater, waterRipple, opaque, transparent, weighted, weightedOver, hulls, shadows, weatherShadows, precipitation, sky, cloudMarch, cloudTemporal,
        cloudShadowPipeline, bakeNoise,
        bloomDown, bloomUp, toneMap, fxaa, pixelUpscale, sunMask, godRays, lensFlare, overlay, fogInject, fogIntegrate,
        environmentSky, environmentDownsample, prefilter, irradiance, brdf, prepass, waterPrepass,
        gtao, trace, aoFilter, reflectionFilter, aoUpsample, reflectionUpsample, hizBase, hizReduce, hdrCopy, hdrReduce,
        worldTextDepthTested, worldTextOnTop, particleAlpha, particleAdditive, trailAlpha, trailAdditive,
        light2DShadows, [spriteUnlit, spriteLit], [spriteUnlitAdded, spriteLitAdded],
        spriteSkinAlpha, spriteSkinAdded, ...backdropBlurs] = await Promise.all([
        // Water writes depth over the opaque scene it refracts, unculled as on desktop.
        pipeline({
            label: "Vultured Web water", layout: pipelineLayout(frameLayout, waterLayout),
            vertex: { module: shader, entryPoint: "water_vertex", buffers },
            fragment: { module: shader, entryPoint: "water_fragment", targets: [{ format: hdrFormat }] },
            primitive: { cullMode: "none" },
            depthStencil: { format: depthFormat, depthWriteEnabled: true, depthCompare: "less-equal" },
        }),
        pipeline({
            label: "Vultured Web underwater view", layout: pipelineLayout(frameLayout, waterLayout),
            vertex: { module: shader, entryPoint: "post_vertex" },
            fragment: { module: shader, entryPoint: "underwater_fragment", targets: [{ format: hdrFormat }] },
        }),
        device.createComputePipelineAsync({
            label: "Vultured Web water ripples", layout: pipelineLayout(rippleLayout),
            compute: { module: shader, entryPoint: "water_ripple" },
        }),
        surfacePipelines(false),
        surfacePipelines(true),
        weightedPipelines(),
        pipeline({
            label: "Vultured Web weighted transparency composite", layout: pipelineLayout(weightedLayout),
            vertex: { module: weightedShader, entryPoint: "corner" },
            fragment: { module: weightedShader, entryPoint: "average", targets: [{ format: hdrFormat, blend }] },
        }),
        hullPipelines(),
        depthPipelines("Vultured Web sun shadow", "shadow_vertex"),
        depthPipelines("Vultured Web precipitation occlusion", "weather_vertex"),
        pipeline({
            label: "Vultured Web precipitation", layout: pipelineLayout(frameLayout, precipitationLayout),
            vertex: { module: shader, entryPoint: "precipitation_vertex" },
            fragment: { module: shader, entryPoint: "precipitation_fragment", targets: [{ format: hdrFormat, blend }] },
            primitive: { cullMode: "none" },
            depthStencil: { format: depthFormat, depthWriteEnabled: false, depthCompare: "less" },
        }),
        // The sky fills what the opaque pass left at the far plane.
        pipeline({
            label: "Vultured Web sky", layout: pipelineLayout(frameLayout, cloudLayout),
            vertex: { module: shader, entryPoint: "sky_vertex" },
            fragment: { module: shader, entryPoint: "sky_fragment", targets: [{ format: hdrFormat }] },
            depthStencil: { format: depthFormat, depthWriteEnabled: false, depthCompare: "less-equal" },
        }),
        ...[["cloud_march", [{ format: hdrFormat }, { format: "r32float" }]], ["cloud_temporal", [{ format: hdrFormat }]]]
            .map(([entryPoint, targets]) => pipeline({
                label: `Vultured Web ${entryPoint}`, layout: pipelineLayout(frameLayout, cloudLayout),
                vertex: { module: shader, entryPoint: "post_vertex" },
                fragment: { module: shader, entryPoint, targets },
            })),
        pipeline({
            label: "Vultured Web cloud shadows", layout: pipelineLayout(cloudShadowLayout),
            vertex: { module: shader, entryPoint: "post_vertex" },
            fragment: { module: shader, entryPoint: "cloud_shadow_fragment", targets: [{ format: "r16float" }] },
        }),
        device.createComputePipelineAsync({
            label: "Vultured Web cloud noise", layout: pipelineLayout(noiseLayout),
            compute: { module: shader, entryPoint: "cloud_noise" },
        }),
        postPipeline("bloom_down", hdrFormat),
        postPipeline("bloom_up", hdrFormat, additive),
        // The tone-mapped picture is written through sRGB views, as desktop writes its sRGB swapchain.
        postPipeline("tone_map", overlayFormat, undefined, toneLayout),
        postPipeline("fxaa", overlayFormat),
        postPipeline("pixel_upscale", overlayFormat),
        postPipeline("sun_mask", hdrFormat),
        postPipeline("god_rays", hdrFormat, additive),
        postPipeline("lens_flare", hdrFormat, additive),
        pipeline({
            label: "Vultured Web Canvas2D", layout: pipelineLayout(canvasLayout),
            vertex: canvasVertex,
            fragment: { module: canvasShader, entryPoint: "canvas_fragment", targets: [{ format: overlayFormat, blend }] },
        }),
        ...[["fog_inject", injectLayout], ["fog_integrate", integrateLayout]].map(([entryPoint, layout]) =>
            device.createComputePipelineAsync({
                label: `Vultured Web ${entryPoint}`, layout: pipelineLayout(lightingLayout, layout),
                compute: { module: shader, entryPoint },
            })),
        ...[["env_sky", frameLayout, iblFaceLayout], ["env_downsample", emptyLayout, iblLevelLayout],
            ["ibl_prefilter", emptyLayout, iblCubeLayout], ["ibl_irradiance", emptyLayout, iblCubeLayout],
            ["ibl_brdf", emptyLayout, iblFaceLayout]].map(([entryPoint, ...layouts]) => pipeline({
            label: `Vultured Web ${entryPoint}`, layout: pipelineLayout(...layouts),
            vertex: { module: shader, entryPoint: "post_vertex" },
            fragment: { module: shader, entryPoint, targets: [{ format: hdrFormat }] },
        })),
        prepassPipelines(),
        pipeline({
            label: "Vultured Web water prepass", layout: pipelineLayout(frameLayout, waterLayout),
            vertex: { module: shader, entryPoint: "water_vertex", buffers },
            fragment: { module: shader, entryPoint: "water_prepass", targets: [{ format: "rgba8unorm" }] },
            primitive: { cullMode: "none" },
            depthStencil: { format: depthFormat, depthWriteEnabled: true, depthCompare: "less-equal" },
        }),
        ...[["screen_gtao", "gtao", "r16float"], ["screen_reflections", "trace", hdrFormat],
            ["screen_filter", "filter", "r16float", 0], ["screen_filter", "filter", hdrFormat, 1],
            ["screen_upsample", "upsample", "r16float", 0], ["screen_upsample", "upsample", hdrFormat, 1],
            ["hiz_base", "base", "rg32float"], ["hiz_reduce", "reduce", "rg32float"], ["hdr_copy", "reduce", hdrFormat],
            ["hdr_reduce", "reduce", hdrFormat]]
            .map(([entryPoint, layout, targetFormat, effect]) => pipeline({
                label: `Vultured Web ${entryPoint}`, layout: pipelineLayout(screenLayouts[layout]),
                vertex: { module: shader, entryPoint: "post_vertex" },
                fragment: { module: shader, entryPoint, targets: [{ format: targetFormat }],
                    constants: effect === undefined ? undefined : { screen_effect: effect } },
            })),
        // World text: SDF glyph quads, one 128-byte GlyphInstance each, blended over the scene like world_text.frag.
        ...["less-equal", "always"].map(depthCompare => pipeline({
            label: `Vultured Web world text (${depthCompare})`, layout: pipelineLayout(frameLayout, worldTextLayout),
            vertex: {
                module: shader, entryPoint: "world_text_vertex", buffers: [{
                    arrayStride: 128, stepMode: "instance",
                    attributes: [...Array(8).keys()].map(location => ({ format: "float32x4", offset: location * 16, shaderLocation: location })),
                }],
            },
            fragment: { module: shader, entryPoint: "world_text_fragment", targets: [{ format: hdrFormat, blend }] },
            primitive: { cullMode: "none" },
            depthStencil: { format: depthFormat, depthWriteEnabled: false, depthCompare },
        })),
        // Particles: one 52-byte ParticleInstance per quad, tested against depth but never writing it (ParticleRenderer).
        ...[false, true].map(added => pipeline({
            label: `Vultured Web particles (${added ? "additive" : "alpha"})`,
            layout: pipelineLayout(frameLayout, particleLayout, particleSpriteLayout),
            vertex: {
                module: shader, entryPoint: "particle_vertex", buffers: [{
                    arrayStride: 52, stepMode: "instance", attributes: [
                        { format: "float32x4", offset: 0, shaderLocation: 0 },
                        { format: "float32x4", offset: 16, shaderLocation: 1 },
                        { format: "float32x2", offset: 32, shaderLocation: 2 },
                        { format: "float32x3", offset: 40, shaderLocation: 3 },
                    ],
                }],
            },
            fragment: {
                module: shader, entryPoint: "particle_fragment", constants: { particle_additive: added ? 1 : 0 },
                targets: [{ format: hdrFormat, blend: added ? additive : blend }],
            },
            primitive: { cullMode: "none" },
            depthStencil: { format: depthFormat, depthWriteEnabled: false, depthCompare: "less" },
        })),
        // Trail ribbons: one triangle strip of 36-byte TrailVertex per trail, whose softness is its one instance, tested
        // against depth but never writing it, unculled (TrailRenderer).
        ...[false, true].map(added => pipeline({
            label: `Vultured Web trails (${added ? "additive" : "alpha"})`,
            layout: pipelineLayout(frameLayout, particleLayout, particleSpriteLayout),
            vertex: {
                module: shader, entryPoint: "trail_vertex", buffers: [{
                    arrayStride: 36, attributes: [
                        { format: "float32x3", offset: 0, shaderLocation: 0 },
                        { format: "float32x4", offset: 12, shaderLocation: 1 },
                        { format: "float32x2", offset: 28, shaderLocation: 2 },
                    ],
                }, { arrayStride: 4, stepMode: "instance", attributes: [{ format: "float32", offset: 0, shaderLocation: 3 }] }],
            },
            fragment: {
                module: shader, entryPoint: "trail_fragment", constants: { particle_additive: added ? 1 : 0 },
                targets: [{ format: hdrFormat, blend: added ? additive : blend }],
            },
            primitive: { topology: "triangle-strip", cullMode: "none" },
            depthStencil: { format: depthFormat, depthWriteEnabled: false, depthCompare: "less" },
        })),
        // The shadow map of the 2D lights: one 32-byte ShadowEdge2D per edge, drawn twice for the seam of its row.
        pipeline({
            label: "Vultured Web 2D light shadows", layout: pipelineLayout(),
            vertex: {
                module: shader, entryPoint: "light2d_shadow_vertex", buffers: [{
                    arrayStride: 32, stepMode: "instance",
                    attributes: [0, 1].map(i => ({ format: "float32x4", offset: i * 16, shaderLocation: i })),
                }],
            },
            fragment: { module: shader, entryPoint: "light2d_shadow_fragment", targets: [] },
            primitive: { cullMode: "none" },
            depthStencil: { format: "depth32float", depthWriteEnabled: true, depthCompare: "less" },
        }),
        // Sprites: one 112-byte SpriteInstance of seven vec4 per quad, tested against depth but never writing it, unculled
        // (SpriteRenderer). The second buffer has no stride: each draw binds the one space all its instances are in.
        ...[blend, additive].map(blending => Promise.all(["sprite_fragment", "sprite_lit_fragment"].map(entryPoint => pipeline({
            label: `Vultured Web sprites (${entryPoint})`,
            layout: pipelineLayout(frameLayout, spriteLayout, light2DLayout),
            vertex: {
                module: shader, entryPoint: "sprite_vertex", buffers: [7, 6].map((fields, slot) => ({
                    arrayStride: slot ? 0 : 112, stepMode: "instance",
                    attributes: Array.from({ length: fields }, (_, i) => ({ format: "float32x4", offset: i * 16, shaderLocation: slot * 7 + i })),
                })),
            },
            fragment: { module: shader, entryPoint, targets: [{ format: hdrFormat, blend: blending }] },
            primitive: { cullMode: "none" },
            depthStencil: { format: depthFormat, depthWriteEnabled: false, depthCompare: "less-equal" },
        })))),
        // The parts of the sprite rigs: indexed triangles of 32-byte SpriteSkinVertex, in the same order as the sprites.
        ...[blend, additive].map(blending => Promise.all(["sprite_fragment", "sprite_lit_fragment"].map(entryPoint => pipeline({
            label: `Vultured Web sprite rigs (${entryPoint})`,
            layout: pipelineLayout(frameLayout, spriteLayout, light2DLayout, spriteSkinLayout),
            vertex: {
                module: shader, entryPoint: "sprite_skin_vertex", buffers: [{
                    arrayStride: 32, attributes: [["float32x2", 0], ["float32x2", 8], ["uint8x4", 16], ["unorm16x4", 20], ["uint32", 28]]
                        .map(([format, offset], shaderLocation) => ({ format, offset, shaderLocation })),
                }],
            },
            fragment: { module: shader, entryPoint, targets: [{ format: hdrFormat, blend: blending }] },
            primitive: { cullMode: "none" },
            depthStencil: { format: depthFormat, depthWriteEnabled: false, depthCompare: "less-equal" },
        })))),
        // BlurPass: the Gaussian, Dual Kawase downsample and upsample over the sRGB picture behind Canvas2D.
        ...["gaussian", "downsample", "upsample"].map((name, mode) => pipeline({
            label: `Vultured Web backdrop ${name}`, layout: pipelineLayout(blurLayout),
            vertex: { module: canvasShader, entryPoint: "blur_vertex" },
            fragment: { module: canvasShader, entryPoint: "blur_fragment", constants: { blur_mode: mode }, targets: [{ format: overlayFormat }] },
        })),
    ]);

    const buffer = (label, size, usage) => device.createBuffer({ label, size, usage: usage | GPUBufferUsage.COPY_DST });
    const upload = (bytes, usage, label) => {
        const result = buffer(label, Math.max(4, bytes.byteLength), usage);
        if (bytes.byteLength) device.queue.writeBuffer(result, 0, bytes);
        return result;
    };
    const group = (layout, entries) => device.createBindGroup({ layout, entries });
    const frameBuffer = buffer("Vultured Web view and lights", frameBytes, GPUBufferUsage.UNIFORM);
    const frameEntry = { binding: 0, resource: { buffer: frameBuffer } };
    const globalGroup = group(globalLayout, [frameEntry]);
    // The sun's shadow map and the fog grid, which fitDetail makes at the size the quality tier asks for.
    let shadowTexture;
    let fogTextures = [];
    let fogSize = [0, 0];
    const shadowEntry = { binding: 1 };
    const integratedEntry = { binding: 4 };
    const weatherDepth = device.createTexture({
        label: "Vultured Web precipitation occlusion", size: [weatherSize, weatherSize], format: depthFormat,
        usage: GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.TEXTURE_BINDING,
    });
    const weatherView = weatherDepth.createView();
    let weatherActive = false;
    const cloudShadowView = device.createTexture({
        label: "Vultured Web cloud shadows", size: [cloudShadowSize, cloudShadowSize], format: "r16float",
        usage: GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.TEXTURE_BINDING,
    }).createView();
    let cloudShadows = false;
    // Rain streaks, snowflakes, splash rings and splash droplets this frame, each drawn with its kind's uniform slot.
    let precipitationCounts = [0, 0, 0, 0];
    const precipitationKinds = buffer("Vultured Web precipitation kinds", 4 * 256, GPUBufferUsage.UNIFORM);
    [0, 1, 2, 3].forEach(kind => device.queue.writeBuffer(precipitationKinds, kind * 256, new Uint32Array([kind, 0, 0, 0])));
    let precipitationGroups;
    // The visible decals and their screen tiles, which grow with the decals in view, and the decal images.
    const decalEntry = { binding: 17, resource: { buffer: buffer("Vultured Web decals", decalBytes, GPUBufferUsage.STORAGE) } };
    const decalTileEntry = {
        binding: 28, resource: { buffer: buffer("Vultured Web decal tiles", decalTileHeaderBytes, GPUBufferUsage.STORAGE) },
    };
    // The node table of the frame's surface graphs: two rows of an empty header, then each graph's rows.
    const graphEntry = { binding: 32, resource: { buffer: buffer("Vultured Web surface graphs", 32, GPUBufferUsage.STORAGE) } };
    const decalImages = device.createTexture({
        label: "Vultured Web decal images", size: [decalImageSize, decalImageSize, decalImageLayers],
        mipLevelCount: Math.log2(decalImageSize) + 1, format: "rgba8unorm-srgb",
        usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_DST,
    });
    // Water surfaces by id, the frame's water draws, the snapshot of the opaque scene they refract, the wave tables.
    const waters = new Map();
    let waterDraws = [];
    let opaqueColor;
    let opaqueDepth;
    const oceanBuffer = buffer("Vultured Web ocean waves", 11 * 16, GPUBufferUsage.UNIFORM);
    let rippleSteps = buffer("Vultured Web ripple steps", 64 * 256, GPUBufferUsage.UNIFORM);
    const waterSampler = device.createSampler({
        addressModeU: "repeat", addressModeV: "repeat", magFilter: "linear", minFilter: "linear", mipmapFilter: "linear",
    });
    const opaqueSampler = device.createSampler({ magFilter: "linear", minFilter: "linear" });
    const clamped = { magFilter: "linear", minFilter: "linear" };
    const fogUniform = buffer("Vultured Web fog", fogUniformBytes, GPUBufferUsage.UNIFORM);
    const fogSampler = device.createSampler(clamped);
    const lightImages = device.createTexture({
        label: "Vultured Web light images", size: [lightImageSize, lightImageSize, lightImageLayers],
        mipLevelCount: Math.log2(lightImageSize) + 1, format: "rgba8unorm-srgb",
        usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_DST,
    });
    const ltc = device.createTexture({
        label: "Vultured Web LTC table", size: [ltcSize, ltcSize, 2], format: "rgba16float",
        usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_DST,
    });
    // Image-based lighting (IblMaps): the sky cube with its mips, the prefiltered cube, the irradiance and the BRDF table.
    const iblUsage = GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.TEXTURE_BINDING;
    const cube = (label, size, mipLevelCount) => device.createTexture({
        label, size: [size, size, 6], mipLevelCount, format: hdrFormat, usage: iblUsage, textureBindingViewDimension: "cube",
    });
    const environmentCube = cube("Vultured Web environment", environmentSize, Math.log2(environmentSize) + 1);
    const prefilteredCube = cube("Vultured Web prefiltered environment", prefilterSize, prefilterMips);
    const irradianceCube = cube("Vultured Web irradiance", irradianceSize, 1);
    const brdfTable = device.createTexture({ label: "Vultured Web BRDF table", size: [brdfSize, brdfSize], format: hdrFormat, usage: iblUsage });
    const faceView = (texture, mip, face) => texture.createView({
        dimension: "2d", baseMipLevel: mip, mipLevelCount: 1, baseArrayLayer: face, arrayLayerCount: 1,
    });
    // One uniform slot per (mip, face): the face, and the roughness mip / 7 of a prefiltered level.
    const iblSlots = new Float32Array(environmentCube.mipLevelCount * 6 * 64);
    for (let mip = 0; mip < environmentCube.mipLevelCount; mip++)
        for (let face = 0; face < 6; face++) iblSlots.set([face, mip / (prefilterMips - 1)], (mip * 6 + face) * 64);
    const iblValues = upload(iblSlots, GPUBufferUsage.UNIFORM, "Vultured Web IBL faces");
    const iblEntry = { binding: 80, resource: { buffer: iblValues, size: 16 } };
    const iblSamplerEntry = { binding: 83, resource: device.createSampler({ ...clamped, mipmapFilter: "linear" }) };
    const iblFaceGroup = group(iblFaceLayout, [iblEntry]);
    const emptyGroup = group(emptyLayout, []);
    const environmentGroup = group(iblCubeLayout, [iblEntry, { binding: 81, resource: environmentCube.createView({ dimension: "cube" }) }, iblSamplerEntry]);
    const levelGroups = Array.from({ length: environmentCube.mipLevelCount - 1 }, (_, mip) => group(iblLevelLayout, [iblEntry,
        { binding: 82, resource: environmentCube.createView({ dimension: "2d-array", baseMipLevel: mip, mipLevelCount: 1 }) },
        iblSamplerEntry]));
    let brdfBaked = false;
    let bakeEnvironmentNow = false;
    // The photometric profiles' tables (LightProfileTables); one unread word until a light has a profile.
    const profileEntry = { binding: 41, resource: { buffer: buffer("Vultured Web light profiles", 4, GPUBufferUsage.STORAGE) } };
    const lightingResources = [frameEntry,
        profileEntry,
        shadowEntry,
        { binding: 2, resource: device.createSampler({ compare: "less-equal" }) },
        { binding: 6, resource: lightImages.createView({ dimension: "2d-array" }) },
        { binding: 7, resource: device.createSampler({ ...clamped, mipmapFilter: "linear" }) },
        { binding: 24, resource: irradianceCube.createView({ dimension: "cube" }) },
        { binding: 42, resource: cloudShadowView },
    ];
    // CloudNoise.Bake on the GPU, once per device: the same hash and octaves as the desktop's CPU bake.
    const noiseVolumes = cloudNoise.map(({ size, cells, shape }) => {
        const texture = device.createTexture({
            label: `Vultured Web cloud ${shape ? "shape" : "detail"} noise`, size: [size, size, size], dimension: "3d",
            format: "rgba8unorm", usage: GPUTextureUsage.STORAGE_BINDING | GPUTextureUsage.TEXTURE_BINDING,
        });
        const values = upload(new Uint32Array([size, cells, shape, 0]), GPUBufferUsage.UNIFORM, "Vultured Web cloud noise bake");
        return { size, view: texture.createView(), values };
    });
    {
        const encoder = device.createCommandEncoder({ label: "Vultured Web cloud noise" });
        const pass = encoder.beginComputePass({ label: "Cloud noise" });
        pass.setPipeline(bakeNoise);
        for (const { size, view, values } of noiseVolumes) {
            pass.setBindGroup(0, group(noiseLayout, [
                { binding: 60, resource: { buffer: values } },
                { binding: 61, resource: view },
            ]));
            pass.dispatchWorkgroups(size / 8, size / 8, size);
        }
        pass.end();
        device.queue.submit([encoder.finish()]);
        noiseVolumes.forEach(volume => volume.values.destroy());
    }
    // Reflection probes: the count and placement of those the frame reads, and their baked pictures as cubes of one array.
    const probeUniform = buffer("Vultured Web reflection probes", 16 + 16 * 128, GPUBufferUsage.UNIFORM);
    let probePictures;
    const probeEntry = { binding: 34 };
    const createProbePictures = (size, count) => {
        probePictures?.destroy();
        probePictures = device.createTexture({
            label: "Vultured Web reflection probe pictures", size: [size, size, 6 * count], mipLevelCount: Math.log2(size) + 1,
            format: "rgb9e5ufloat", usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_DST,
        });
        probeEntry.resource = probePictures.createView({ dimension: "cube-array" });
    };
    createProbePictures(1, 1);
    const noiseResources = [
        { binding: 3, resource: device.createSampler({ ...clamped, addressModeU: "repeat", addressModeV: "repeat", addressModeW: "repeat" }) },
        { binding: 18, resource: noiseVolumes[0].view },
        { binding: 19, resource: noiseVolumes[1].view },
    ];
    // The marks in soft ground (WebGpuRenderer.GroundMarks.cs), which repeat over the world; a texel until there are any.
    const groundEntry = { binding: 43 };
    let groundTexture;
    const createGroundTexture = (size, levels) => {
        groundTexture?.destroy();
        groundTexture = device.createTexture({
            label: "Vultured Web ground marks", size: [size, size], mipLevelCount: levels, format: "rg16float",
            usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_DST,
        });
        groundEntry.resource = groundTexture.createView();
    };
    createGroundTexture(1, 1);
    const cloudShadowGroup = group(cloudShadowLayout, [frameEntry, ...noiseResources]);
    const frameResources = [...lightingResources,
        { binding: 33, resource: { buffer: probeUniform } },
        probeEntry,
        groundEntry,
        integratedEntry,
        { binding: 5, resource: fogSampler },
        { binding: 8, resource: ltc.createView({ dimension: "2d-array" }) },
        { binding: 9, resource: fogSampler },
        { binding: 16, resource: weatherView },
        decalEntry,
        decalTileEntry,
        graphEntry,
        { binding: 29, resource: decalImages.createView({ dimension: "2d-array" }) },
        ...noiseResources,
        { binding: 23, resource: prefilteredCube.createView({ dimension: "cube" }) },
        { binding: 25, resource: brdfTable.createView() },
    ];
    // Rebuilt with the screen-space AO and reflections whenever the canvas changes size.
    let frameGroup;
    const screenUniform = buffer("Vultured Web screen space", screenUniformBytes, GPUBufferUsage.UNIFORM);
    const screenLinear = device.createSampler({ ...clamped, mipmapFilter: "linear" });
    let screen;
    let screenSlot = 0;
    let screenValues;
    let frameScreenSpace;
    // The half-resolution clouds: the raw march, then two accumulations and distances that swap roles every frame.
    const cloudUniform = buffer("Vultured Web cloud history", cloudUniformBytes, GPUBufferUsage.UNIFORM);
    const cloudLinear = device.createSampler(clamped);
    const cloudNearest = device.createSampler();
    let cloudTargets = [];
    let cloudGroups;
    let cloudValues;
    let cloudWrite = 0;
    let cloudHistoryValid = false;
    // SunScreen from C#: the sun in uv space, the aspect ratio, the god ray and lens flare strengths.
    let sunValues = new Float32Array(5);
    let sunMaskTexture;
    let lightingGroup;
    let injectGroups;
    let integrateGroups;
    // Returns whether anything changed size. The caller rebuilds the frame group then.
    function fitDetail(shadowSide, fogWidth, fogHeight) {
        const resizeShadow = shadowTexture?.width !== shadowSide;
        const resizeFog = fogSize[0] !== fogWidth || fogSize[1] !== fogHeight;
        if (resizeShadow) {
            shadowTexture?.destroy();
            shadowTexture = device.createTexture({
                label: "Vultured Web sun depth", size: [shadowSide, shadowSide], format: depthFormat,
                usage: GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.TEXTURE_BINDING,
            });
            shadowEntry.resource = shadowTexture.createView();
            lightingGroup = group(lightingLayout, lightingResources);
        }
        if (resizeFog) {
            fogTextures.forEach(texture => texture.destroy());
            fogSize = [fogWidth, fogHeight];
            const volume = (label, depth) => device.createTexture({
                label, size: [fogWidth, fogHeight, depth], dimension: "3d", format: "rgba16float",
                usage: GPUTextureUsage.STORAGE_BINDING | GPUTextureUsage.TEXTURE_BINDING,
            });
            fogTextures = [volume("Vultured Web fog scattering 0", fogSlices), volume("Vultured Web fog scattering 1", fogSlices),
                volume("Vultured Web integrated fog", fogSlices + 1)];
            const [scattering0, scattering1, integrated] = fogTextures.map(texture => texture.createView());
            const scattering = [scattering0, scattering1];
            integratedEntry.resource = integrated;
            injectGroups = [0, 1].map(slot => group(injectLayout, [
                { binding: 10, resource: scattering[slot] },
                { binding: 11, resource: scattering[1 - slot] },
                { binding: 12, resource: { buffer: fogUniform } },
                { binding: 13, resource: fogSampler },
            ]));
            integrateGroups = [0, 1].map(slot => group(integrateLayout, [
                { binding: 14, resource: scattering[slot] },
                { binding: 15, resource: integrated },
            ]));
        }
        return resizeShadow || resizeFog;
    }
    fitDetail(1024, 160, 90);
    let fogSlot = 0;
    let fogEnabled = false;
    const sampler = device.createSampler({
        addressModeU: "repeat", addressModeV: "repeat", magFilter: "linear", minFilter: "linear", mipmapFilter: "linear",
    });
    // Samplers of the textures whose import settings or script ask for point filtering or another wrap mode.
    const textureSamplers = new Map();
    function textureSampler(id, point, wrap) {
        const key = `${point} ${wrap}`;
        const filter = point ? "nearest" : "linear";
        if (!textureSamplers.has(key)) textureSamplers.set(key, device.createSampler({
            addressModeU: wrap, addressModeV: wrap, magFilter: filter, minFilter: filter, mipmapFilter: filter,
        }));
        textures.get(id).sampler = textureSamplers.get(key);
    }
    const identityBuffer = upload(identity, GPUBufferUsage.STORAGE, "Vultured Web identity joint");
    const meshes = new Map();
    const textures = new Map();
    const movies = new Map();
    const slots = [];
    let statements = [];
    let nextResource = 1;
    let depth;
    let hdr;
    let depthView;
    let hdrView;
    // The bloom levels, the tone-mapped picture FXAA reads, and one bind group per post pass, remade on resize.
    let bloom = [];
    let ldr;
    let postGroups;
    let postTexels;
    // PostUniforms from C#: grade, finish, effects, lift, gamma, gain and the colour filter, and the id of the colour table.
    const postFloats = 32;
    const colorTableFloat = 19;
    let postValues = new Float32Array(postFloats);
    let postLut = 0;
    // The last picture the GPU returned for automatic exposure: key, width, height and RGBA half floats, taken by C#.
    let meteredPicture = new Uint8Array();
    const meterBuffers = [];
    const postSlots = new Float32Array(postSlot * postPasses / 4);
    const postBuffer = buffer("Vultured Web post chain", postSlot * postPasses, GPUBufferUsage.UNIFORM);
    const postSampler = device.createSampler(clamped);
    const toneBuffer = buffer("Vultured Web tone mapping", postFloats * 4, GPUBufferUsage.UNIFORM);
    // The group of a tone map pass over a picture. Without its colour table the values lose the table's size.
    const toneMapGroup = (values, uniformBuffer, source, table) => {
        if (!table) values[colorTableFloat] = 0;
        device.queue.writeBuffer(uniformBuffer, 0, values);
        return group(toneLayout, [
            { binding: 21, resource: source }, { binding: 22, resource: postSampler }, { binding: 23, resource: table ?? source },
            { binding: 25, resource: { buffer: uniformBuffer } },
        ]);
    };
    // Copies the smallest bloom level, the picture at a 32nd of its size, for C# to measure once the GPU is done with it.
    function copyForMeter(encoder, level, key) {
        if (meterBuffers.length > 2 && meterBuffers.every(entry => entry.busy)) return undefined;
        const { width, height } = level;
        const bytesPerRow = Math.ceil(width * 8 / 256) * 256;
        const size = bytesPerRow * height;
        let entry = meterBuffers.find(item => !item.busy);
        if (!entry) meterBuffers.push(entry = {});
        if (entry.buffer?.size !== size) {
            entry.buffer?.destroy();
            entry.buffer = buffer("Vultured Web exposure metering", size, GPUBufferUsage.MAP_READ);
        }
        entry.busy = true;
        encoder.copyTextureToBuffer({ texture: level }, { buffer: entry.buffer, bytesPerRow }, [width, height]);
        return () => entry.buffer.mapAsync(GPUMapMode.READ).then(() => {
            const picture = new Uint8Array(12 + width * height * 8);
            new Int32Array(picture.buffer, 0, 3).set([key, width, height]);
            const rows = new Uint8Array(entry.buffer.getMappedRange());
            for (let y = 0; y < height; y++) picture.set(rows.subarray(y * bytesPerRow, y * bytesPerRow + width * 8), 12 + y * width * 8);
            entry.buffer.unmap();
            meteredPicture = picture;
        }).catch(() => {}).finally(() => { entry.busy = false; });
    }
    let castShadow;
    let disposed = false;
    let capture;
    let frameCount = 0;
    const overlayUniform = buffer("Vultured Web Canvas2D transform", 16, GPUBufferUsage.UNIFORM);
    const overlaySampler = device.createSampler({ magFilter: "linear", minFilter: "linear" });
    let overlayBuffer;
    let overlayGroup;
    let overlayAtlas;
    let overlayDraw;
    // Canvas2D.DrawBlurredBackground: the copy of the finished picture, the Gaussian scratch, the result and the Dual
    // Kawase pyramid (BlurPass.Levels), made at the first request and remade on resize, with one uniform slot per draw.
    const backdropLevels = 4;
    const backdropUniform = buffer("Vultured Web backdrop blur", postSlot * 2 * backdropLevels, GPUBufferUsage.UNIFORM);
    const backdropSlots = new Float32Array(postSlot * 2 * backdropLevels / 4);
    let backdrop;
    function backdropTargets() {
        if (backdrop?.width === canvas.width && backdrop.height === canvas.height) return backdrop;
        backdrop?.textures.forEach(texture => texture.destroy());
        const target = (label, size, usage) => device.createTexture({ label: `Vultured Web backdrop ${label}`, size,
            format, viewFormats: [overlayFormat], usage: GPUTextureUsage.TEXTURE_BINDING | usage });
        const full = [canvas.width, canvas.height];
        const rendered = GPUTextureUsage.RENDER_ATTACHMENT;
        const textures = [target("snapshot", full, GPUTextureUsage.COPY_DST), target("scratch", full, rendered),
            target("result", full, rendered), ...Array.from({ length: backdropLevels }, (_, i) =>
                target(`level ${i}`, [Math.max(1, canvas.width >> (i + 1)), Math.max(1, canvas.height >> (i + 1))], rendered))];
        const [snapshot, scratch, result, ...pyramid] = textures.map(texture => texture.createView({ format: overlayFormat }));
        backdrop = {
            width: canvas.width, height: canvas.height, textures, snapshot, scratch, result, pyramid, groups: new Map(),
            canvasGroup: group(canvasLayout, [
                { binding: 0, resource: { buffer: overlayUniform } },
                { binding: 1, resource: result },
                { binding: 2, resource: overlaySampler },
            ]),
        };
        return backdrop;
    }
    // Renderer.RecordBackdrop and BlurPass.Record: copies the post-processed picture, blurs it with a Gaussian up to a
    // radius of 8 pixels and with Dual Kawase above, and returns the bind group Canvas2D samples the result through.
    function recordBackdrop(encoder, source, radius, timing) {
        const targets = backdropTargets();
        encoder.copyTextureToTexture({ texture: source }, { texture: targets.textures[0] }, [targets.width, targets.height]);
        const draws = [];
        const filter = (mode, input, output, values) => draws.push({ mode, input, output, values });
        if (radius <= 8) {
            filter(0, targets.snapshot, targets.scratch, [1, 0, radius, 0]);
            filter(0, targets.scratch, targets.result, [0, 1, radius, 0]);
        } else {
            const levels = Math.min(Math.max(Math.floor(Math.log2(radius)) - 1, 1), backdropLevels);
            const offset = radius / (3 * (1 << levels));
            let input = targets.snapshot;
            for (let i = 0; i < levels; i++) {
                filter(1, input, targets.pyramid[i], [0, 0, offset, 0]);
                input = targets.pyramid[i];
            }
            for (let i = levels - 2; i >= 0; i--) {
                filter(2, input, targets.pyramid[i], [0, 0, offset, 0]);
                input = targets.pyramid[i];
            }
            filter(2, input, targets.result, [0, 0, offset, 0]);
        }
        draws.forEach(({ values }, slot) => backdropSlots.set(values, slot * postSlot / 4));
        device.queue.writeBuffer(backdropUniform, 0, backdropSlots);
        draws.forEach(({ mode, input, output }, slot) => {
            const key = `${slot} ${[targets.snapshot, targets.scratch, ...targets.pyramid].indexOf(input)}`;
            const bindGroup = targets.groups.get(key) ?? targets.groups.set(key, group(blurLayout, [
                { binding: 0, resource: { buffer: backdropUniform, offset: slot * postSlot, size: 16 } },
                { binding: 1, resource: input },
                { binding: 2, resource: overlaySampler },
            ])).get(key);
            const first = slot === 0;
            const last = slot === draws.length - 1;
            const timestampWrites = timing && (first || last) ? {
                querySet: timing.querySet,
                ...(first ? { beginningOfPassWriteIndex: timing.beginningOfPassWriteIndex } : {}),
                ...(last ? { endOfPassWriteIndex: timing.endOfPassWriteIndex } : {}),
            } : undefined;
            const pass = encoder.beginRenderPass({
                label: "Canvas2D backdrop blur", timestampWrites,
                colorAttachments: [{ view: output, loadOp: "clear", storeOp: "store" }],
            });
            pass.setPipeline(backdropBlurs[mode]);
            pass.setBindGroup(0, bindGroup);
            pass.draw(3);
            pass.end();
        });
        return targets.canvasGroup;
    }
    // Canvas2D.DrawImage: one bind group per image texture, dropped with the texture.
    const overlayImageGroups = new Map();
    const overlayImageGroup = id => overlayImageGroups.get(id) ?? overlayImageGroups.set(id, group(canvasLayout, [
        { binding: 0, resource: { buffer: overlayUniform } },
        { binding: 1, resource: textures.get(id).view },
        { binding: 2, resource: textures.get(id).sampler ?? particleSampler },
    ])).get(id);
    const worldTextUniform = buffer("Vultured Web world text", 16, GPUBufferUsage.UNIFORM);
    const worldTextSampler = device.createSampler({ magFilter: "linear", minFilter: "linear" });
    const worldTextGroups = new Map();
    let worldTextBuffer;
    let worldTextDraw;
    const particleUniform = buffer("Vultured Web particle axes", 32, GPUBufferUsage.UNIFORM);
    const particleSampler = device.createSampler({ magFilter: "linear", minFilter: "linear", mipmapFilter: "linear" });
    const particleSpriteGroups = new Map();
    let particleGroup;
    let particleBuffer;
    let particleDraw;
    // Trails repeat their image along V (MetersPerV), as the desktop's texture samplers do.
    const trailSampler = device.createSampler({
        addressModeU: "repeat", addressModeV: "repeat", magFilter: "linear", minFilter: "linear", mipmapFilter: "linear",
    });
    const trailTextureGroups = new Map();
    let trailBuffer;
    let trailSoftness;
    let trailDraw;
    // Keyed by colour texture, then by normal map.
    // The textures of a batch, by their ids joined with commas.
    const spriteGroups = new Map();
    // The 2D lights: their buffers grow with the frame, and the shadow map is Light2DPacker's ShadowDirections by ShadowRows.
    const light2DShadowView = device.createTexture({
        label: "Vultured Web 2D light shadows", size: [2048, 256], format: "depth32float",
        usage: GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.TEXTURE_BINDING,
    }).createView();
    let light2DBuffer, light2DOutlines, light2DEdges, light2DGroup;
    // The tiles of a tilemap chunk by id, uploaded once.
    const spriteChunks = new Map();
    let nextSpriteChunk = 1;
    let spriteBuffer;
    let spriteSpaces;
    let spriteDraw;
    let spriteSkinVertices, spriteSkinIndices, spriteSkinData, spriteSkinGroup;

    function addTexture(width, height, srgb, rgba, mipmaps = true, id = nextResource++) {
        const mipLevelCount = mipmaps ? Math.floor(Math.log2(Math.max(width, height))) + 1 : 1;
        const texture = device.createTexture({
            label: "Vultured Web surface map", size: [width, height], mipLevelCount,
            format: srgb ? "rgba8unorm-srgb" : "rgba8unorm",
            usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_DST,
        });
        for (let mipLevel = 0; mipLevel < mipLevelCount; mipLevel++) {
            device.queue.writeTexture({ texture, mipLevel }, rgba, { bytesPerRow: width * 4 }, [width, height]);
            if (mipLevel + 1 < mipLevelCount) ({ width, height, rgba } = nextMip(rgba, width, height, srgb));
        }
        textures.set(id, { texture, view: texture.createView() });
        return id;
    }
    addTexture(1, 1, false, new Uint8Array([255, 255, 255, 255]), true, 0);

    // Runtime textures (DynamicTexture): one mip level, updated a rectangle at a time.
    function addDynamicTexture(width, height, srgb) {
        const texture = device.createTexture({
            label: "Vultured Web dynamic texture", size: [width, height], format: srgb ? "rgba8unorm-srgb" : "rgba8unorm",
            usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_DST,
        });
        const id = nextResource++;
        textures.set(id, { texture, view: texture.createView() });
        return id;
    }
    // rects holds (layer, x, y, width, height) per rectangle; rgba their rows, tightly packed, one after another.
    function writeRects(texture, rects, rgba) {
        let offset = 0;
        for (let i = 0; i < rects.length; i += 5) {
            const [layer, x, y, width, height] = rects.slice(i, i + 5);
            device.queue.writeTexture({ texture, origin: [x, y, layer] }, rgba.subarray(offset, offset + width * height * 4),
                { bytesPerRow: width * 4 }, [width, height]);
            offset += width * height * 4;
        }
    }
    // A Dynamic layers surface: its layer textures and tiled textures as arrays, and its values and UVs.
    const layerSurfaces = new Map();
    const arrayTexture = (label, size, layers) => device.createTexture({
        label, size: [size, size, layers], format: "rgba8unorm-srgb", usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_DST,
    });
    function addLayerSurface(size, layers, patternSize, data) {
        const maps = arrayTexture("Vultured Web dynamic layers", size, layers);
        const patterns = arrayTexture("Vultured Web dynamic layer textures", patternSize, layers);
        const white = new Uint8Array(patternSize * patternSize * 4).fill(255);
        for (let layer = 0; layer < layers; layer++)
            device.queue.writeTexture({ texture: patterns, origin: [0, 0, layer] }, white, { bytesPerRow: patternSize * 4 }, [patternSize, patternSize]);
        const id = nextResource++;
        layerSurfaces.set(id, {
            maps, patterns, patternSize, buffer: upload(data, GPUBufferUsage.STORAGE, "Vultured Web dynamic layer values"),
            mapsView: maps.createView({ dimension: "2d-array" }), patternsView: patterns.createView({ dimension: "2d-array" }),
        });
        return id;
    }
    const noLayers = (() => {
        const empty = arrayTexture("Vultured Web no dynamic layers", 1, 1);
        device.queue.writeTexture({ texture: empty }, new Uint8Array([255, 255, 255, 0]), { bytesPerRow: 4 }, [1, 1]);
        const view = empty.createView({ dimension: "2d-array" });
        return { buffer: upload(new Float32Array(48), GPUBufferUsage.STORAGE, "Vultured Web no dynamic layer values"), mapsView: view, patternsView: view };
    })();
    // Still flow and a flat normal: the water maps when the settings name none.
    addTexture(1, 1, false, new Uint8Array([128, 128, 255, 255]), true, -1);

    function addTextureLevels(format, width, height, bytes, lengths) {
        const blockBytes = format.startsWith("bc1") ? 8 : format.startsWith("bc") ? 16 : 0;
        const texture = device.createTexture({
            label: "Vultured Web cooked map", size: [width, height], mipLevelCount: lengths.length, format,
            usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_DST,
        });
        let offset = 0;
        for (let mipLevel = 0; mipLevel < lengths.length; mipLevel++) {
            const w = Math.max(1, width >> mipLevel);
            const h = Math.max(1, height >> mipLevel);
            const data = bytes.subarray(offset, offset + lengths[mipLevel]);
            offset += lengths[mipLevel];
            if (blockBytes) {
                const blocksWide = Math.ceil(w / 4);
                const blocksHigh = Math.ceil(h / 4);
                device.queue.writeTexture({ texture, mipLevel }, data, { bytesPerRow: blocksWide * blockBytes, rowsPerImage: blocksHigh },
                    [blocksWide * 4, blocksHigh * 4]);
            } else device.queue.writeTexture({ texture, mipLevel }, data, { bytesPerRow: w * 4 }, [w, h]);
        }
        const id = nextResource++;
        textures.set(id, { texture, view: texture.createView() });
        return id;
    }

    // One texture per video element at its size, shared by the meshes it plays on and the scripts' VideoTextures.
    function movieFor(id) {
        const video = videos.get(id);
        if (!video || !video.videoWidth || !video.videoHeight ||
            Math.max(video.videoWidth, video.videoHeight) > device.limits.maxTextureDimension2D) return null;
        const { videoWidth: width, videoHeight: height } = video;
        let movie = movies.get(id);
        if (movie?.width !== width || movie.height !== height) {
            movie?.texture.destroy();
            const texture = device.createTexture({
                label: "Vultured Web video frame", format: "rgba8unorm-srgb", size: [width, height],
                usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_DST | GPUTextureUsage.RENDER_ATTACHMENT,
            });
            movie = { texture, view: texture.createView(), width, height };
            movies.set(id, movie);
        }
        return movie;
    }

    function videoView(id) {
        return videos.get(id)?.readyState >= 2 ? movieFor(id)?.view ?? null : null;
    }

    // Once per frame: each video's new picture, and only a new one, reaches its texture before any pass samples it.
    function refreshMovies() {
        for (const [id, movie] of movies) {
            const video = videos.get(id);
            if (!video || video.readyState < 2 || video.videoWidth !== movie.width || video.videoHeight !== movie.height) continue;
            const frame = video.frameKey();
            if (movie.frame === frame && movie.source === video) continue;
            device.queue.copyExternalImageToTexture({ source: video }, { texture: movie.texture }, [movie.width, movie.height]);
            movie.frame = frame;
            movie.source = video;
        }
    }

    // The scene's picture when it is not the size of the canvas. A pixel-perfect 2D camera's has whole canvas pixels per texel,
    // its scale, and starts somewhere on the canvas. One with a scale of zero, from a quality tier, stretches over the canvas.
    let picture;
    function resize(width, height) {
        if (canvas.width !== width || canvas.height !== height) {
            canvas.width = width;
            canvas.height = height;
        }
        fitTargets();
    }

    function fitTargets() {
        const { width, height } = picture ?? canvas;
        if (depth && depth.width === width && depth.height === height) return;
        depth?.destroy();
        hdr?.destroy();
        opaqueColor?.destroy();
        opaqueDepth?.destroy();
        ldr?.destroy();
        sunMaskTexture?.destroy();
        bloom.forEach(level => level.destroy());
        cloudTargets.forEach(target => target.destroy());
        depth = device.createTexture({
            label: "Vultured Web view depth", size: [width, height], format: depthFormat,
            usage: GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_SRC,
        });
        hdr = device.createTexture({
            label: "Vultured Web linear HDR", size: [width, height], format: hdrFormat,
            usage: GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_SRC,
        });
        opaqueColor = device.createTexture({
            label: "Vultured Web water opaque colour", size: [width, height], format: hdrFormat,
            usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_DST,
        });
        opaqueDepth = device.createTexture({
            label: "Vultured Web water opaque depth", size: [width, height], format: depthFormat,
            usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_DST,
        });
        depthView = depth.createView();
        hdrView = hdr.createView();
        particleGroup = group(particleLayout, [
            { binding: 130, resource: { buffer: particleUniform } },
            { binding: 131, resource: depthView },
        ]);
        precipitationGroups = [0, 1, 2, 3].map(kind => group(precipitationLayout, [
            { binding: 30, resource: { buffer: precipitationKinds, offset: kind * 256, size: 16 } },
            { binding: 31, resource: depthView },
        ]));
        const color = (label, size, colorFormat, viewFormats = []) => device.createTexture({
            label, size, format: colorFormat, viewFormats,
            usage: GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.TEXTURE_BINDING,
        });
        bloom = Array.from({ length: bloomLevels }, (_, i) => device.createTexture({
            label: `Vultured Web bloom ${i}`, size: [Math.max(1, width >> (i + 1)), Math.max(1, height >> (i + 1))], format: hdrFormat,
            usage: GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_SRC,
        }));
        ldr = color("Vultured Web tone mapped colour", [width, height], format, [overlayFormat]);
        const ldrView = ldr.createView({ format: overlayFormat });
        // CloudHistory.HalfExtent rounds up; the sun mask, as PostProcess makes it, rounds down.
        const half = [Math.ceil(width / 2), Math.ceil(height / 2)];
        const [raw, accumulated0, accumulated1, distance0, distance1] = [
            ["march", hdrFormat], ["history 0", hdrFormat], ["history 1", hdrFormat], ["distance 0", "r32float"], ["distance 1", "r32float"],
        ].map(([name, targetFormat]) => color(`Vultured Web cloud ${name}`, half, targetFormat));
        cloudTargets = [raw, accumulated0, accumulated1, distance0, distance1];
        const accumulated = [accumulated0, accumulated1].map(target => target.createView());
        const distances = [distance0, distance1].map(target => target.createView());
        const rawView = raw.createView();
        const cloudGroup = (current, currentDistance, slot) => group(cloudLayout, [
            { binding: 50, resource: { buffer: cloudUniform } },
            { binding: 51, resource: depthView },
            { binding: 52, resource: current },
            { binding: 53, resource: currentDistance },
            { binding: 54, resource: accumulated[1 - slot] },
            { binding: 55, resource: distances[1 - slot] },
            { binding: 56, resource: cloudLinear },
            { binding: 57, resource: cloudNearest },
        ]);
        // Slot i writes its own accumulation and distance and reads the other slot's as history.
        cloudGroups = [0, 1].map(slot => ({
            march: cloudGroup(accumulated[1 - slot], distances[1 - slot], slot),
            temporal: cloudGroup(rawView, distances[slot], slot),
            sky: cloudGroup(accumulated[slot], distances[slot], slot),
            targets: { raw: rawView, distance: distances[slot], accumulated: accumulated[slot] },
        }));
        cloudHistoryValid = false;
        sunMaskTexture = color("Vultured Web sun mask", [Math.max(1, width >> 1), Math.max(1, height >> 1)], hdrFormat);
        const sunMaskView = sunMaskTexture.createView();
        const postGroup = (slot, view) => group(postLayout, [
            { binding: 20, resource: { buffer: postBuffer, offset: slot * postSlot, size: 32 } },
            { binding: 21, resource: view },
            { binding: 22, resource: postSampler },
        ]);
        const levels = bloom.map(level => level.createView());
        const sizes = bloom.map(level => [level.width, level.height]);
        // One uniform slot per pass, in pass order. Each group reads the pass's source; texel sizes follow the source.
        const down = levels.map((_, i) => ({ source: i ? levels[i - 1] : hdrView, size: i ? sizes[i - 1] : [width, height] }));
        const up = levels.slice(1).reverse().map((source, i) => ({ source, size: sizes[bloomLevels - 1 - i] }));
        const passes = [...down, ...up, { source: levels[0], size: sizes[0] }, { source: ldrView, size: [width, height] },
            { source: hdrView }, { source: sunMaskView }, { source: sunMaskView }];
        postTexels = passes.map(pass => pass.size ? [1 / pass.size[0], 1 / pass.size[1]] : [0, 0]);
        const groups = passes.map((pass, slot) => postGroup(slot, pass.source));
        postGroups = {
            down: groups.slice(0, bloomLevels), up: groups.slice(bloomLevels, 2 * bloomLevels - 1),
            add: groups[2 * bloomLevels - 1], fxaa: groups[2 * bloomLevels],
            sunMask: groups[sunPostSlot], godRays: groups[sunPostSlot + 1], lensFlare: groups[sunPostSlot + 2],
            targets: levels, ldrView, sunMaskView,
        };
        screen = createScreenTargets(width, height, color);
        buildFrameGroup();
    }

    function buildFrameGroup() {
        frameGroup = group(frameLayout, [...frameResources,
            { binding: 26, resource: screen.ao },
            { binding: 27, resource: screen.reflection },
        ]);
    }

    // Target views (Renderer.Views.cs): each renders its camera into a ViewTexture before the main view. A view shares the
    // main view's draws, sun shadow map, lights and environment; it has no decal tiles, froxel fog, screen-space passes,
    // water or effects, and the sky marches its clouds per pixel. Its picture is tone mapped into a scratch copy of the
    // output, which is copied over the output afterwards, so a monitor seen by its own camera shows the previous frame.
    let viewDraws = [];
    let lastLights;
    let sunShadowChannels = 0;
    const viewTargets = new Map();
    // The sums of weighted transparency for each picture size, kept while a frame uses that size.
    const weightedTargets = new Map();
    // Whether the main view averages its transparent layers (TransparencyMode.WeightedBlended).
    let weightedMain = false;
    const viewSlots = [];
    const noDecalTiles = buffer("Vultured Web view decal tiles", decalTileHeaderBytes, GPUBufferUsage.STORAGE);
    const noScreen = device.createTexture({
        label: "Vultured Web view screen space", size: [1, 1], format: hdrFormat, usage: GPUTextureUsage.TEXTURE_BINDING,
    }).createView();
    const viewColorUsage = GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.TEXTURE_BINDING;
    // Frame float of the eye position, after the three matrices.
    const eyeFloat = 48;
    function addViewTexture(width, height) {
        const texture = device.createTexture({
            label: "Vultured Web view texture", size: [width, height], format: overlayFormat,
            usage: viewColorUsage | GPUTextureUsage.COPY_DST,
        });
        const encoder = device.createCommandEncoder({ label: "Vultured Web view texture clear" });
        encoder.beginRenderPass({
            label: "View texture clear", colorAttachments: [{ view: texture.createView(), clearValue: [0, 0, 0, 1], loadOp: "clear", storeOp: "store" }],
        }).end();
        device.queue.submit([encoder.finish()]);
        const id = nextResource++;
        textures.set(id, { texture, view: texture.createView() });
        return id;
    }
    // The textures of World canvases: the overlay's triangles over a background, then the mip levels. They are drawn when
    // their GUI changes, each in a submission of its own ahead of the frame's.
    let canvasPainter;
    function addCanvasTexture(width, height) {
        const texture = device.createTexture({
            label: "Vultured Web world canvas", size: [width, height], format: "rgba8unorm-srgb",
            mipLevelCount: Math.floor(Math.log2(Math.max(width, height))) + 1, usage: viewColorUsage,
        });
        const id = nextResource++;
        textures.set(id, { texture, view: texture.createView() });
        textureSampler(id, false, "clamp-to-edge");
        return id;
    }
    function canvasPipelines() {
        const make = (entryPoint, layout, vertexState, targetBlend) => device.createRenderPipeline({
            label: `Vultured Web world canvas ${entryPoint}`, layout: pipelineLayout(layout), vertex: vertexState,
            fragment: { module: canvasShader, entryPoint, targets: [{ format: "rgba8unorm-srgb", blend: targetBlend }] },
        });
        const cover = { module: canvasShader, entryPoint: "blur_vertex" };
        return {
            draw: make("canvas_fragment", canvasLayout, canvasVertex, blend),
            straight: make("straight_fragment", blurLayout, cover),
            half: make("half_fragment", blurLayout, cover),
            uniform: buffer("Vultured Web world canvas transform", 16, GPUBufferUsage.UNIFORM),
        };
    }
    function drawCanvasTexture(id, vertices, batches, scale, background, translucent) {
        canvasPainter ??= canvasPipelines();
        const { draw, straight, half, uniform } = canvasPainter;
        const { texture } = textures.get(id);
        const { width, height, mipLevelCount } = texture;
        const level = baseMipLevel => texture.createView({ baseMipLevel, mipLevelCount: 1 });
        const bind = (layout, view) => group(layout, [
            { binding: 0, resource: { buffer: uniform } }, { binding: 1, resource: view }, { binding: 2, resource: overlaySampler },
        ]);
        if (!canvasPainter.vertices || canvasPainter.vertices.size < vertices.byteLength) {
            canvasPainter.vertices?.destroy();
            canvasPainter.vertices = buffer("Vultured Web world canvas vertices", Math.max(65536, vertices.byteLength * 2), GPUBufferUsage.VERTEX);
        }
        device.queue.writeBuffer(canvasPainter.vertices, 0, vertices);
        device.queue.writeBuffer(uniform, 0, new Float32Array([2 * scale / width, -2 * scale / height, -1, 1]));
        const scratch = translucent ? device.createTexture({
            label: "Vultured Web world canvas blending", size: [width, height], format: texture.format, usage: viewColorUsage }) : undefined;
        const [red, green, blue, alpha] = new Float32Array(background.slice().buffer);
        // A trace of the background keeps its colour in the texels around the widgets, which filtering mixes in.
        const weight = translucent ? Math.max(alpha, 1 / 255) : 1;
        const linear = c => weight * (c <= 0.04045 ? Math.max(c, 0) / 12.92 : ((c + 0.055) / 1.055) ** 2.4);
        const encoder = device.createCommandEncoder({ label: "Vultured Web world canvas" });
        const begin = (view, clearValue = [0, 0, 0, 0]) => encoder.beginRenderPass({
            label: "World canvas", colorAttachments: [{ view, clearValue, loadOp: "clear", storeOp: "store" }] });
        const pass = begin(scratch?.createView() ?? level(0), [linear(red), linear(green), linear(blue), weight]);
        pass.setPipeline(draw);
        pass.setVertexBuffer(0, canvasPainter.vertices);
        const items = new Int32Array(batches.slice().buffer);
        const groups = new Map();
        for (let i = 0; i < items.length; i += 7) {
            const [first, count, x, y, w, h, image] = items.subarray(i, i + 7);
            // There is no scene behind a canvas in the world to blur.
            if (!count || w <= 0 || h <= 0 || image === -2) continue;
            if (!groups.has(image)) groups.set(image, bind(canvasLayout, image < 0 ? overlayAtlas.createView() : textures.get(image).view));
            pass.setBindGroup(0, groups.get(image));
            pass.setScissorRect(x, y, w, h);
            pass.draw(count, 1, first);
        }
        pass.end();
        const cover = (pipelineState, view, source) => {
            const covering = begin(view);
            covering.setPipeline(pipelineState);
            covering.setBindGroup(0, bind(blurLayout, source));
            covering.draw(3);
            covering.end();
        };
        if (scratch) cover(straight, level(0), scratch.createView());
        for (let i = 1; i < mipLevelCount; i++) cover(half, level(i), level(i - 1));
        device.queue.submit([encoder.finish()]);
        scratch?.destroy();
    }
    // The HDR colour and depth of one view size, kept while a frame draws a view of that size.
    function viewTarget(width, height) {
        const key = `${width}x${height}`;
        let target = viewTargets.get(key);
        if (!target) {
            const hdr = device.createTexture({ label: "Vultured Web view HDR", size: [width, height], format: hdrFormat, usage: viewColorUsage });
            const depthTexture = device.createTexture({
                label: "Vultured Web view depth", size: [width, height], format: depthFormat, usage: GPUTextureUsage.RENDER_ATTACHMENT,
            });
            target = { hdr, depth: depthTexture, hdrView: hdr.createView(), depthView: depthTexture.createView() };
            viewTargets.set(key, target);
        }
        target.frame = frameCount;
        return target;
    }
    // Averages the transparent layers of one picture and puts them over it (WeightedTransparencyPass).
    function drawWeighted(encoder, list, bindGroup, colorView, depthTarget, width, height) {
        if (!list.length) return;
        const key = `${width}x${height}`;
        let target = weightedTargets.get(key);
        if (!target) {
            const sums = [hdrFormat, "r16float"].map(sumFormat => device.createTexture({
                label: "Vultured Web weighted transparency", size: [width, height], format: sumFormat,
                usage: GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.TEXTURE_BINDING,
            }));
            const views = sums.map(sum => sum.createView());
            target = { sums, views, group: group(weightedLayout, views.map((resource, binding) => ({ binding, resource }))) };
            weightedTargets.set(key, target);
        }
        target.frame = frameCount;
        const layers = encoder.beginRenderPass({
            label: "Weighted transparency",
            colorAttachments: target.views.map((view, i) => ({ view, clearValue: [0, 0, 0, i ? 0 : 1], loadOp: "clear", storeOp: "store" })),
            depthStencilAttachment: { view: depthTarget, depthReadOnly: true },
        });
        layers.setBindGroup(0, bindGroup);
        draw(layers, list, weighted);
        layers.end();
        const over = encoder.beginRenderPass({
            label: "Weighted transparency composite", colorAttachments: [{ view: colorView, loadOp: "load", storeOp: "store" }],
        });
        over.setPipeline(weightedOver);
        over.setBindGroup(0, target.group);
        over.draw(3);
        over.end();
    }
    function freeWeightedTargets() {
        for (const [key, target] of weightedTargets)
            if (target.frame !== frameCount) {
                target.sums.forEach(sum => sum.destroy());
                weightedTargets.delete(key);
            }
    }
    function recordViews(encoder, solid, alpha, timing) {
        const written = new Set();
        viewDraws.forEach((view, index) => {
            const output = textures.get(view.texture);
            if (!output) return;
            const { left, top, width, height, frame, post, mask, lut, weighted: averages } = view;
            const target = viewTarget(width, height);
            const slot = viewSlots[index] ??= {
                frame: buffer("Vultured Web target view and lights", frameBytes, GPUBufferUsage.UNIFORM),
                tone: buffer("Vultured Web target view tone mapping", postFloats * 4, GPUBufferUsage.UNIFORM),
            };
            device.queue.writeBuffer(slot.frame, 0, frame);
            if (lastLights) device.queue.writeBuffer(slot.frame, frame.byteLength, lastLights);
            const frameGroupOfView = group(frameLayout, [
                ...frameResources.map(entry => entry === frameEntry ? { binding: 0, resource: { buffer: slot.frame } }
                    : entry === decalTileEntry ? { binding: decalTileEntry.binding, resource: { buffer: noDecalTiles } } : entry),
                { binding: 26, resource: noScreen },
                { binding: 27, resource: noScreen },
            ]);
            const first = index === 0;
            const last = index === viewDraws.length - 1;
            const inView = item => (item.mask & mask) !== 0;
            const scene = encoder.beginRenderPass({
                label: "Target view geometry",
                timestampWrites: timing && first ? { querySet: timing.querySet, beginningOfPassWriteIndex: timing.beginningOfPassWriteIndex } : undefined,
                colorAttachments: [{ view: target.hdrView, clearValue: [0, 0, 0, 1], loadOp: "clear", storeOp: "store" }],
                depthStencilAttachment: { view: target.depthView, depthClearValue: 1, depthLoadOp: "clear", depthStoreOp: "store" },
            });
            scene.setBindGroup(0, frameGroupOfView);
            const opaqueItems = solid.filter(inView);
            draw(scene, opaqueItems, opaque);
            draw(scene, opaqueItems.filter(item => item.hull), hulls);
            scene.setPipeline(sky);
            scene.setBindGroup(0, frameGroupOfView);
            scene.setBindGroup(1, cloudGroups[0].sky);
            scene.draw(3);
            // Blended surfaces back to front from this view's eye, or averaged.
            const eye = new Float32Array(frame.buffer, frame.byteOffset + eyeFloat * 4, 3);
            const away = item => {
                const world = new Float32Array(item.data.buffer, item.data.byteOffset + 48, 3);
                return (world[0] - eye[0]) ** 2 + (world[1] - eye[1]) ** 2 + (world[2] - eye[2]) ** 2;
            };
            const blendedItems = alpha.filter(inView).map(item => [away(item), item]).sort((a, b) => b[0] - a[0]).map(([, item]) => item);
            scene.setBindGroup(0, frameGroupOfView);
            if (!averages) draw(scene, blendedItems, transparent);
            scene.end();
            if (averages) drawWeighted(encoder, blendedItems, frameGroupOfView, target.hdrView, target.depthView, width, height);
            output.scratch ??= device.createTexture({
                label: "Vultured Web view texture scratch", size: [output.texture.width, output.texture.height], format: overlayFormat,
                usage: GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.COPY_SRC,
            });
            const tone = encoder.beginRenderPass({
                label: "Target view tone mapping",
                timestampWrites: timing && last ? { querySet: timing.querySet, endOfPassWriteIndex: timing.endOfPassWriteIndex } : undefined,
                colorAttachments: [{
                    view: output.scratch.createView(), clearValue: [0, 0, 0, 1], loadOp: written.has(output) ? "load" : "clear", storeOp: "store",
                }],
            });
            written.add(output);
            tone.setViewport(left, top, width, height, 0, 1);
            tone.setPipeline(toneMap);
            tone.setBindGroup(0, toneMapGroup(new Float32Array(post.buffer), slot.tone, target.hdrView, textures.get(lut)?.view));
            tone.draw(3);
            tone.end();
            encoder.copyTextureToTexture({ texture: output.scratch }, { texture: output.texture }, [output.texture.width, output.texture.height]);
        });
        viewDraws = [];
        // Sizes no view drew this frame go.
        for (const [key, target] of viewTargets)
            if (target.frame !== frameCount) {
                target.hdr.destroy();
                target.depth.destroy();
                viewTargets.delete(key);
            }
    }

    // Writes one layer of a mipmapped sRGB array and its mips, averaged in linear light.
    const writeLayer = (texture, size, layer, rgba, srgb = true) => {
        let level = { width: size, height: size, rgba };
        for (let mipLevel = 0; level.width >= 1; mipLevel++) {
            device.queue.writeTexture({ texture, mipLevel, origin: [0, 0, layer] }, level.rgba,
                { bytesPerRow: level.width * 4 }, [level.width, level.height]);
            if (level.width === 1) break;
            level = nextMip(level.rgba, level.width, level.height, srgb);
        }
    };
    // Replaces a frame storage buffer too small for this frame's data; the old one stays alive for commands already recorded.
    const fitStorage = (entry, bytes, label) => {
        if (entry.resource.buffer.size >= bytes) return false;
        entry.resource.buffer = buffer(label, 2 ** Math.ceil(Math.log2(bytes)), GPUBufferUsage.STORAGE);
        return true;
    };

    // ScreenSpacePasses' targets: two prepass depths that alternate as current and previous, the surface image, AO and
    // reflections at half resolution with two histories each, their full-resolution results, the Hi-Z depth bounds
    // and the mipmapped HDR image of the previous frame that the reflections read.
    function createScreenTargets(width, height, color) {
        screen?.textures.forEach(texture => texture.destroy());
        const half = [Math.ceil(width / 2), Math.ceil(height / 2)];
        const mipCount = (w, h) => Math.floor(Math.log2(Math.max(w, h))) + 1;
        const depths = [0, 1].map(slot => device.createTexture({
            label: `Vultured Web screen depth ${slot}`, size: [width, height], format: depthFormat,
            usage: GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.TEXTURE_BINDING,
        }));
        const surface = color("Vultured Web screen roughness and normals", [width, height], "rgba8unorm");
        const aoRaw = color("Vultured Web GTAO raw", half, "r16float");
        const aoHistory = [0, 1].map(slot => color(`Vultured Web GTAO history ${slot}`, half, "r16float"));
        const ao = color("Vultured Web GTAO", [width, height], "r16float");
        const reflectionRaw = color("Vultured Web SSR raw", half, hdrFormat);
        const reflectionHistory = [0, 1].map(slot => color(`Vultured Web SSR history ${slot}`, half, hdrFormat));
        const reflection = color("Vultured Web SSR", [width, height], hdrFormat);
        const bounds = [Math.max(1, width >> 1), Math.max(1, height >> 1)];
        const mipped = (label, size, format, mipLevelCount) => device.createTexture({
            label, size, format, mipLevelCount,
            usage: GPUTextureUsage.RENDER_ATTACHMENT | GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_DST,
        });
        const hiZ = mipped("Vultured Web Hi-Z depth bounds", bounds, "rg32float", mipCount(...bounds));
        const history = mipped("Vultured Web previous HDR", [width, height], hdrFormat, Math.min(reflectionHdrMips, mipCount(width, height)));
        const mip = (texture, level) => texture.createView({ baseMipLevel: level, mipLevelCount: 1 });
        const depthViews = depths.map(depthTexture => depthTexture.createView());
        const views = target => target.createView();
        const uniformEntry = { binding: 90, resource: { buffer: screenUniform } };
        const slots = [0, 1].map(slot => {
            const current = { binding: 91, resource: depthViews[slot] };
            const previous = { binding: 92, resource: depthViews[1 - slot] };
            return {
                depth: depthViews[slot],
                gtao: group(screenLayouts.gtao, [uniformEntry, current]),
                trace: group(screenLayouts.trace, [uniformEntry, current, previous, { binding: 93, resource: views(surface) },
                    { binding: 94, resource: views(hiZ) }, { binding: 95, resource: views(history) }, { binding: 98, resource: screenLinear }]),
                aoFilter: group(screenLayouts.filter, [uniformEntry, current, previous, { binding: 96, resource: views(aoRaw) },
                    { binding: 97, resource: views(aoHistory[1 - slot]) }]),
                reflectionFilter: group(screenLayouts.filter, [uniformEntry, current, previous,
                    { binding: 96, resource: views(reflectionRaw) }, { binding: 97, resource: views(reflectionHistory[1 - slot]) }]),
                aoUpsample: group(screenLayouts.upsample, [uniformEntry, current, { binding: 96, resource: views(aoHistory[slot]) }]),
                reflectionUpsample: group(screenLayouts.upsample, [uniformEntry, current,
                    { binding: 96, resource: views(reflectionHistory[slot]) }]),
                hizBase: group(screenLayouts.base, [{ binding: 100, resource: depthViews[slot] }]),
                aoHistory: views(aoHistory[slot]),
                reflectionHistory: views(reflectionHistory[slot]),
            };
        });
        return {
            textures: [...depths, surface, aoRaw, ...aoHistory, ao, reflectionRaw, ...reflectionHistory, reflection, hiZ, history],
            slots, surface: views(surface), ao: views(ao), reflection: views(reflection),
            aoRaw: views(aoRaw), reflectionRaw: views(reflectionRaw), history,
            hiZLevels: Array.from({ length: hiZ.mipLevelCount }, (_, level) => ({
                target: mip(hiZ, level),
                source: level ? group(screenLayouts.reduce, [{ binding: 101, resource: mip(hiZ, level - 1) }]) : null,
            })),
            historyLevels: Array.from({ length: history.mipLevelCount }, (_, level) => ({
                target: mip(history, level),
                source: group(screenLayouts.reduce, [{ binding: 101, resource: level ? mip(history, level - 1) : hdrView }]),
            })),
        };
    }

    const timer = timed ? createTimer(device, profile) : null;

    // Albedo, normal, metallic-roughness, occlusion, emission, height and toon ramp, in drawMesh order.
    const mapBindings = [1, 2, 3, 4, 5, 8, 9];
    // The float index of DrawData.outline.w, the inverted hull's width in pixels (0 draws no hull).
    const outlineWidthFloat = 55;

    // Custom shaders by number: the pipeline that stands in for each of the engine's sets once the browser compiled them, or
    // why it could not. Each is for one kind of surface, because a large pipeline takes the browser a second or more.
    const customShaders = new Map();
    let nextShaderDraw = null;

    // Compiles a copy of mesh.wgsl with source between its CUSTOM_SHADER lines.
    async function customModule(name, source, marker) {
        const [before, rest] = code.split("// CUSTOM_SHADER_BEGIN");
        const text = `${before}${source}${rest.split("// CUSTOM_SHADER_END")[1]}`.replace(/\/\/#engine[^]*?\/\/#end/g, "");
        const first = text.slice(0, text.indexOf(marker)).split("\n").length;
        const last = first + source.slice(source.indexOf(marker)).split("\n").length;
        // The errors come back below; left uncaptured they would stop the game.
        device.pushErrorScope("validation");
        const module = device.createShaderModule({ label: `Vultured Web ${name}`, code: text });
        await device.popErrorScope();
        const errors = (await module.getCompilationInfo()).messages.filter(message => message.type === "error");
        if (errors.length) throw new Error(errors.map(message =>
            `${message.lineNum > first && message.lineNum < last ? message.lineNum - first : 1}: error: ${message.message}`).join("\n"));
        return module;
    }

    const usePipelines = async (entry, compiled) => {
        entry.pipelines = new Map(await Promise.all(compiled.map(async ([set, made]) => [set, (await made)[0]])));
    };

    // The WGSL twin of a shader asset, by WebShader.Module's text.
    async function compileCustom(entry, name, source, marker, blended, mirrored, outlined) {
        const module = await customModule(name, source, marker);
        const faces = [mirrored ? "cw" : "ccw"];
        const compiled = blended ? [
            [transparent, surfacePipelines(true, module, customGeometryLayout, faces)],
            [weighted, weightedPipelines(module, customGeometryLayout, faces)],
        ] : [
            [opaque, surfacePipelines(false, module, customGeometryLayout, faces)],
            [prepass, prepassPipelines(module, customGeometryLayout, faces)],
            [shadows, depthPipelines("Vultured Web sun shadow", "shadow_vertex", module, customShadowLayout, faces)],
            [weatherShadows, depthPipelines("Vultured Web precipitation occlusion", "weather_vertex", module, customShadowLayout, faces)],
            ...outlined ? [[hulls, hullPipelines(module, customGeometryLayout, faces)]] : [],
        ];
        await usePipelines(entry, compiled);
    }

    async function compileTerrain(entry, source, marker) {
        const module = await customModule("terrain", source, marker);
        const faces = ["ccw"];
        await usePipelines(entry, [
            [opaque, surfacePipelines(false, module, terrainGeometryLayout, faces)],
            [prepass, prepassPipelines(module, terrainGeometryLayout, faces)],
            [shadows, depthPipelines("Vultured Web terrain sun shadow", "shadow_vertex", module, terrainShadowLayout, faces, true)],
            [weatherShadows, depthPipelines("Vultured Web terrain precipitation occlusion", "weather_vertex", module, terrainShadowLayout, faces, true)],
        ]);
    }

    // Each terrain's settings, weights, patch lists and layer images.
    const terrains = new Map();
    const terrainWeightSampler = device.createSampler({ magFilter: "linear", minFilter: "linear" });
    const terrainTexture = (label, format, side, layers, mipmaps = false) => device.createTexture({
        label, format, size: [side, side, layers], mipLevelCount: mipmaps ? Math.floor(Math.log2(side)) + 1 : 1,
        usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_DST,
    });

    function prepareTerrainDraw(slot, item, views, samplers) {
        const terrain = item.custom.terrain;
        slot.views = null; // The slot's group has another layout now.
        slot.group = group(terrainDrawLayout, [
            { binding: 0, resource: { buffer: slot.uniform } },
            ...views.slice(0, 5).map((resource, i) => ({ binding: mapBindings[i], resource })),
            ...samplers.slice(0, 5).map((resource, i) => ({ binding: 140 + i, resource })),
            { binding: 7, resource: { buffer: identityBuffer } },
            { binding: 120, resource: { buffer: noLayers.buffer } },
            { binding: 160, resource: { buffer: terrain.settings } },
            ...[terrain.weights, terrain.patches, terrain.colors, terrain.details].map((texture, i) =>
                ({ binding: 161 + i, resource: texture.createView(i === 1 ? {} : { dimension: "2d-array" }) })),
            { binding: 165, resource: terrainWeightSampler },
            { binding: 166, resource: sampler },
        ]);
    }

    function prepareCustomDraw(slot, item, views, samplers) {
        const { parameters, textures: ids } = item.custom;
        if (slot.parameters?.size !== parameters.byteLength) {
            slot.parameters?.destroy();
            slot.parameters = buffer("Vultured Web shader parameters", parameters.byteLength, GPUBufferUsage.UNIFORM);
        }
        device.queue.writeBuffer(slot.parameters, 0, parameters);
        const own = ids.map(id => textures.get(id));
        slot.views = null; // The slot's group has another layout now.
        slot.group = group(customDrawLayout, [
            { binding: 0, resource: { buffer: slot.uniform } },
            ...views.slice(0, 5).map((resource, i) => ({ binding: mapBindings[i], resource })),
            ...samplers.slice(0, 5).map((resource, i) => ({ binding: 140 + i, resource })),
            { binding: 7, resource: { buffer: slot.palette ?? identityBuffer } },
            { binding: 120, resource: { buffer: noLayers.buffer } },
            { binding: 160, resource: { buffer: slot.parameters } },
            ...own.flatMap((texture, i) => [
                { binding: 161 + i, resource: texture.view },
                { binding: 161 + customTextures + i, resource: texture.sampler ?? sampler },
            ]),
        ]);
    }

    function prepareDraw(index, item) {
        const { maps, data, palette, video } = item;
        const layers = (item.layers && layerSurfaces.get(item.layers)) || noLayers;
        const slot = slots[index] ??= { uniform: buffer("Vultured Web object", data.byteLength, GPUBufferUsage.UNIFORM) };
        if (palette.byteLength !== slot.paletteBytes) {
            slot.palette?.destroy();
            slot.palette = palette.byteLength ? buffer("Vultured Web joint palette", palette.byteLength, GPUBufferUsage.STORAGE) : null;
            slot.paletteBytes = palette.byteLength;
            slot.views = null;
        }
        if (slot.palette) device.queue.writeBuffer(slot.palette, 0, palette);
        const views = maps.map(id => textures.get(id).view);
        const samplers = maps.map(id => textures.get(id).sampler ?? sampler);
        const movie = video ? videoView(video) : null;
        if (movie) {
            views[0] = movie;
            samplers[0] = sampler;
            // Keep the video colors independent of light and preserve the authored tint.
            new DataView(data.buffer, data.byteOffset).setFloat32(152, -2, true);
        }
        device.queue.writeBuffer(slot.uniform, 0, data);
        if (item.custom?.terrain) prepareTerrainDraw(slot, item, views, samplers);
        else if (item.custom) prepareCustomDraw(slot, item, views, samplers);
        else if (!slot.views || slot.layers !== layers || views.some((view, i) => slot.views[i] !== view)) {
            slot.views = views;
            slot.layers = layers;
            slot.group = group(drawLayout, [
                { binding: 0, resource: { buffer: slot.uniform } },
                ...views.map((resource, i) => ({ binding: mapBindings[i], resource })),
                { binding: 6, resource: sampler },
                ...samplers.slice(0, 6).map((resource, i) => ({ binding: 140 + i, resource })),
                { binding: 7, resource: { buffer: slot.palette ?? identityBuffer } },
                { binding: 120, resource: { buffer: layers.buffer } },
                { binding: 121, resource: layers.mapsView },
                { binding: 122, resource: layers.patternsView },
            ]);
        }
        item.group = slot.group;
    }

    // The main camera draws only the ranges of the terrain it sees. Shadows have a level of detail of their own.
    function draw(pass, list, pipelineSet, mainView = false, shadow = false) {
        let active;
        for (const item of list) {
            const target = item.custom ? item.custom.shader.pipelines.get(pipelineSet) : pipelineSet[item.mirrored ? 1 : 0];
            if (target !== active) {
                pass.setPipeline(target);
                active = target;
            }
            const mesh = meshes.get(item.mesh);
            pass.setBindGroup(1, item.group);
            pass.setVertexBuffer(0, mesh.vertex);
            pass.setIndexBuffer(mesh.index, "uint32");
            if (!item.custom?.terrain) {
                const [first, count] = shadow ? item.shadowRange : item.range;
                pass.drawIndexed(count || mesh.indexCount, 1, first);
                continue;
            }
            const ranges = mainView ? item.custom.seen : item.custom.all;
            for (let i = 0; i < ranges.length; i += 3) pass.drawIndexed(ranges[i + 1], 1, ranges[i], ranges[i + 2]);
        }
    }

    // IblMaps.Record: the sky into each face, the mips as a blit makes them, then each roughness of the prefiltered cube
    // and the irradiance. The BRDF table is integrated once per device.
    function bakeEnvironment(encoder) {
        const face = (view, pipelineToUse, first, second, slot) => {
            const pass = encoder.beginRenderPass({ label: "Image-based lighting", colorAttachments: [{ view, loadOp: "clear", storeOp: "store" }] });
            pass.setPipeline(pipelineToUse);
            pass.setBindGroup(0, first);
            pass.setBindGroup(1, second, [slot * 256]);
            pass.draw(3);
            pass.end();
        };
        if (!brdfBaked) face(brdfTable.createView(), brdf, emptyGroup, iblFaceGroup, 0);
        brdfBaked = true;
        if (!bakeEnvironmentNow) return;
        for (let side = 0; side < 6; side++) face(faceView(environmentCube, 0, side), environmentSky, frameGroup, iblFaceGroup, side);
        for (let mip = 1; mip < environmentCube.mipLevelCount; mip++)
            for (let side = 0; side < 6; side++)
                face(faceView(environmentCube, mip, side), environmentDownsample, emptyGroup, levelGroups[mip - 1], side);
        for (let mip = 0; mip < prefilterMips; mip++)
            for (let side = 0; side < 6; side++)
                face(faceView(prefilteredCube, mip, side), prefilter, emptyGroup, environmentGroup, mip * 6 + side);
        for (let side = 0; side < 6; side++) face(faceView(irradianceCube, 0, side), irradiance, emptyGroup, environmentGroup, side);
    }

    // Each impulse, then each fixed step, reads one ripple grid and writes the other (WaterRenderer.RecordSimulation).
    function simulateWater(encoder) {
        const slots = waterDraws.reduce((sum, item) => sum + item.impulses.length / 4 + (item.steps > 0 ? 1 : 0), 0);
        if (!slots) return;
        if (rippleSteps.size < slots * 256) {
            rippleSteps.destroy();
            rippleSteps = buffer("Vultured Web ripple steps", slots * 2 * 256, GPUBufferUsage.UNIFORM);
            waters.forEach(surface => { surface.computeGroups = null; });
        }
        const values = new Float32Array(slots * 64);
        let slot = 0;
        const dispatches = [];
        for (const item of waterDraws) {
            for (let i = 0; i < item.impulses.length; i += 4) {
                values.set(item.impulses.subarray(i, i + 4), slot * 64);
                dispatches.push([item.surface, slot++, 1]);
            }
            if (item.steps > 0) {
                values.set([0, 0, 0, 0, item.courant, item.damping, 0, 0], slot * 64);
                dispatches.push([item.surface, slot++, item.steps]);
            }
        }
        device.queue.writeBuffer(rippleSteps, 0, values);
        const pass = encoder.beginComputePass({ label: "Water ripples" });
        pass.setPipeline(waterRipple);
        for (const [surface, index, count] of dispatches) {
            surface.computeGroups ??= [0, 1].map(current => group(rippleLayout, [
                { binding: 70, resource: { buffer: surface.grids[current] } },
                { binding: 71, resource: { buffer: surface.grids[1 - current] } },
                { binding: 72, resource: { buffer: rippleSteps, size: 32 } },
            ]));
            for (let i = 0; i < count; i++) {
                pass.setBindGroup(0, surface.computeGroups[surface.current], [index * 256]);
                pass.dispatchWorkgroups(rippleGroups, rippleGroups);
                surface.current = 1 - surface.current;
            }
        }
        pass.end();
    }

    // Water over a snapshot of the opaque scene, which it refracts and mirrors (Renderer.RecordWater on desktop).
    // Each water draw's values and bind group, used by the screen prepass and the water pass.
    function prepareWater() {
        const colorView = opaqueColor.createView();
        const depthCopy = opaqueDepth.createView();
        for (const item of waterDraws) {
            const { surface } = item;
            device.queue.writeBuffer(surface.uniform, 0, item.uniforms);
            item.group = group(waterLayout, [
                { binding: 40, resource: { buffer: surface.uniform } },
                { binding: 41, resource: { buffer: surface.grids[surface.current] } },
                { binding: 42, resource: textures.get(item.flow || -1).view },
                { binding: 43, resource: textures.get(item.normal || -1).view },
                { binding: 44, resource: waterSampler },
                { binding: 45, resource: colorView },
                { binding: 46, resource: depthCopy },
                { binding: 47, resource: opaqueSampler },
                { binding: 48, resource: { buffer: oceanBuffer } },
            ]);
            // WaterSurfaceUniforms.ReflectsScreen, in shore.y.
            const values = new Float32Array(item.uniforms.buffer, item.uniforms.byteOffset, waterUniformBytes / 4);
            item.reflectsScreen = values[21] > 0;
            item.aroundCamera = values[waterViewFloat] > 0;
        }
    }

    function drawWaterSurfaces(pass, list) {
        for (const item of list) {
            pass.setBindGroup(1, item.group);
            const mesh = meshes.get(item.mesh);
            pass.setVertexBuffer(0, mesh.vertex);
            pass.setIndexBuffer(mesh.index, "uint32");
            pass.drawIndexed(item.indexCount);
        }
    }

    function drawWater(encoder) {
        if (!waterDraws.length) return;
        const size = [hdr.width, hdr.height];
        encoder.copyTextureToTexture({ texture: hdr }, { texture: opaqueColor }, size);
        encoder.copyTextureToTexture({ texture: depth }, { texture: opaqueDepth }, size);
        const pass = encoder.beginRenderPass({
            label: "Water",
            colorAttachments: [{ view: hdrView, loadOp: "load", storeOp: "store" }],
            depthStencilAttachment: { view: depthView, depthLoadOp: "load", depthStoreOp: "store" },
        });
        pass.setPipeline(water);
        pass.setBindGroup(0, frameGroup);
        drawWaterSurfaces(pass, waterDraws);
        pass.end();
    }

    // The finished picture of a camera in the water, fogged and tinted (Renderer.RecordUnderwater).
    function drawUnderwater(encoder) {
        const around = waterDraws.find(item => item.aroundCamera);
        if (!around) return;
        const size = [hdr.width, hdr.height];
        encoder.copyTextureToTexture({ texture: hdr }, { texture: opaqueColor }, size);
        encoder.copyTextureToTexture({ texture: depth }, { texture: opaqueDepth }, size);
        const pass = encoder.beginRenderPass({
            label: "Underwater view", colorAttachments: [{ view: hdrView, loadOp: "clear", storeOp: "store" }],
        });
        pass.setPipeline(underwater);
        pass.setBindGroup(0, frameGroup);
        pass.setBindGroup(1, around.group);
        pass.draw(3);
        pass.end();
    }

    // Renderer.RecordScreenSpace: the prepass, then GTAO and the reflection trace, each filtered against its history and
    // upsampled (ScreenSpacePasses.Record).
    function recordScreenSpace(encoder, solid, ao, reflections) {
        const slot = screen.slots[screenSlot];
        device.queue.writeBuffer(screenUniform, 0, screenValues);
        const prepassPass = encoder.beginRenderPass({
            label: "Screen surface prepass",
            colorAttachments: [{ view: screen.surface, clearValue: [0, 0, 0, 0], loadOp: "clear", storeOp: "store" }],
            depthStencilAttachment: { view: slot.depth, depthClearValue: 1, depthLoadOp: "clear", depthStoreOp: "store" },
        });
        prepassPass.setBindGroup(0, frameGroup);
        draw(prepassPass, solid, prepass, true);
        const reflective = waterDraws.filter(item => item.reflectsScreen);
        if (reflections && reflective.length) {
            prepassPass.setPipeline(waterPrepass);
            prepassPass.setBindGroup(0, frameGroup);
            drawWaterSurfaces(prepassPass, reflective);
        }
        prepassPass.end();
        const fullscreen = (label, view, pipelineToUse, bindGroup) => {
            const pass = encoder.beginRenderPass({ label, colorAttachments: [{ view, loadOp: "clear", storeOp: "store" }] });
            pass.setPipeline(pipelineToUse);
            pass.setBindGroup(0, bindGroup);
            pass.draw(3);
            pass.end();
        };
        if (ao) {
            fullscreen("GTAO", screen.aoRaw, gtao, slot.gtao);
            fullscreen("GTAO filter", slot.aoHistory, aoFilter, slot.aoFilter);
            fullscreen("GTAO upsample", screen.ao, aoUpsample, slot.aoUpsample);
        }
        if (reflections) {
            screen.hiZLevels.forEach(({ target, source }) =>
                fullscreen("Hi-Z", target, source ? hizReduce : hizBase, source ?? slot.hizBase));
            fullscreen("SSR trace", screen.reflectionRaw, trace, slot.trace);
            fullscreen("SSR filter", slot.reflectionHistory, reflectionFilter, slot.reflectionFilter);
            fullscreen("SSR upsample", screen.reflection, reflectionUpsample, slot.reflectionUpsample);
        }
    }

    // ScreenSpacePasses.CaptureHdr: the finished scene and its mips, which next frame's reflections read.
    function captureReflectionHistory(encoder) {
        screen.historyLevels.forEach(({ target, source }, level) => {
            const pass = encoder.beginRenderPass({ label: "SSR HDR mip", colorAttachments: [{ view: target, loadOp: "clear", storeOp: "store" }] });
            pass.setPipeline(level ? hdrReduce : hdrCopy);
            pass.setBindGroup(0, source);
            pass.draw(3);
            pass.end();
        });
    }

    // The frame's particles after rain and snow, as Renderer records them: alpha batches back to front, then additive ones.
    function drawParticles(pass) {
        if (!particleDraw) return;
        const { instances, batches, axes } = particleDraw;
        particleDraw = undefined;
        if (!particleBuffer || particleBuffer.size < instances.byteLength) {
            particleBuffer?.destroy();
            particleBuffer = buffer("Vultured Web particles", Math.max(65536, instances.byteLength * 2), GPUBufferUsage.VERTEX);
        }
        device.queue.writeBuffer(particleBuffer, 0, instances);
        device.queue.writeBuffer(particleUniform, 0, axes);
        pass.setBindGroup(0, frameGroup);
        pass.setBindGroup(1, particleGroup);
        pass.setVertexBuffer(0, particleBuffer);
        let bound;
        for (let i = 0; i < batches.length; i += 4) {
            const [sprite, added, first, count] = batches.subarray(i, i + 4);
            if (added !== bound) pass.setPipeline(added ? particleAdditive : particleAlpha);
            bound = added;
            pass.setBindGroup(2, particleSpriteGroups.get(sprite) ?? particleSpriteGroup(sprite));
            pass.draw(6, count, 0, first);
        }
    }

    // The 2D lights of the frame and their shadow map, before the pass that draws the sprites.
    function prepareLights2D(encoder) {
        if (!spriteDraw) return;
        const { lights, outlines, edges } = spriteDraw;
        const fit = (current, bytes, label, usage) => {
            if (current && current.size >= bytes.byteLength) return current;
            current?.destroy();
            return buffer(label, Math.max(2048, bytes.byteLength * 2), usage);
        };
        const [oldLights, oldOutlines] = [light2DBuffer, light2DOutlines];
        light2DBuffer = fit(light2DBuffer, lights, "Vultured Web 2D lights", GPUBufferUsage.STORAGE);
        light2DOutlines = fit(light2DOutlines, outlines, "Vultured Web 2D light outlines", GPUBufferUsage.STORAGE);
        light2DEdges = fit(light2DEdges, edges, "Vultured Web 2D shadow edges", GPUBufferUsage.VERTEX);
        if (light2DBuffer !== oldLights || light2DOutlines !== oldOutlines) {
            light2DGroup = group(light2DLayout, [
                { binding: 150, resource: { buffer: light2DBuffer } },
                { binding: 151, resource: { buffer: light2DOutlines } },
                { binding: 152, resource: light2DShadowView },
            ]);
        }
        device.queue.writeBuffer(light2DBuffer, 0, lights);
        if (outlines.byteLength) device.queue.writeBuffer(light2DOutlines, 0, outlines);
        if (!edges.byteLength) return;
        device.queue.writeBuffer(light2DEdges, 0, edges);
        const pass = encoder.beginRenderPass({
            label: "2D light shadows", colorAttachments: [],
            depthStencilAttachment: { view: light2DShadowView, depthClearValue: 1, depthLoadOp: "clear", depthStoreOp: "store" },
        });
        pass.setPipeline(light2DShadows);
        pass.setVertexBuffer(0, light2DEdges);
        pass.draw(12, edges.byteLength / 32);
        pass.end();
    }

    // The frame's sprites after the transparent meshes, as Renderer records them, in the order SpriteBatcher sorted them.
    function drawSprites(pass) {
        if (!spriteDraw) return;
        const { instances, batches, spaces, skinVertices, skinIndices, skinData } = spriteDraw;
        spriteDraw = undefined;
        if (!spriteBuffer || spriteBuffer.size < instances.byteLength) {
            spriteBuffer?.destroy();
            spriteBuffer = buffer("Vultured Web sprites", Math.max(65536, instances.byteLength * 2), GPUBufferUsage.VERTEX);
        }
        if (!spriteSpaces || spriteSpaces.size < spaces.byteLength) {
            spriteSpaces?.destroy();
            spriteSpaces = buffer("Vultured Web sprite spaces", Math.max(4096, spaces.byteLength * 2), GPUBufferUsage.VERTEX);
        }
        if (instances.byteLength) device.queue.writeBuffer(spriteBuffer, 0, instances);
        device.queue.writeBuffer(spriteSpaces, 0, spaces);
        if (skinIndices.byteLength) uploadSpriteSkins(skinVertices, skinIndices, skinData);
        pass.setBindGroup(0, frameGroup);
        pass.setBindGroup(2, light2DGroup);
        let bound, boundChunk, boundSpace;
        for (let i = 0; i < batches.length; i += 10) {
            const [texture, normal, lit, first, count, chunk, space, emission, added, skin] = batches.subarray(i, i + 10);
            if (skin) {
                pass.setPipeline(bound = (added ? spriteSkinAdded : spriteSkinAlpha)[lit]);
                pass.setVertexBuffer(0, spriteSkinVertices);
                pass.setIndexBuffer(spriteSkinIndices, "uint32");
                pass.setBindGroup(1, spriteGroups.get(`${texture},${normal},${emission}`) ?? spriteGroup(texture, normal, emission));
                pass.setBindGroup(3, spriteSkinGroup);
                pass.drawIndexed(count, 1, first);
                boundChunk = undefined;
                continue;
            }
            if (chunk !== boundChunk) pass.setVertexBuffer(0, chunk ? spriteChunks.get(chunk) : spriteBuffer);
            if (space !== boundSpace) pass.setVertexBuffer(1, spriteSpaces, space * 96);
            [boundChunk, boundSpace] = [chunk, space];
            const wanted = added ? lit ? spriteLitAdded : spriteUnlitAdded : lit ? spriteLit : spriteUnlit;
            if (wanted !== bound) pass.setPipeline(bound = wanted);
            pass.setBindGroup(1, spriteGroups.get(`${texture},${normal},${emission}`) ?? spriteGroup(texture, normal, emission));
            pass.draw(6, count, 0, first);
        }
    }

    function uploadSpriteSkins(vertices, indices, data) {
        const { VERTEX, INDEX, STORAGE } = GPUBufferUsage;
        const room = (old, bytes, label, usage) => {
            if (old && old.size >= bytes.byteLength) return old;
            old?.destroy();
            return buffer(label, Math.max(16384, bytes.byteLength * 2), usage);
        };
        spriteSkinVertices = room(spriteSkinVertices, vertices, "Vultured Web sprite rig vertices", VERTEX);
        spriteSkinIndices = room(spriteSkinIndices, indices, "Vultured Web sprite rig indices", INDEX);
        const bones = room(spriteSkinData, data, "Vultured Web sprite rig bones", STORAGE);
        if (bones !== spriteSkinData) spriteSkinGroup = group(spriteSkinLayout, [{ binding: 153, resource: { buffer: spriteSkinData = bones } }]);
        device.queue.writeBuffer(spriteSkinVertices, 0, vertices);
        device.queue.writeBuffer(spriteSkinIndices, 0, indices);
        device.queue.writeBuffer(spriteSkinData, 0, data);
    }

    function spriteGroup(texture, normal, emission) {
        const result = group(spriteLayout, [
            { binding: 134, resource: textures.get(texture).view },
            { binding: 135, resource: textures.get(texture).sampler ?? particleSampler },
            { binding: 136, resource: textures.get(normal).view },
            { binding: 137, resource: textures.get(normal).sampler ?? particleSampler },
            { binding: 138, resource: textures.get(emission).view },
            { binding: 139, resource: textures.get(emission).sampler ?? particleSampler },
            { binding: 9, resource: textures.get(normal).view },
        ]);
        spriteGroups.set(`${texture},${normal},${emission}`, result);
        return result;
    }

    // The frame's trail ribbons after rain and snow and before the particles, as Renderer records them: alpha strips back
    // to front, then additive ones.
    function drawTrails(pass) {
        if (!trailDraw) return;
        const { vertices, batches } = trailDraw;
        trailDraw = undefined;
        if (!trailBuffer || trailBuffer.size < vertices.byteLength) {
            trailBuffer?.destroy();
            trailBuffer = buffer("Vultured Web trail vertices", Math.max(65536, vertices.byteLength * 2), GPUBufferUsage.VERTEX);
        }
        const softness = new Float32Array(batches.length / 5);
        const bits = new Float32Array(batches.buffer, batches.byteOffset, batches.length);
        for (let i = 0; i < softness.length; i++) softness[i] = bits[i * 5 + 4];
        if (!trailSoftness || trailSoftness.size < softness.byteLength) {
            trailSoftness?.destroy();
            trailSoftness = buffer("Vultured Web trail softness", Math.max(256, softness.byteLength * 2), GPUBufferUsage.VERTEX);
        }
        device.queue.writeBuffer(trailBuffer, 0, vertices);
        device.queue.writeBuffer(trailSoftness, 0, softness);
        pass.setBindGroup(0, frameGroup);
        pass.setBindGroup(1, particleGroup);
        pass.setVertexBuffer(0, trailBuffer);
        pass.setVertexBuffer(1, trailSoftness);
        let bound;
        for (let i = 0; i < softness.length; i++) {
            const [texture, added, first, count] = batches.subarray(i * 5, i * 5 + 4);
            if (added !== bound) pass.setPipeline(added ? trailAdditive : trailAlpha);
            bound = added;
            pass.setBindGroup(2, trailTextureGroups.get(texture) ?? trailTextureGroup(texture));
            pass.draw(count, 1, first, i);
        }
    }

    function trailTextureGroup(texture) {
        const result = group(particleSpriteLayout, [
            { binding: 132, resource: textures.get(texture).view },
            { binding: 133, resource: textures.get(texture).sampler ?? trailSampler },
        ]);
        trailTextureGroups.set(texture, result);
        return result;
    }

    function particleSpriteGroup(sprite) {
        const result = group(particleSpriteLayout, [
            { binding: 132, resource: textures.get(sprite).view },
            { binding: 133, resource: textures.get(sprite).sampler ?? particleSampler },
        ]);
        particleSpriteGroups.set(sprite, result);
        return result;
    }

    // The frame's world text after rain and snow, as Renderer records it: depth-tested batches, then those drawn on top.
    function drawWorldText(pass) {
        if (!worldTextDraw) return;
        const { instances, batches, style } = worldTextDraw;
        worldTextDraw = undefined;
        if (!worldTextBuffer || worldTextBuffer.size < instances.byteLength) {
            worldTextBuffer?.destroy();
            worldTextBuffer = buffer("Vultured Web world text glyphs", Math.max(16384, instances.byteLength * 2), GPUBufferUsage.VERTEX);
        }
        device.queue.writeBuffer(worldTextBuffer, 0, instances);
        device.queue.writeBuffer(worldTextUniform, 0, style);
        pass.setBindGroup(0, frameGroup);
        pass.setVertexBuffer(0, worldTextBuffer);
        for (let i = 0; i < batches.length; i += 4) {
            const [atlas, first, count, onTop] = batches.subarray(i, i + 4);
            pass.setPipeline(onTop ? worldTextOnTop : worldTextDepthTested);
            pass.setBindGroup(1, worldTextGroups.get(atlas) ?? worldTextGroup(atlas));
            pass.draw(6, count, 0, first);
        }
    }

    function worldTextGroup(atlas) {
        const result = group(worldTextLayout, [
            { binding: 110, resource: { buffer: worldTextUniform } },
            { binding: 111, resource: textures.get(atlas).view },
            { binding: 112, resource: worldTextSampler },
        ]);
        worldTextGroups.set(atlas, result);
        return result;
    }

    // Copies the finished picture into the canvas of a photo or a clip. It averages in linear light, so a picture of half the
    // size is the exact mean of four pixels.
    let tapPipeline;
    const tapContexts = new WeakMap();
    function recordTaps(encoder, target, hud) {
        const due = taps.filter(tap => tap.hud === hud && tap.due());
        if (!due.length) return due;
        if (!tapPipeline) {
            const module = device.createShaderModule({ label: "Vultured Web capture", code: `
                @group(0) @binding(0) var picture: texture_2d<f32>;
                @group(0) @binding(1) var smoothly: sampler;
                struct Corner { @builtin(position) position: vec4f, @location(0) uv: vec2f }
                @vertex fn corner(@builtin(vertex_index) index: u32) -> Corner {
                    let uv = vec2f(f32((index << 1) & 2), f32(index & 2));
                    return Corner(vec4f(uv.x * 2 - 1, 1 - uv.y * 2, 0, 1), uv);
                }
                @fragment fn copy(@location(0) uv: vec2f) -> @location(0) vec4f { return vec4f(textureSampleLevel(picture, smoothly, uv, 0).rgb, 1); }` });
            tapPipeline = device.createRenderPipeline({
                label: "Capture", layout: "auto", vertex: { module }, fragment: { module, targets: [{ format: overlayFormat }] },
            });
        }
        const source = target.createView({ format: overlayFormat });
        for (const { canvas: surface } of due) {
            let context = tapContexts.get(surface);
            if (!context) {
                context = surface.getContext("webgpu");
                context.configure({ device, format, alphaMode: "opaque", viewFormats: [overlayFormat] });
                tapContexts.set(surface, context);
            }
            const pass = encoder.beginRenderPass({
                label: "Capture",
                colorAttachments: [{ view: context.getCurrentTexture().createView({ format: overlayFormat }), clearValue: [0, 0, 0, 1], loadOp: "clear", storeOp: "store" }],
            });
            pass.setPipeline(tapPipeline);
            pass.setBindGroup(0, device.createBindGroup({
                layout: tapPipeline.getBindGroupLayout(0),
                entries: [{ binding: 0, resource: source }, { binding: 1, resource: overlaySampler }],
            }));
            pass.setViewport(...fitInside(target.width, target.height, surface.width, surface.height), 0, 1);
            pass.draw(3);
            pass.end();
        }
        return due;
    }

    function endFrame() {
        statements.forEach((item, index) => prepareDraw(index, item));
        refreshMovies();
        for (let i = statements.length; i < slots.length; i++) {
            slots[i].uniform.destroy();
            slots[i].palette?.destroy();
            slots[i].parameters?.destroy();
        }
        slots.length = statements.length;
        const solid = statements.filter(item => !item.blended);
        const alpha = statements.filter(item => item.blended).sort((a, b) => b.distance - a.distance);
        const encoder = device.createCommandEncoder({ label: "Vultured Web frame" });
        const backdropRadius = overlayDraw?.backdropRadius ?? 0;
        const viewCount = viewDraws.length;
        const measure = timer?.begin(castShadow, fogEnabled, weatherActive, backdropRadius > 0, viewCount > 0);
        bakeEnvironment(encoder);
        if (weatherActive) {
            // Opaque geometry under the sky, seen from above: rain, wetness and snow stop beneath it.
            const pass = encoder.beginRenderPass({
                label: "Weather occlusion", colorAttachments: [], timestampWrites: measure?.(4),
                depthStencilAttachment: { view: weatherView, depthClearValue: 1, depthLoadOp: "clear", depthStoreOp: "store" },
            });
            pass.setBindGroup(0, globalGroup);
            draw(pass, solid.filter(item => item.occludes), weatherShadows, false, true);
            pass.end();
        }
        if (castShadow) {
            const pass = encoder.beginRenderPass({
                label: "Sun shadow", colorAttachments: [], timestampWrites: measure?.(0),
                depthStencilAttachment: { view: shadowEntry.resource, depthClearValue: 1, depthLoadOp: "clear", depthStoreOp: "store" },
            });
            pass.setBindGroup(0, globalGroup);
            draw(pass, solid.filter(item => item.lightChannels & sunShadowChannels), shadows, false, true);
            pass.end();
        }
        if (cloudShadows) {
            const pass = encoder.beginRenderPass({
                label: "Cloud shadows", colorAttachments: [{ view: cloudShadowView, loadOp: "clear", storeOp: "store" }],
            });
            pass.setPipeline(cloudShadowPipeline);
            pass.setBindGroup(0, cloudShadowGroup);
            pass.draw(3);
            pass.end();
        }
        if (fogEnabled) {
            // Scattering per froxel, reprojecting the other slot's history, then integration along each froxel column.
            const pass = encoder.beginComputePass({ label: "Volumetric fog", timestampWrites: measure?.(3) });
            pass.setBindGroup(0, lightingGroup);
            pass.setPipeline(fogInject);
            pass.setBindGroup(1, injectGroups[fogSlot]);
            pass.dispatchWorkgroups(Math.ceil(fogSize[0] / 8), Math.ceil(fogSize[1] / 8), fogSlices);
            pass.setPipeline(fogIntegrate);
            pass.setBindGroup(1, integrateGroups[fogSlot]);
            pass.dispatchWorkgroups(Math.ceil(fogSize[0] / 8), Math.ceil(fogSize[1] / 8), 1);
            pass.end();
            fogSlot = 1 - fogSlot;
        }
        recordViews(encoder, solid, alpha, viewCount ? measure?.(6) : undefined);
        simulateWater(encoder);
        prepareWater();
        // Frame floats screen_space: the AO strength and whether reflections are on.
        const [aoStrength, reflectionsOn] = screenValues ? frameScreenSpace : [0, 0];
        if (screenValues) recordScreenSpace(encoder, solid, aoStrength > 0, reflectionsOn > 0);
        // One timing spans the scene passes: the first writes the start, the last the end.
        const sceneTiming = measure?.(1);
        const scene = encoder.beginRenderPass({
            label: "Opaque geometry",
            timestampWrites: sceneTiming && { querySet: sceneTiming.querySet, beginningOfPassWriteIndex: sceneTiming.beginningOfPassWriteIndex },
            colorAttachments: [{ view: hdrView, clearValue: [0, 0, 0, 1], loadOp: "clear", storeOp: "store" }],
            depthStencilAttachment: { view: depthView, depthClearValue: 1, depthLoadOp: "clear", depthStoreOp: "store" },
        });
        scene.setBindGroup(0, frameGroup);
        draw(scene, solid, opaque, true);
        // Inverted hull outlines (Renderer.RecordOutlineHulls): the back faces pushed out by the material's width in pixels.
        draw(scene, solid.filter(item => item.hull), hulls);
        scene.end();
        const clouds = cloudGroups[cloudValues ? cloudWrite : 0];
        if (cloudValues) {
            // Renderer.RecordClouds: march the clouds at half resolution where the opaque pass left sky, then blend them
            // with the reprojected history.
            if (!cloudHistoryValid) cloudValues[cloudHistoryValidFloat] = 0;
            cloudHistoryValid = true;
            device.queue.writeBuffer(cloudUniform, 0, cloudValues);
            const cloudPass = (label, pipeline, bindGroup, targets) => {
                const pass = encoder.beginRenderPass({
                    label, colorAttachments: targets.map(view => ({ view, clearValue: [0, 0, 0, 1], loadOp: "clear", storeOp: "store" })),
                });
                pass.setPipeline(pipeline);
                pass.setBindGroup(0, frameGroup);
                pass.setBindGroup(1, bindGroup);
                pass.draw(3);
                pass.end();
            };
            cloudPass("Cloud march", cloudMarch, clouds.march, [clouds.targets.raw, clouds.targets.distance]);
            cloudPass("Cloud temporal", cloudTemporal, clouds.temporal, [clouds.targets.accumulated]);
        } else cloudHistoryValid = false;
        const skyPass = encoder.beginRenderPass({
            label: "Sky",
            colorAttachments: [{ view: hdrView, loadOp: "load", storeOp: "store" }],
            depthStencilAttachment: { view: depthView, depthReadOnly: true },
        });
        skyPass.setPipeline(sky);
        skyPass.setBindGroup(0, frameGroup);
        skyPass.setBindGroup(1, clouds.sky);
        skyPass.draw(3);
        skyPass.end();
        drawWater(encoder);
        prepareLights2D(encoder);
        if (weightedMain) drawWeighted(encoder, alpha, frameGroup, hdrView, depthView, hdr.width, hdr.height);
        freeWeightedTargets();
        // Transparent surfaces, then rain, snow and particles, which fade where they meet the depth the opaque pass left.
        const blended = encoder.beginRenderPass({
            label: "Transparent, precipitation and particles",
            timestampWrites: sceneTiming && { querySet: sceneTiming.querySet, endOfPassWriteIndex: sceneTiming.endOfPassWriteIndex },
            colorAttachments: [{ view: hdrView, loadOp: "load", storeOp: "store" }],
            depthStencilAttachment: { view: depthView, depthReadOnly: true },
        });
        blended.setBindGroup(0, frameGroup);
        if (!weightedMain) draw(blended, alpha, transparent);
        drawSprites(blended);
        if (precipitationCounts.some(count => count > 0)) {
            blended.setPipeline(precipitation);
            blended.setBindGroup(0, frameGroup);
            precipitationCounts.forEach((count, kind) => {
                if (!count) return;
                blended.setBindGroup(1, precipitationGroups[kind]);
                blended.draw(6, count);
            });
        }
        drawTrails(blended);
        drawParticles(blended);
        drawWorldText(blended);
        blended.end();
        if (screenValues) {
            if (reflectionsOn > 0) captureReflectionHistory(encoder);
            screenSlot = 1 - screenSlot;
        }
        drawUnderwater(encoder);

        const target = context.getCurrentTexture();
        const output = target.createView({ format: overlayFormat });
        // PostProcess.Record: bloom, tone mapping with grading, then FXAA, which needs the finished picture as input.
        const effects = postValues.subarray(8, 12);
        const withFxaa = effects[1] > 0;
        postTexels.forEach(([x, y], slot) => postSlots.set([x, y, slot === 2 * bloomLevels - 1 ? effects[0] : 1, 0], slot * postSlot / 4));
        // The upscale reads the tone-mapped picture through FXAA's group, with values of its own after the texel size.
        const pixels = picture?.scale > 0;
        if (pixels) postSlots.set([picture.left, picture.top, picture.scale, 0], 2 * bloomLevels * postSlot / 4 + 4);
        const toneGroup = toneMapGroup(postValues, toneBuffer, hdrView, textures.get(postLut)?.view);
        // PostProcess.RecordSunEffects: the sun mask, then shafts and flare added to the HDR image before bloom.
        const [sunU, sunV, aspect, rays, flare] = sunValues;
        [0, rays, flare].forEach((strength, i) =>
            postSlots.set([0, 0, strength, 0, sunU, sunV, aspect, 0], (sunPostSlot + i) * postSlot / 4));
        device.queue.writeBuffer(postBuffer, 0, postSlots);
        const timing = measure?.(2);
        let firstPost = true;
        const postPass = (label, view, load, pipeline, bindGroup, last) => {
            const timestampWrites = timing && (firstPost || last) ? {
                querySet: timing.querySet,
                ...(firstPost ? { beginningOfPassWriteIndex: timing.beginningOfPassWriteIndex } : {}),
                ...(last ? { endOfPassWriteIndex: timing.endOfPassWriteIndex } : {}),
            } : undefined;
            firstPost = false;
            const pass = encoder.beginRenderPass({
                label, timestampWrites, colorAttachments: [{ view, loadOp: load ? "load" : "clear", storeOp: "store" }],
            });
            pass.setPipeline(pipeline);
            pass.setBindGroup(0, bindGroup);
            pass.draw(3);
            pass.end();
        };
        const levels = postGroups.targets;
        if (rays > 0 || flare > 0) {
            postPass("Sun mask", postGroups.sunMaskView, false, sunMask, postGroups.sunMask);
            if (rays > 0) postPass("God rays", hdrView, true, godRays, postGroups.godRays);
            if (flare > 0) postPass("Lens flare", hdrView, true, lensFlare, postGroups.lensFlare);
        }
        postGroups.down.forEach((bindGroup, i) => postPass("Bloom down", levels[i], false, bloomDown, bindGroup));
        const readMeter = effects[2] > 0 ? copyForMeter(encoder, bloom.at(-1), effects[3]) : undefined;
        // Walk back up, adding each blurred level onto the sharper one above it, and finally onto the HDR image.
        postGroups.up.forEach((bindGroup, i) => postPass("Bloom up", levels[bloomLevels - 2 - i], true, bloomUp, bindGroup));
        postPass("Bloom", hdrView, true, bloomUp, postGroups.add);
        // Either of the last two passes stretches a scaled picture, since both sample it smoothly.
        const direct = !withFxaa && !pixels;
        postPass("Tone mapping", direct ? output : postGroups.ldrView, false, toneMap, toneGroup, direct);
        if (pixels) postPass("Pixel upscale", output, false, pixelUpscale, postGroups.fxaa, true);
        else if (withFxaa) postPass("FXAA", output, false, fxaa, postGroups.fxaa, true);
        const tapped = recordTaps(encoder, target, false);
        if (overlayDraw?.batches.length && overlayGroup) {
            const { vertices, batches, scale } = overlayDraw;
            const backdropGroup = backdropRadius > 0 ? recordBackdrop(encoder, target, backdropRadius, measure?.(5)) : undefined;
            if (!overlayBuffer || overlayBuffer.size < vertices.byteLength) {
                overlayBuffer?.destroy();
                overlayBuffer = buffer("Vultured Web Canvas2D vertices", Math.max(65536, vertices.byteLength * 2), GPUBufferUsage.VERTEX);
            }
            device.queue.writeBuffer(overlayBuffer, 0, vertices);
            device.queue.writeBuffer(overlayUniform, 0, new Float32Array([2 * scale / canvas.width, -2 * scale / canvas.height, -1, 1]));
            const pass = encoder.beginRenderPass({
                label: "Canvas2D",
                colorAttachments: [{ view: output, loadOp: "load", storeOp: "store" }],
            });
            pass.setPipeline(overlay);
            pass.setVertexBuffer(0, overlayBuffer);
            // Each batch: first vertex, vertex count, scissor (x, y, width, height), then -1 for the font atlas, -2 for the
            // blurred backdrop, which draws nothing at a radius of zero as on desktop, or an image texture.
            let bound;
            for (let i = 0; i < batches.length; i += 7) {
                const [first, count, x, y, width, height, image] = batches.subarray(i, i + 7);
                if (!count || width <= 0 || height <= 0 || (image === -2 && !backdropGroup)) continue;
                if (image !== bound) pass.setBindGroup(0, image === -2 ? backdropGroup : image < 0 ? overlayGroup : overlayImageGroup(image));
                bound = image;
                pass.setScissorRect(x, y, Math.min(width, canvas.width - x), Math.min(height, canvas.height - y));
                pass.draw(count, 1, first);
            }
            pass.end();
        }
        overlayDraw = undefined;
        tapped.push(...recordTaps(encoder, target, true));
        if (measure) timer.resolve(encoder);
        const readback = capture;
        capture = undefined;
        if (readback) readback.copy(encoder, target);
        device.queue.submit([encoder.finish()]);
        for (const tap of tapped) tap.drawn();
        readMeter?.();
        if (measure) timer.read(castShadow, fogEnabled, weatherActive, backdropRadius > 0, viewCount > 0);
        readback?.read();
        frameCount++;
    }

    return {
        resize,
        /** The largest canvas the device draws, in pixels to a side. */
        maxSize: device.limits.maxTextureDimension2D,
        blockCompression,
        lost: device.lost,
        lose: () => device.destroy(),
        stats: () => ({ frames: frameCount, meshes: meshes.size, textures: textures.size - 1, videos: movies.size,
            timed, adapter: adapter.info.description }),
        capturePixel() {
            if (capture) throw new Error("A readback is already pending.");
            return new Promise((resolve, reject) => {
                const read = device.createBuffer({ size: 256 * 4, usage: GPUBufferUsage.COPY_DST | GPUBufferUsage.MAP_READ });
                capture = {
                    copy(encoder, texture) {
                        encoder.copyTextureToBuffer({ texture, origin: [Math.floor(canvas.width / 2), Math.floor(canvas.height / 2)] },
                            { buffer: read, bytesPerRow: 256 }, [1, 1]);
                    },
                    read() {
                        read.mapAsync(GPUMapMode.READ).then(() => resolve([...new Uint8Array(read.getMappedRange(), 0, 4)]), reject)
                            .finally(() => read.destroy());
                    },
                    cancel() { read.destroy(); reject(new Error("Device lost during readback.")); },
                };
            });
        },
        removeVideo(id) {
            movies.get(id)?.texture.destroy();
            movies.delete(id);
        },
        dispose() {
            if (disposed) return;
            disposed = true;
            capture?.cancel();
            context.unconfigure();
            device.destroy();
        },
        imports: {
            ...createFrameCapture(device),
            pixelPicture(width, height, left, top, scale) {
                picture = width > 0 ? { width, height, left, top, scale } : undefined;
                fitTargets();
            },
            weightedTransparency(on) { weightedMain = on; },
            pictureDetail(shadowSide, fogWidth, fogHeight) {
                if (fitDetail(shadowSide, fogWidth, fogHeight) && screen) buildFrameGroup();
            },
            beginFrame(frame, lights, shadow, fog, post, precipitation, clouds, write, sun, environment, screenSpace, lut) {
                screenValues = screenSpace.byteLength ? screenSpace.slice() : undefined;
                frameScreenSpace = new Float32Array(frame.slice().buffer, frameScreenSpaceFloat * 4, 2);
                bakeEnvironmentNow = environment;
                precipitationCounts = [...precipitation];
                cloudValues = clouds.byteLength ? new Float32Array(clouds.slice().buffer) : undefined;
                cloudWrite = write;
                sunValues = new Float32Array(sun.slice().buffer, 0, 5);
                waterDraws = [];
                postValues = new Float32Array(post.slice().buffer);
                postLut = lut;
                weatherActive = new Float32Array(frame.slice().buffer)[weatherRangeFloat] > 0;
                cloudShadows = new Float32Array(frame.slice().buffer)[cloudShadowFloat] > 0;
                device.queue.writeBuffer(frameBuffer, 0, frame);
                device.queue.writeBuffer(frameBuffer, frame.byteLength, lights);
                lastLights = lights.slice();
                sunShadowChannels = new Uint32Array(frame.slice().buffer)[sunShadowChannelsWord];
                fogEnabled = fog.byteLength > 0;
                if (fogEnabled) device.queue.writeBuffer(fogUniform, 0, fog);
                statements = [];
                castShadow = shadow;
            },
            lightImage(layer, rgba) {
                writeLayer(lightImages, lightImageSize, layer, rgba);
            },
            lightProfiles(tables) {
                if (fitStorage(profileEntry, tables.byteLength, "Vultured Web light profiles")) {
                    buildFrameGroup();
                    lightingGroup = group(lightingLayout, lightingResources);
                }
                device.queue.writeBuffer(profileEntry.resource.buffer, 0, tables);
            },
            decalImage(layer, rgba) {
                writeLayer(decalImages, decalImageSize, layer, rgba);
            },
            // The frame's visible decals and screen tiles from DecalBatcher; no decals clears the tile header.
            decals(count, decals, tiles) {
                const tileBytes = count ? tiles : new Uint8Array(decalTileHeaderBytes);
                const grown = fitStorage(decalEntry, Math.max(decals.byteLength, decalBytes), "Vultured Web decals")
                    | fitStorage(decalTileEntry, tileBytes.byteLength, "Vultured Web decal tiles");
                if (grown) buildFrameGroup();
                if (count) device.queue.writeBuffer(decalEntry.resource.buffer, 0, decals);
                device.queue.writeBuffer(decalTileEntry.resource.buffer, 0, tileBytes);
            },
            groundTexture(size, levels) {
                createGroundTexture(size, levels);
                if (screen) buildFrameGroup();
            },
            // One tile with its mips, largest first, two half floats a texel.
            groundTile(column, row, size, chain) {
                const bytes = chain.slice();
                for (let mip = 0, offset = 0; size > 0; mip++, size >>= 1) {
                    device.queue.writeTexture({ texture: groundTexture, mipLevel: mip, origin: [column * size, row * size] },
                        bytes, { offset, bytesPerRow: size * 4 }, [size, size]);
                    offset += size * size * 4;
                }
            },
            // Makes room for the baked pictures of the scenes' reflection probes; reflectionPicture then fills each.
            reflectionPictures(size, count) {
                createProbePictures(size, count);
                buildFrameGroup();
            },
            // One probe's picture: its mips from size down to 1, each with its six faces, into the array's last mips.
            reflectionPicture(layer, size, texels) {
                const bytes = texels.slice();
                let offset = 0;
                for (let mip = probePictures.mipLevelCount - 1 - Math.log2(size); size >= 1; mip++, size /= 2) {
                    device.queue.writeTexture({ texture: probePictures, mipLevel: mip, origin: [0, 0, 6 * layer] }, bytes,
                        { offset, bytesPerRow: size * 4, rowsPerImage: size }, [size, size, 6]);
                    offset += 6 * size * size * 4;
                }
            },
            reflectionProbes(probes) {
                device.queue.writeBuffer(probeUniform, 0, probes);
            },
            // The surface graphs' node table, sent only when it changes.
            surfaceGraphs(rows) {
                if (fitStorage(graphEntry, rows.byteLength, "Vultured Web surface graphs")) buildFrameGroup();
                device.queue.writeBuffer(graphEntry.resource.buffer, 0, rows);
            },
            ltcTable(texels) {
                device.queue.writeTexture({ texture: ltc }, texels, { bytesPerRow: ltcSize * 8, rowsPerImage: ltcSize },
                    [ltcSize, ltcSize, 2]);
            },
            addMesh(vertices, indices) {
                const id = nextResource++;
                meshes.set(id, {
                    vertex: upload(vertices, GPUBufferUsage.VERTEX, "Vultured Web vertices"),
                    index: upload(indices, GPUBufferUsage.INDEX, "Vultured Web indices"),
                    indexCount: indices.byteLength / 4,
                });
                return id;
            },
            // A script edited the mesh: write the new geometry in place, or into buffers twice as large when it outgrew them.
            updateMesh(id, vertices, indices) {
                const mesh = meshes.get(id);
                const write = (key, bytes, usage, label) => {
                    if (bytes.byteLength > mesh[key].size) {
                        mesh[key].destroy();
                        mesh[key] = buffer(label, Math.max(bytes.byteLength, 2 * mesh[key].size), usage);
                    }
                    if (bytes.byteLength) device.queue.writeBuffer(mesh[key], 0, bytes);
                };
                write("vertex", vertices, GPUBufferUsage.VERTEX, "Vultured Web vertices");
                write("index", indices, GPUBufferUsage.INDEX, "Vultured Web indices");
                mesh.indexCount = indices.byteLength / 4;
            },
            updateMeshRange(id, offset, vertices) {
                device.queue.writeBuffer(meshes.get(id).vertex, offset, vertices);
            },
            updateMeshVertices(id, vertices) {
                device.queue.writeBuffer(meshes.get(id).vertex, 0, vertices);
            },
            releaseMesh(id) {
                const mesh = meshes.get(id);
                mesh.vertex.destroy();
                mesh.index.destroy();
                meshes.delete(id);
            },
            addTexture,
            textureSampler,
            addTextureLevels,
            releaseTexture(id) {
                worldTextGroups.delete(id);
                particleSpriteGroups.delete(id);
                trailTextureGroups.delete(id);
                for (const key of spriteGroups.keys()) if (key.split(",").includes(String(id))) spriteGroups.delete(key);
                overlayImageGroups.delete(id);
                // A VideoTexture shares its element's frame texture, which removeVideo destroys.
                const entry = textures.get(id);
                if (!entry.video) entry.texture.destroy();
                entry.scratch?.destroy();
                textures.delete(id);
            },
            addVideoTexture(video) {
                const movie = movieFor(video);
                if (!movie) return 0;
                const id = nextResource++;
                textures.set(id, { texture: movie.texture, view: movie.view, video });
                return id;
            },
            addShader(name, source, marker, blended, mirrored, outlined) {
                const id = nextResource++;
                const entry = {};
                customShaders.set(id, entry);
                compileCustom(entry, name, source, marker, blended, mirrored, outlined).catch(error => { entry.problem = error.message || String(error); });
                return id;
            },
            addTerrainShader(source, marker) {
                const id = nextResource++;
                const entry = {};
                customShaders.set(id, entry);
                compileTerrain(entry, source, marker).catch(error => { entry.problem = error.message || String(error); });
                return id;
            },
            useTerrain(shader, terrain, seen, all) {
                nextShaderDraw = { shader: customShaders.get(shader), terrain: terrains.get(terrain), seen: Array.from(seen), all: Array.from(all) };
            },
            addTerrain(settings, resolution, slices, patches, side, colors, details) {
                const id = nextResource++;
                terrains.set(id, {
                    side,
                    settings: upload(settings, GPUBufferUsage.UNIFORM, "Vultured Web terrain layers"),
                    weights: terrainTexture("Vultured Web terrain weights", "rgba8unorm", resolution, slices),
                    patches: terrainTexture("Vultured Web terrain patches", "r16uint", patches, 1),
                    colors: terrainTexture("Vultured Web terrain colours", "rgba8unorm-srgb", side, colors, true),
                    details: terrainTexture("Vultured Web terrain details", "rgba8unorm", details ? side : 1, Math.max(1, details), true),
                });
                return id;
            },
            terrainImage(id, detail, layer, rgba) {
                const terrain = terrains.get(id);
                writeLayer(detail ? terrain.details : terrain.colors, terrain.side, layer, rgba, !detail);
            },
            terrainWeights(id, slice, x, y, width, height, rgba) {
                device.queue.writeTexture({ texture: terrains.get(id).weights, origin: [x, y, slice] }, rgba,
                    { bytesPerRow: width * 4 }, [width, height]);
            },
            terrainPatches(id, side, masks) {
                device.queue.writeTexture({ texture: terrains.get(id).patches }, masks, { bytesPerRow: side * 2 }, [side, side]);
            },
            removeTerrain(id) {
                const { settings, weights, patches, colors, details } = terrains.get(id);
                for (const resource of [settings, weights, patches, colors, details]) resource.destroy();
                terrains.delete(id);
            },
            shaderState(id) {
                const { pipelines, problem } = customShaders.get(id);
                return pipelines ? "" : problem ?? null;
            },
            useShader(id, parameters, ids) {
                nextShaderDraw = { shader: customShaders.get(id), parameters, textures: Array.from(ids) };
            },
            drawMesh(mesh, albedo, normal, mr, occlusion, emission, height, ramp, data, palette, mirrored, blended, distance, video, occludes, layers, mask,
                firstIndex, indexCount, firstShadowIndex, shadowIndexCount) {
                const values = new DataView(data.buffer, data.byteOffset);
                const hull = values.getFloat32(outlineWidthFloat * 4, true) > 0;
                const lightChannels = values.getUint32(lightChannelsWord * 4, true);
                statements.push({ mesh, maps: [albedo, normal, mr, occlusion, emission, height, ramp], data, palette, mirrored, blended, distance, video, occludes, layers, hull, mask, lightChannels, custom: nextShaderDraw,
                    range: [firstIndex, indexCount], shadowRange: [firstShadowIndex, shadowIndexCount] });
                nextShaderDraw = null;
            },
            addViewTexture,
            addCanvasTexture,
            drawCanvasTexture,
            // The picture automatic exposure measures next, once; empty until the GPU has returned a new one.
            meteredPicture() {
                const picture = meteredPicture;
                meteredPicture = new Uint8Array();
                return picture;
            },
            // A target view this frame: its texture, its area in pixels, its frame and post values, its layer mask and colour table.
            drawView(texture, left, top, width, height, frame, post, mask, lut, weighted) {
                viewDraws.push({ texture, left, top, width, height, frame: frame.slice(), post: post.slice(), mask, lut, weighted });
            },
            addDynamicTexture,
            writeDynamicTexture(id, rects, rgba) {
                writeRects(textures.get(id).texture, rects, rgba);
            },
            addLayerSurface,
            layerPattern(id, layer, rgba) {
                const surface = layerSurfaces.get(id);
                device.queue.writeTexture({ texture: surface.patterns, origin: [0, 0, layer] }, rgba,
                    { bytesPerRow: surface.patternSize * 4 }, [surface.patternSize, surface.patternSize]);
            },
            writeLayers(id, rects, rgba) {
                writeRects(layerSurfaces.get(id).maps, rects, rgba);
            },
            releaseLayerSurface(id) {
                const surface = layerSurfaces.get(id);
                surface.maps.destroy();
                surface.patterns.destroy();
                surface.buffer.destroy();
                layerSurfaces.delete(id);
            },
            addWater() {
                const id = nextResource++;
                waters.set(id, {
                    grids: [0, 1].map(i => buffer(`Vultured Web ripple grid ${i}`, rippleBytes, GPUBufferUsage.STORAGE)),
                    uniform: buffer("Vultured Web water", waterUniformBytes, GPUBufferUsage.UNIFORM),
                    current: 0,
                });
                return id;
            },
            removeWater(id) {
                const surface = waters.get(id);
                surface.grids.forEach(grid => grid.destroy());
                surface.uniform.destroy();
                waters.delete(id);
            },
            waterWaves(waves) {
                device.queue.writeBuffer(oceanBuffer, 0, waves);
            },
            drawWater(id, mesh, indexCount, uniforms, flow, normal, impulses, steps, courant, damping) {
                waterDraws.push({ surface: waters.get(id), mesh, indexCount, uniforms, flow, normal,
                    impulses: Float32Array.from(impulses), steps, courant, damping });
            },
            canvasAtlas(width, height, rgba) {
                overlayAtlas?.destroy();
                overlayAtlas = device.createTexture({
                    label: "Vultured Web Canvas2D font", size: [width, height], format: "rgba8unorm",
                    usage: GPUTextureUsage.TEXTURE_BINDING | GPUTextureUsage.COPY_DST,
                });
                device.queue.writeTexture({ texture: overlayAtlas }, rgba, { bytesPerRow: width * 4 }, [width, height]);
                overlayGroup = group(canvasLayout, [
                    { binding: 0, resource: { buffer: overlayUniform } },
                    { binding: 1, resource: overlayAtlas.createView() },
                    { binding: 2, resource: overlaySampler },
                ]);
            },
            drawWorldText(instances, batches, style) {
                worldTextDraw = { instances, batches: new Int32Array(batches.buffer, batches.byteOffset, batches.byteLength / 4), style };
            },
            drawParticles(instances, batches, axes) {
                particleDraw = { instances, batches: new Int32Array(batches.buffer, batches.byteOffset, batches.byteLength / 4), axes };
            },
            drawSprites(instances, batches, spaces, lights, outlines, edges, skinVertices, skinIndices, skinData) {
                spriteDraw = { instances, batches: new Int32Array(batches.buffer, batches.byteOffset, batches.byteLength / 4), spaces, lights, outlines, edges,
                    skinVertices, skinIndices, skinData };
            },
            addSpriteChunk(instances) {
                spriteChunks.set(nextSpriteChunk, upload(instances, GPUBufferUsage.VERTEX, "Vultured Web tilemap chunk"));
                return nextSpriteChunk++;
            },
            releaseSpriteChunk(chunk) {
                spriteChunks.get(chunk).destroy();
                spriteChunks.delete(chunk);
            },
            drawTrails(vertices, batches) {
                trailDraw = { vertices, batches: new Int32Array(batches.buffer, batches.byteOffset, batches.byteLength / 4) };
            },
            drawCanvas(vertices, batches, scale, backdropRadius) {
                overlayDraw = { vertices, batches: new Int32Array(batches.buffer, batches.byteOffset, batches.byteLength / 4), scale,
                    backdropRadius };
            },
            endFrame,
        },
    };
}

const skipped = (index, shadow, fog, weather, backdrop, views) =>
    (index === 0 && !shadow) || (index === 3 && !fog) || (index === 4 && !weather) || (index === 5 && !backdrop) || (index === 6 && !views);

function createTimer(device, report) {
    const names = ["Sun shadow", "Sky and geometry", "Post processing", "Volumetric fog", "Weather occlusion", "Canvas2D backdrop", "Target views"];
    const size = 8 * names.length * 2;
    const querySet = device.createQuerySet({ type: "timestamp", count: names.length * 2 });
    const result = device.createBuffer({ size, usage: GPUBufferUsage.QUERY_RESOLVE | GPUBufferUsage.COPY_SRC });
    const staging = device.createBuffer({ size, usage: GPUBufferUsage.COPY_DST | GPUBufferUsage.MAP_READ });
    let pending = false;
    return {
        begin(shadow, fog, weather, backdrop, views) {
            if (pending) return undefined;
            return index => skipped(index, shadow, fog, weather, backdrop, views) ? undefined :
                { querySet, beginningOfPassWriteIndex: index * 2, endOfPassWriteIndex: index * 2 + 1 };
        },
        resolve(encoder) {
            encoder.resolveQuerySet(querySet, 0, names.length * 2, result, 0);
            encoder.copyBufferToBuffer(result, 0, staging, 0, size);
        },
        read(shadow, fog, weather, backdrop, views) {
            pending = true;
            staging.mapAsync(GPUMapMode.READ).then(() => {
                const ns = new BigUint64Array(staging.getMappedRange());
                const times = Object.fromEntries(names.map((name, i) => [
                    name, skipped(i, shadow, fog, weather, backdrop, views) ? 0 : Number(ns[i * 2 + 1] - ns[i * 2]) * msPerNanosecond,
                ]));
                staging.unmap();
                report(times);
            }).catch(() => {}).finally(() => { pending = false; });
        },
    };
}
