// The layout of GpuLight (LightPacking.cs), as surface_lighting.glsl reads it on desktop.
struct Light {
    position_range: vec4f,  // xyz = position, w = range
    color_offset: vec4f,    // rgb = colour, w = spot angle offset
    direction_scale: vec4f, // xyz = direction the light travels (rect: its normal), w = spot angle scale (0 for point lights)
    extra: vec4f,           // x = kind (0 point or spot, 1 rectangle), y = image layer or -1, z = cube layer or -1, w = rect two-sided
    axis_a: vec4f,          // xyz = spot: cookie x axis / tan(outer angle); rect: right half-extent; w = share that fog scatters
    axis_b: vec4f,          // spot: cookie y axis / tan(outer angle); rect: up half-extent
    masks: vec4u,           // x = light channels it shines on, z = profile slot + 1, 0 for none
    profile_axis: vec4f,    // xyz = where the profile's horizontal angle 0 points
};
// Water that throws light patterns (GpuCausticWater in UnderwaterView.cs).
struct CausticWater {
    center: vec4f, // xyz = a point of the still surface, w = outline: 0 none, 1 rectangle, 2 ellipse
    slope: vec4f,  // xy = rise per metre of x and z, z = depth of the water, w = how much long waves bend the light
    axes: vec4f,   // rows that turn an xz offset from the centre into -1 to 1 across the outline
    look: vec4f,   // x = contrast, y = depth it fades over, z = contrast above the surface, w = height that fades over
    waves: array<vec4f, 8>, // xy = wave vector, z = amplitude, w = phase; six small ones, then two long ones
};
struct Underwater {
    count: vec4f,  // x = waters, y = 1 when the camera is in the first one or crosses its surface
    waters: array<CausticWater, 4>,
};
// A Weather region: a box or sphere with a weather of its own (GpuWeatherRegion).
struct WeatherRegion {
    axis_x: vec4f, // xyz = axes, w = half size along each; axis_y.w < 0 = a sphere with its radius in axis_x.w
    axis_y: vec4f,
    axis_z: vec4f,
    center: vec4f,  // w = blend distance in metres
    amounts: vec4f, // rain, snow, wetness, snow cover
    look: vec4f,    // x = puddles, y = weight
};
struct Frame {
    view_projection: mat4x4f,
    inverse_view_projection: mat4x4f,
    sun_projection: mat4x4f,
    eye_count: vec4f,
    sun_direction: vec4f,
    sun_color: vec4f,     // w = the debug view (DebugView.cs), 0 for the lit picture
    horizon: vec4f,
    zenith: vec4f,
    ground: vec4f,
    view: vec4f,     // viewport width and height in pixels, near plane, far plane of an orthographic camera (0 in perspective)
    fog_grid: vec4f, // fog slices (0 without fog), log(far / near)
    weather_projection: mat4x4f, // the precipitation occlusion map, looking straight down
    weather: vec4f,         // rain, snow, wetness, snow cover
    weather_volume: vec4f,  // map top Y and depth range
    weather_drift: vec4f,   // xy = integrated wind, z = cloud noise scale (0 without weather), w = cloud darkness
    lightning: vec4f,       // strike position, flash intensity
    cloud_shape: vec4f,     // coverage, density, slab bottom altitude, slab thickness
    cloud_wind: vec4f,      // xy = wind velocity in m/s, z = seconds
    screen_space: vec4f,    // x = AO strength (0 off), y = reflections on, z = their roughness cutoff, w = 1 in a target view
    light_masks: vec4u,     // the channels the sun shines on, those of what has no renderer, the fog's, those that cast the sun's shadow
    cloud_shadow: vec4f,     // x = strength (0 when off), y = metres that map to half of an axis, zw = map centre on the cloud base
    cloud_shadow_sun: vec4f, // xy = metres towards the sun per metre up, z = softness in metres, w = share of the sun the weather lets through
    weather_look: vec4f,     // rgb = sky tint, w = puddles
    weather_region_count: vec4f, // x = weather regions the frame reads
    weather_regions: array<WeatherRegion, 8>,
    ground_marks: vec4f,  // x = 1 / metres the map repeats after, y = metres of a texel, z = range in metres, w = 0 when off
    ground_camera: vec4f, // xy = centre of the range
    lights: array<Light, 16>,
    underwater: Underwater,
};
struct DrawData {
    world: mat4x4f,
    normals: mat4x4f,
    base_color: vec4f,
    surface: vec4f,
    emissive_occlusion: vec4f,
    layers: vec4f, // x = Dynamic layers count, y = the decal receiver mask's bits, z = the surface graph's row (0 none), w = the light channels' bits
    toon: vec4f,    // ramp selector (-1 lit, 0 ramp texture, else bands), sun threshold, specular, rim (ShadingConstants.Toon)
    outline: vec4f, // inverted hull colour and width in pixels
    coat: vec4f,    // clear coat amount and roughness, dielectric F0, 1 on the layered path (ShadingConstants.Coat)
    sheen: vec4f,   // sheen colour and roughness
    relief: vec4f,  // parallax height scale, mid level, level of detail plus one (0 for a mesh without levels), 1 when on (ShadingConstants.Relief)
    // The texture mapping (TextureMapping.cs), as in the desktop's ObjectData.
    uv_matrix: vec4f,        // rows of the 2x2 matrix for the mesh's or the projection's uv
    uv_offset: vec4f,        // xy = offset after that matrix, zw = offset of the normal map's uv after normal_uv_matrix
    normal_uv_matrix: vec4f, // rows of the 2x2 matrix from the transformed uv to the normal map's
    triplanar: vec4f,        // projection (0 mesh uv, 1 world axes, 2 object axes), tiles per metre, blend sharpness, 1 without the mesh's vertex colours + 2 where ground marks show
};
struct VertexData {
    @location(0) position: vec3f,
    @location(1) normal: vec3f,
    @location(2) uv: vec2f,
    @location(3) tangent: vec4f,
    @location(4) joints: vec4u,
    @location(5) weights: vec4f,
    @location(6) darkening: vec4f, // one minus the vertex colour (Vertex.Color)
};
struct Varyings {
    @builtin(position) clip: vec4f,
    @location(0) position: vec3f,
    @location(1) normal: vec3f,
    @location(2) uv: vec2f,
    @location(3) tangent: vec4f,
    @location(4) layer_uv: vec2f,
    @location(5) color: vec4f,
};
struct ShadowVaryings {
    @builtin(position) clip: vec4f,
    @location(0) uv: vec2f,
    @location(1) position: vec3f,
    @location(2) normal: vec3f,
    @location(3) tangent: vec4f,
    @location(4) color: vec4f,
};
struct Screen {
    @builtin(position) clip: vec4f,
    @location(0) ndc: vec2f,
};
struct FogVolume {
    center_density: vec4f,
    extents_shape: vec4f,
};
// FogUniforms in FogUniforms.cs, the fog block of fog_inject.comp.
struct Fog {
    previous_view_projection: mat4x4f,
    previous_grid: vec4f, // previous near, previous log(far / near), history valid, number of volumes
    height: vec4f,        // density, falloff, base height, noise strength
    albedo_phase: vec4f,  // scattering albedo in RGB, anisotropy in A
    drift: vec4f,         // how far the wind carried the noise in xyz
    jitter: vec4f,
    volumes: array<FogVolume, 32>,
};
@group(0) @binding(0) var<uniform> frame: Frame;
@group(0) @binding(1) var shadow_map: texture_depth_2d;
@group(0) @binding(2) var shadow_sampler: sampler_comparison;
@group(0) @binding(4) var integrated_fog: texture_3d<f32>;
@group(0) @binding(5) var fog_sampler: sampler;
@group(0) @binding(6) var light_images: texture_2d_array<f32>;
@group(0) @binding(7) var light_sampler: sampler;
// Photometric profiles relative to their peak: 181 rows, one per degree from the light's direction, of 144 columns
// around it. Two 16-bit values share a word (lights.glsl).
@group(0) @binding(41) var<storage, read> light_profiles: array<u32>;
@group(0) @binding(8) var ltc_table: texture_2d_array<f32>;
@group(0) @binding(9) var ltc_sampler: sampler;
@group(0) @binding(16) var weather_depth: texture_depth_2d;
// CloudNoise: the tiling Perlin-Worley shape volume and the Worley detail volume, baked once by cloud_noise.
@group(0) @binding(3) var cloud_noise_sampler: sampler;
@group(0) @binding(18) var cloud_shape_noise: texture_3d<f32>;
@group(0) @binding(19) var cloud_detail_noise: texture_3d<f32>;
@group(0) @binding(42) var cloud_shadow_map: texture_2d<f32>;
@group(0) @binding(43) var ground_mark_map: texture_2d<f32>; // r = metres, negative where pressed in, g = darkening
@group(1) @binding(0) var<uniform> instance: DrawData;
@group(1) @binding(1) var albedo_map: texture_2d<f32>;
@group(1) @binding(2) var normal_map: texture_2d<f32>;
@group(1) @binding(3) var metallic_roughness_map: texture_2d<f32>;
@group(1) @binding(4) var occlusion_map: texture_2d<f32>;
@group(1) @binding(5) var emissive_map: texture_2d<f32>;
@group(1) @binding(6) var surface_sampler: sampler;
@group(1) @binding(140) var albedo_sampler: sampler;
@group(1) @binding(141) var normal_sampler: sampler;
@group(1) @binding(142) var metallic_roughness_sampler: sampler;
@group(1) @binding(143) var occlusion_sampler: sampler;
@group(1) @binding(144) var emissive_sampler: sampler;
@group(1) @binding(145) var height_sampler: sampler;
@group(1) @binding(7) var<storage, read> palette: array<mat4x4f>;
@group(1) @binding(8) var height_map: texture_2d<f32>;
@group(1) @binding(9) var toon_ramp: texture_2d<f32>;
// Dynamic layers (dynamic_layers.glsl): per layer (linear colour, opacity) and (roughness, metallic, tiling, has texture)
// after the count, then the layer UV of each vertex; the layer textures (coverage in alpha, tint in RGB) and the tiled
// textures, one array layer per layer.
struct LayerData {
    parameters: array<vec4f, 11>,
    uvs: array<vec2f>,
};
@group(1) @binding(120) var<storage, read> layer_data: LayerData;
@group(1) @binding(121) var layer_maps: texture_2d_array<f32>;
@group(1) @binding(122) var layer_patterns: texture_2d_array<f32>;
@group(1) @binding(10) var scattering_out: texture_storage_3d<rgba16float, write>;
@group(1) @binding(11) var scattering_history: texture_3d<f32>;
@group(1) @binding(12) var<uniform> fog: Fog;
@group(1) @binding(13) var history_sampler: sampler;
@group(1) @binding(14) var scattering_in: texture_3d<f32>;
@group(1) @binding(15) var integrated_out: texture_storage_3d<rgba16float, write>;

const PI = 3.14159265;

// What a custom shader's functions read and write, as custom_surface.glsl on desktop.
struct SurfaceInput {
    uv: vec2f,
    worldPosition: vec3f,
    worldNormal: vec3f,
    worldTangent: vec4f,
    viewDirection: vec3f,
    color: vec4f, // the mesh's vertex colour, white without one
};
struct SurfaceOutput {
    albedo: vec3f,
    normal: vec3f, // in tangent space
    metallic: f32,
    roughness: f32,
    occlusion: f32,
    emissive: vec3f,
    alpha: f32,
};
struct VertexInput {
    position: vec3f,
    normal: vec3f,
    uv: vec2f,
    tangent: vec4f,
};
// WebShader.Module puts a custom shader in place of the lines between these two, in a module of its own. There webgpu.js
// also drops the parts marked as the engine's, whose textures' bindings hold the shader's own.
// CUSTOM_SHADER_BEGIN
const CUSTOM_SURFACE = false;
const CUSTOM_UNLIT = false;
fn custom_surface(i: ptr<function, SurfaceInput>, o: ptr<function, SurfaceOutput>) {}
fn custom_offset(i: VertexInput) -> vec3f { return vec3f(0); }
fn custom_uv(i: VertexInput, uv: vec2f) -> vec2f { return uv; }
// CUSTOM_SHADER_END

// evaluateSurface of custom_surface.glsl: the material's own values, which the shader's surface function then changes.
fn custom_shading(position: vec3f, normal: vec3f, tangent: vec4f, uv: vec2f, color: vec4f) -> SurfaceOutput {
    let base = sample_surface(albedo_map, albedo_sampler) * instance.base_color * color;
    let mr = sample_surface(metallic_roughness_map, metallic_roughness_sampler);
    var bump = vec3f(0, 0, 1);
    if instance.surface.w != 0.0 {
        bump = mapped_bump(textureSampleGrad(normal_map, normal_sampler, mapping_linear(instance.normal_uv_matrix, uv) + instance.uv_offset.zw,
            mapping_linear(instance.normal_uv_matrix, mapping.dx), mapping_linear(instance.normal_uv_matrix, mapping.dy)));
    }
    var i = SurfaceInput(uv, position, direction(normal), tangent, view_direction_from(position), color);
    var o = SurfaceOutput(base.rgb, bump, instance.surface.x * mr.b, instance.surface.y * mr.g,
        mix(1.0, sample_surface(occlusion_map, occlusion_sampler).r, instance.emissive_occlusion.w),
        instance.emissive_occlusion.rgb * sample_surface(emissive_map, emissive_sampler).rgb, base.a);
    custom_surface(&i, &o);
    o.alpha = clamp(o.alpha, 0.0, 1.0);
    return o;
}

fn custom_normal(o: SurfaceOutput, n: vec3f, tangent: vec4f) -> vec3f {
    var t = tangent.xyz - n * dot(n, tangent.xyz);
    if dot(t, t) < 1e-8 { t = cross(select(vec3f(1, 0, 0), vec3f(0, 1, 0), abs(n.y) < 0.99), n); }
    t = direction(t);
    let b = cross(n, t) * select(1.0, -1.0, tangent.w < 0.0);
    return direction(t * o.normal.x + b * o.normal.y + n * o.normal.z);
}

// Texture mapping (common.glsl and surface_mapping.glsl). A matrix holds its rows in xy and zw.
fn mapping_linear(matrix: vec4f, uv: vec2f) -> vec2f {
    return vec2f(dot(matrix.xy, uv), dot(matrix.zw, uv));
}

fn material_uv(uv: vec2f) -> vec2f {
    return mapping_linear(instance.uv_matrix, uv) + instance.uv_offset.xy;
}

// The uv the maps are sampled at, already transformed and shifted by the relief, or the three planes of a triplanar
// projection (X, Y and Z), each seen from the side the surface faces so that no side shows its texture mirrored.
// right and up are the plane's directions towards +U and -V.
struct SurfaceMapping {
    uv: vec2f,
    dx: vec2f,
    dy: vec2f,
    right: array<vec3f, 3>,
    up: array<vec3f, 3>,
    axis: array<vec3f, 3>,
    plane_uv: array<vec2f, 3>,
    plane_dx: array<vec2f, 3>,
    plane_dy: array<vec2f, 3>,
    weight: vec3f,
};
var<private> mapping: SurfaceMapping;

fn plane_uv(i: i32, v: vec3f) -> vec2f {
    return mapping_linear(instance.uv_matrix, vec2f(dot(v, mapping.right[i]), -dot(v, mapping.up[i])) * instance.triplanar.y);
}

// Fragment entry points call this before the first sample.
fn map_surface(world: vec3f, normal: vec3f, uv: vec2f, dx: vec2f, dy: vec2f, dpdx_world: vec3f, dpdy_world: vec3f) {
    mapping.uv = uv;
    mapping.dx = dx;
    mapping.dy = dy;
    let settings = instance.triplanar;
    if settings.x == 0.0 { return; }
    var axes = mat3x3f(1, 0, 0, 0, 1, 0, 0, 0, 1);
    var position = world;
    if settings.x == 2.0 {
        // Object axes keep metres under a scaled node: only its rotation and position count.
        axes = mat3x3f(direction(instance.world[0].xyz), direction(instance.world[1].xyz), direction(instance.world[2].xyz));
        position -= instance.world[3].xyz;
    }
    let facing = normal * axes;
    let side = select(vec3f(-1), vec3f(1), facing >= vec3f(0));
    mapping.right = array(-side.x * axes[2], side.y * axes[0], side.z * axes[0]);
    mapping.up = array(axes[1], -axes[2], axes[1]);
    mapping.axis = array(side.x * axes[0], side.y * axes[1], side.z * axes[2]);
    for (var i = 0; i < 3; i++) {
        mapping.plane_uv[i] = plane_uv(i, position) + instance.uv_offset.xy;
        mapping.plane_dx[i] = plane_uv(i, dpdx_world);
        mapping.plane_dy[i] = plane_uv(i, dpdy_world);
    }
    var weight = abs(facing);
    weight = pow(weight / max(max_channel(weight), 1e-6), vec3f(settings.z));
    weight = max(weight - 0.004, vec3f(0)); // A plane that adds nothing visible is not sampled.
    mapping.weight = weight / max(weight.x + weight.y + weight.z, 1e-6);
}

fn sample_plane(map: texture_2d<f32>, map_sampler: sampler, i: i32, matrix: vec4f, offset: vec2f) -> vec4f {
    return textureSampleGrad(map, map_sampler, mapping_linear(matrix, mapping.plane_uv[i]) + offset,
        mapping_linear(matrix, mapping.plane_dx[i]), mapping_linear(matrix, mapping.plane_dy[i]));
}

fn sample_surface(map: texture_2d<f32>, map_sampler: sampler) -> vec4f {
    if instance.triplanar.x == 0.0 { return textureSampleGrad(map, map_sampler, mapping.uv, mapping.dx, mapping.dy); }
    var sum = vec4f(0);
    for (var i = 0; i < 3; i++) {
        if mapping.weight[i] > 0.0 { sum += mapping.weight[i] * sample_plane(map, map_sampler, i, vec4f(1, 0, 0, 1), vec2f(0)); }
    }
    return sum;
}

// Z comes from X and Y, so two-channel BC5 maps and RGB maps read alike, as on desktop. XY point towards +U and -V of
// the normal map's uv; they turn into the frame of the uv before the transforms (mappingNormal in common.glsl).
fn mapped_bump(texel: vec4f) -> vec3f {
    let xy = texel.xy * 2.0 - 1.0;
    let base = instance.uv_matrix;
    let relative = instance.normal_uv_matrix;
    let u_row = relative.x * base.xy + relative.y * base.zw;
    let v_row = relative.z * base.xy + relative.w * base.zw;
    let u = vec2f(u_row.x, -u_row.y) * inverseSqrt(max(dot(u_row, u_row), 1e-20));
    let v = vec2f(-v_row.x, v_row.y) * inverseSqrt(max(dot(v_row, v_row), 1e-20));
    return vec3f((u * xy.x + v * xy.y) * instance.surface.w, sqrt(max(0.0, 1.0 - dot(xy, xy))));
}

fn mapped_normal(n: vec3f, tangent: vec4f) -> vec3f {
    if instance.surface.w == 0 { return n; }
    let matrix = instance.normal_uv_matrix;
    let offset = instance.uv_offset.zw;
    if instance.triplanar.x != 0.0 {
        // Whiteout blending: each plane's bump tilts the surface normal in that plane's frame, so no tangents are needed.
        var sum = vec3f(0);
        for (var i = 0; i < 3; i++) {
            if mapping.weight[i] <= 0.0 { continue; }
            let bump = mapped_bump(sample_plane(normal_map, normal_sampler, i, matrix, offset));
            sum += mapping.weight[i] * (mapping.right[i] * (bump.x + dot(n, mapping.right[i]))
                + mapping.up[i] * (bump.y + dot(n, mapping.up[i])) + mapping.axis[i] * (bump.z * dot(n, mapping.axis[i])));
        }
        return direction(sum);
    }
    if dot(tangent.xyz, tangent.xyz) <= 0.000001 { return n; }
    let bump = mapped_bump(textureSampleGrad(normal_map, normal_sampler, mapping_linear(matrix, mapping.uv) + offset,
        mapping_linear(matrix, mapping.dx), mapping_linear(matrix, mapping.dy)));
    let t = direction(tangent.xyz - n * dot(tangent.xyz, n));
    return direction(t * bump.x + cross(n, t) * tangent.w * bump.y + n * bump.z);
}

fn skinning(input: VertexData) -> mat4x4f {
    let total = dot(input.weights, vec4f(1));
    if total <= 0.00001 {
        return mat4x4f(vec4f(1, 0, 0, 0), vec4f(0, 1, 0, 0), vec4f(0, 0, 1, 0), vec4f(0, 0, 0, 1));
    }
    let indices = min(input.joints, vec4u(arrayLength(&palette) - 1u));
    let skin = palette[indices.x] * input.weights.x + palette[indices.y] * input.weights.y +
               palette[indices.z] * input.weights.z + palette[indices.w] * input.weights.w;
    return skin * (1.0 / total);
}

fn skinned_normal(skin: mat4x4f, normal: vec3f) -> vec3f {
    let basis = mat3x3f(skin[0].xyz, skin[1].xyz, skin[2].xyz);
    let cofactors = mat3x3f(cross(basis[1], basis[2]), cross(basis[2], basis[0]), cross(basis[0], basis[1]));
    let orientation = select(-1.0, 1.0, determinant(basis) >= 0);
    return (instance.normals * vec4f(cofactors * normal * orientation, 0)).xyz;
}

// The vertex as a custom shader's vertex stage reads it: skinned, in object space.
fn custom_vertex(skin: mat4x4f, input: VertexData) -> VertexInput {
    let basis = mat3x3f(skin[0].xyz, skin[1].xyz, skin[2].xyz);
    let cofactors = mat3x3f(cross(basis[1], basis[2]), cross(basis[2], basis[0]), cross(basis[0], basis[1]));
    return VertexInput((skin * vec4f(input.position, 1)).xyz, direction(cofactors * input.normal), input.uv,
        vec4f(basis * input.tangent.xyz, input.tangent.w));
}

fn world_vertex(skin: mat4x4f, input: VertexData) -> vec4f {
    if CUSTOM_SURFACE {
        let v = custom_vertex(skin, input);
        return instance.world * vec4f(v.position + custom_offset(v), 1);
    }
    return instance.world * skin * vec4f(input.position, 1);
}

fn vertex_uv(skin: mat4x4f, input: VertexData) -> vec2f {
    if CUSTOM_SURFACE { return custom_uv(custom_vertex(skin, input), material_uv(input.uv)); }
    return material_uv(input.uv);
}

fn mesh_color(darkening: vec4f) -> vec4f {
    return select(vec4f(1), 1.0 - darkening, instance.triplanar.w % 2.0 == 0.0);
}

@vertex fn vertex_main(input: VertexData, @builtin(vertex_index) vertex: u32) -> Varyings {
    let skin = skinning(input);
    let world = world_vertex(skin, input);
    let n = skinned_normal(skin, input.normal);
    let orientation = select(-1.0, 1.0, determinant(mat3x3f(skin[0].xyz, skin[1].xyz, skin[2].xyz)) >= 0);
    let t = (instance.world * skin * vec4f(input.tangent.xyz, 0)).xyz;
    let sign = select(-1.0, 1.0, determinant(instance.world) >= 0);
    var layer_uv = vec2f(0);
    if instance.layers.x > 0.0 { layer_uv = layer_data.uvs[min(vertex, arrayLength(&layer_data.uvs) - 1u)]; }
    return Varyings(frame.view_projection * world, world.xyz, n, vertex_uv(skin, input), vec4f(t, input.tangent.w * sign * orientation), layer_uv,
        mesh_color(input.darkening));
}

struct LayeredSurface {
    albedo: vec3f,
    metallic: f32,
    roughness: f32,
};

// Blends each Dynamic layer over the surface by its coverage times its opacity, in order (applyDynamicLayers).
fn apply_layers(base: LayeredSurface, uv: vec2f) -> LayeredSurface {
    var s = base;
    //#engine
    let count = u32(instance.layers.x);
    for (var i = 0u; i < count; i++) {
        let tint = layer_data.parameters[1u + 2u * i];
        let surface = layer_data.parameters[2u + 2u * i];
        let texel = textureSample(layer_maps, surface_sampler, uv, i);
        var color = tint.rgb * texel.rgb;
        let pattern = textureSample(layer_patterns, surface_sampler, uv * surface.z, i).rgb;
        if surface.w > 0.5 { color *= pattern; }
        let weight = clamp(texel.a * tint.a, 0.0, 1.0);
        s.albedo = mix(s.albedo, color, weight);
        s.roughness = mix(s.roughness, surface.x, weight);
        s.metallic = mix(s.metallic, surface.y, weight);
    }
    //#end
    return s;
}

// Surface graphs (SurfaceGraph.Pack): a header row (node count, colour output, roughness output, -1 for none), then two
// rows per node: its value and factor, then its operator and inputs. Evaluated as the desktop's generated surface function.
struct GraphRow {
    value: vec4f,
    code: vec4f,
};
@group(0) @binding(32) var<storage, read> surface_graphs: array<GraphRow>;

fn surface_graph(base: LayeredSurface, color: vec4f, uv: vec2f, uv_dx: vec2f, uv_dy: vec2f) -> LayeredSurface {
    let start = u32(instance.layers.z);
    if start == 0u { return base; }
    let header = surface_graphs[start].value;
    let count = min(u32(header.x), 64u);
    let texel = textureSampleGrad(albedo_map, albedo_sampler, uv, uv_dx, uv_dy).rgb;
    var n: array<vec3f, 64>;
    for (var i = 0u; i < count; i++) {
        let row = surface_graphs[start + 1u + i];
        let a = n[u32(row.code.y)];
        let b = n[u32(row.code.z)];
        switch u32(row.code.x) {
            case 0u: { n[i] = row.value.xyz; }
            case 1u: { n[i] = texel; }
            case 2u: {
                // GLSL mod, which stays positive for negative coordinates.
                let cell = dot(floor(uv * row.value.w), vec2f(1));
                n[i] = vec3f(cell - 2.0 * floor(cell * 0.5));
            }
            case 3u: { n[i] = a * b; }
            default: { n[i] = mix(a, b, row.value.w); }
        }
    }
    var s = base;
    if header.y >= 0.0 { s.albedo = n[u32(header.y)] * instance.base_color.rgb * color.rgb; }
    if header.z >= 0.0 { s.roughness = clamp(n[u32(header.z)].r, 0.045, 1.0); }
    return s;
}

fn shadow_varyings(input: VertexData, projection: mat4x4f) -> ShadowVaryings {
    let skin = skinning(input);
    let world = world_vertex(skin, input);
    let sign = select(-1.0, 1.0, determinant(instance.world) >= 0);
    return ShadowVaryings(projection * world, vertex_uv(skin, input), world.xyz, skinned_normal(skin, input.normal),
        vec4f((instance.world * skin * vec4f(input.tangent.xyz, 0)).xyz, input.tangent.w * sign), mesh_color(input.darkening));
}

@vertex fn shadow_vertex(input: VertexData) -> ShadowVaryings {
    return shadow_varyings(input, frame.sun_projection);
}

// The precipitation occlusion map: opaque geometry seen from above the camera (RecordWeatherDepth in Renderer.Weather.cs).
@vertex fn weather_vertex(input: VertexData) -> ShadowVaryings {
    return shadow_varyings(input, frame.weather_projection);
}

@fragment fn shadow_fragment(input: ShadowVaryings) {
    map_surface(input.position, input.normal, input.uv, dpdx(input.uv), dpdy(input.uv), dpdx(input.position), dpdy(input.position));
    var alpha: f32;
    if CUSTOM_SURFACE {
        alpha = custom_shading(input.position, input.normal, input.tangent, input.uv, input.color).alpha;
    } else {
        alpha = sample_surface(albedo_map, albedo_sampler).a * instance.base_color.a * input.color.a;
    }
    if alpha < instance.surface.z { discard; }
}

// Inverted hull outlines (outline_hull.vert and .frag): each vertex moves along its normal by the material's width in
// framebuffer pixels, solving the perspective divide for the distance, and the back faces draw the outline colour.
struct HullVaryings {
    @builtin(position) clip: vec4f,
    @location(0) position: vec3f,
    @location(1) uv: vec2f,
    @location(2) normal: vec3f,
    @location(3) alpha: f32,
};

@vertex fn hull_vertex(input: VertexData) -> HullVaryings {
    let skin = skinning(input);
    let world = world_vertex(skin, input);
    let normal = skinned_normal(skin, input.normal);
    var clip = frame.view_projection * world;
    let toward = frame.view_projection * vec4f(normal, 0);
    let projected = (toward.xy * clip.w - clip.xy * toward.w) * (0.5 * frame.view.xy);
    let width = instance.outline.w;
    let denominator = length(projected) - width * clip.w * toward.w;
    var distance = 0.0;
    if denominator > 1e-6 && clip.w > 0.0 { distance = width * clip.w * clip.w / denominator; }
    clip += distance * toward;
    return HullVaryings(clip, world.xyz + distance * normal, vertex_uv(skin, input), normal, mesh_color(input.darkening).a);
}

@fragment fn hull_fragment(input: HullVaryings) -> @location(0) vec4f {
    if shows_data() { discard; }
    map_surface(input.position, input.normal, input.uv, dpdx(input.uv), dpdy(input.uv), dpdx(input.position), dpdy(input.position));
    let alpha = sample_surface(albedo_map, albedo_sampler).a * instance.base_color.a * input.alpha;
    if alpha < instance.surface.z { discard; }
    let view_depth = clip_view_depth(frame.view_projection * vec4f(input.position, 1));
    return vec4f(apply_fog(instance.outline.rgb, input.clip.xy, view_depth), 1);
}

fn direction(value: vec3f) -> vec3f {
    return value * inverseSqrt(max(dot(value, value), 0.000001));
}

// Cook-Torrance BRDF with GGX distribution, Smith-Schlick geometry and Schlick Fresnel, as shade in surface_lighting.glsl.
fn shade(n: vec3f, v: vec3f, l: vec3f, color: vec3f, roughness: f32, metallic: f32) -> vec3f {
    let nl = max(dot(n, l), 0.0);
    if nl <= 0.0 { return vec3f(0); }
    let h = direction(v + l);
    let nv = max(dot(n, v), 0.0001);
    let nh = max(dot(n, h), 0.0);
    let a2 = roughness * roughness * roughness * roughness;
    let denominator = nh * nh * (a2 - 1.0) + 1.0;
    let distribution = a2 / (PI * denominator * denominator);
    let k = (roughness + 1.0) * (roughness + 1.0) / 8.0;
    let geometry = nv / (nv * (1.0 - k) + k) * nl / (nl * (1.0 - k) + k);
    let f0 = mix(vec3f(0.04), color, metallic);
    let fresnel = f0 + (1.0 - f0) * pow(1.0 - max(dot(h, v), 0.0), 5.0);
    let specular = distribution * geometry * fresnel / (4.0 * nv * nl + 0.0001);
    let diffuse = (1.0 - fresnel) * (1.0 - metallic) * color / PI;
    return (diffuse + specular) * nl;
}

fn light_profile_texel(slot: u32, row: i32, column: i32) -> f32 {
    let index = u32(row * 144 + column);
    return f32(extractBits(light_profiles[slot * 13032u + (index >> 1)], (index & 1) * 16, 16)) / 65535.0;
}

// Share of the light's peak that leaves it along a unit direction. LightProfile.Relative is the CPU reference.
fn light_profile(light: Light, away: vec3f) -> f32 {
    if light.masks.z == 0u { return 1.0; }
    let forward = light.direction_scale.xyz;
    let axis = light.profile_axis.xyz;
    let planar = vec2f(dot(away, axis), dot(away, cross(axis, forward)));
    let around = length(planar);
    let row = atan2(around, dot(away, forward)) * 57.29577951;
    let column = select(0.0, fract(atan2(planar.y, planar.x) / 6.28318531) * 144.0, around > 1e-6);
    let top = clamp(i32(row), 0, 179);
    let left = min(i32(column), 143);
    let right = select(left + 1, 0, left == 143);
    let slot = light.masks.z - 1u;
    let near = vec2f(light_profile_texel(slot, top, left), light_profile_texel(slot, top, right));
    let far = vec2f(light_profile_texel(slot, top + 1, left), light_profile_texel(slot, top + 1, right));
    let between = mix(near, far, row - f32(top));
    return mix(between.x, between.y, column - f32(left));
}

// The sun's colour on what takes light on these channels.
fn sun_on(channels: u32) -> vec3f {
    return select(vec3f(0), frame.sun_color.rgb, (frame.light_masks.x & channels) != 0u);
}

// Inverse-square falloff windowed to reach exactly zero at the range, times the spot cone's smooth edge and the profile
// (lightAttenuation in surface_lighting.glsl).
fn light_attenuation(light: Light, position: vec3f, to_light: ptr<function, vec3f>) -> f32 {
    let offset = light.position_range.xyz - position;
    let distance_squared = dot(offset, offset);
    let range = light.position_range.w;
    let ratio = distance_squared / (range * range);
    let window = clamp(1.0 - ratio * ratio, 0.0, 1.0);
    *to_light = offset * inverseSqrt(max(distance_squared, 1e-8));
    // Point lights have scale 0 and offset 1, so the cone term is 1.
    let cone = clamp(dot(-*to_light, light.direction_scale.xyz) * light.direction_scale.w + light.color_offset.w, 0.0, 1.0);
    let attenuation = window * window * cone * cone / max(distance_squared, 1e-4);
    if light.masks.z == 0u || attenuation <= 0.0 { return attenuation; }
    return attenuation * light_profile(light, -*to_light);
}

// The cookie projected through the cone as by a camera with a field of view of twice the outer angle. Row 0 is the top.
fn spot_cookie_uv(light: Light, position: vec3f) -> vec2f {
    let from_light = position - light.position_range.xyz;
    let depth = max(dot(from_light, light.direction_scale.xyz), 1e-4);
    let p = vec2f(dot(from_light, light.axis_a.xyz), dot(from_light, light.axis_b.xyz)) / depth;
    return vec2f(0.5 + 0.5 * p.x, 0.5 - 0.5 * p.y);
}

// A point cookie keeps its six faces in consecutive light image layers (+X, -X, +Y, -Y, +Z, -Z), so the face a
// direction from the light leaves through is picked here, as a cube sampler would.
fn cube_face(d: vec3f) -> i32 {
    let a = abs(d);
    if a.x >= a.y && a.x >= a.z { return select(1, 0, d.x >= 0.0); }
    if a.y >= a.z { return select(3, 2, d.y >= 0.0); }
    return select(5, 4, d.z >= 0.0);
}

// Coordinates on a face, row 0 at the top, inverting the Vulkan cube map table of CubeTexture.Direction.
fn cube_face_uv(d: vec3f, face: i32) -> vec2f {
    var st: vec2f;
    switch face {
        case 0: { st = vec2f(-d.z, -d.y) / max(abs(d.x), 1e-6); }
        case 1: { st = vec2f(d.z, -d.y) / max(abs(d.x), 1e-6); }
        case 2: { st = vec2f(d.x, d.z) / max(abs(d.y), 1e-6); }
        case 3: { st = vec2f(d.x, -d.z) / max(abs(d.y), 1e-6); }
        case 4: { st = vec2f(d.x, -d.y) / max(abs(d.z), 1e-6); }
        default: { st = vec2f(-d.x, -d.y) / max(abs(d.z), 1e-6); }
    }
    return clamp(st * 0.5 + 0.5, vec2f(0), vec2f(1));
}

// The cookie's colour at a surface point. The derivatives of the world position pick the mip.
fn light_cookie(light: Light, position: vec3f, dpdx_world: vec3f, dpdy_world: vec3f) -> vec3f {
    if light.extra.y >= 0.0 {
        let uv = spot_cookie_uv(light, position);
        let ddx = spot_cookie_uv(light, position + dpdx_world) - uv;
        let ddy = spot_cookie_uv(light, position + dpdy_world) - uv;
        return textureSampleGrad(light_images, light_sampler, uv, i32(light.extra.y), ddx, ddy).rgb;
    }
    if light.extra.z >= 0.0 {
        let d = position - light.position_range.xyz;
        let face = cube_face(d);
        let uv = cube_face_uv(d, face);
        let ddx = cube_face_uv(d + dpdx_world, face) - uv;
        let ddy = cube_face_uv(d + dpdy_world, face) - uv;
        return textureSampleGrad(light_images, light_sampler, uv, i32(light.extra.z) + face, ddx, ddy).rgb;
    }
    return vec3f(1);
}

// Rectangular area lights shaded with linearly transformed cosines (Heitz, Dupuy, Hill, Neubelt 2016), as rectLight in
// surface_lighting.glsl with the table that Ltc.cs loads.
const LTC_SIZE = 64.0;

fn ltc_coords(roughness: f32, nv: f32) -> vec2f {
    let uv = vec2f(sqrt(1.0 - clamp(nv, 0.0, 1.0)), clamp(roughness, 0.0, 1.0));
    return uv * ((LTC_SIZE - 1.0) / LTC_SIZE) + 0.5 / LTC_SIZE;
}

fn ltc_edge_vector(v1: vec3f, v2: vec3f) -> vec3f {
    let x = clamp(dot(v1, v2), -1.0, 1.0);
    let s = sqrt(1.0 - x * x);
    let factor = select(acos(x) / s, 1.0, s < 1e-4);
    return cross(v1, v2) * factor;
}

struct LtcResult {
    form: f32,
    mean_direction: vec3f,
};

// The fraction of a cosine lobe around +z that the quad covers, clipped to the upper hemisphere.
fn ltc_integrate(quad: array<vec3f, 4>, two_sided: bool) -> LtcResult {
    var clipped: array<vec3f, 5>;
    var count = 0;
    for (var i = 0; i < 4; i++) {
        let a = quad[i];
        let b = quad[(i + 1) & 3];
        if a.z >= 0.0 {
            clipped[count] = a;
            count++;
        }
        if (a.z >= 0.0) != (b.z >= 0.0) {
            clipped[count] = mix(a, b, a.z / (a.z - b.z));
            count++;
        }
    }
    if count < 3 { return LtcResult(0.0, vec3f(0)); }
    var sum = vec3f(0);
    for (var i = 0; i < count; i++) {
        let next = select(i + 1, 0, i + 1 == count);
        sum += ltc_edge_vector(normalize(clipped[i]), normalize(clipped[next]));
    }
    // The edge sum is positive for corners that wind clockwise seen from the shading point, i.e. a back face.
    sum = -sum / (2.0 * PI);
    let form = select(max(sum.z, 0.0), abs(sum.z), two_sided);
    let len = length(sum);
    var mean = vec3f(0);
    if len > 1e-6 { mean = select(sum, -sum, two_sided && sum.z < 0.0) / len; }
    return LtcResult(form, mean);
}

// The light's image where the lobe's mean direction meets the rectangle, blurrier for far or wide lobes.
fn ltc_image(layer: f32, quad: array<vec3f, 4>, mean_direction: vec3f) -> vec3f {
    let v1 = quad[1] - quad[0];
    let v2 = quad[3] - quad[0];
    let normal = cross(v1, v2);
    let area = length(normal);
    let plane_distance = dot(normal, quad[0]);
    let denominator = dot(normal, mean_direction);
    let size = f32(textureDimensions(light_images).x);
    if area < 1e-8 || abs(denominator) < 1e-8 {
        return textureSampleLevel(light_images, light_sampler, vec2f(0.5), i32(layer), log2(size)).rgb;
    }
    let hit = mean_direction * (plane_distance / denominator) - quad[0];
    let a = dot(v1, v1);
    let b = dot(v1, v2);
    let c = dot(v2, v2);
    let e = dot(hit, v1);
    let f = dot(hit, v2);
    let st = vec2f(e * c - f * b, f * a - e * b) / (a * c - b * b);
    let lod = log2(max(size * abs(plane_distance) / (area * sqrt(area)), 1.0));
    return textureSampleLevel(light_images, light_sampler, vec2f(clamp(st.x, 0.0, 1.0), clamp(1.0 - st.y, 0.0, 1.0)),
        i32(layer), lod).rgb;
}

fn rect_light(light: Light, p: vec3f, n: vec3f, v: vec3f, albedo: vec3f, metallic: f32, roughness: f32, toon: vec4f) -> vec3f {
    let center = light.position_range.xyz;
    let right = light.axis_a.xyz;
    let up = light.axis_b.xyz;
    let two_sided = light.extra.w > 0.5;

    // Fall to zero at the range, measured from the rectangle's nearest point.
    let offset = p - center;
    let in_plane = clamp(vec2f(dot(offset, right) / dot(right, right), dot(offset, up) / dot(up, up)), vec2f(-1), vec2f(1));
    let ratio = length(offset - right * in_plane.x - up * in_plane.y) / light.position_range.w;
    var window = clamp(1.0 - ratio * ratio * ratio * ratio, 0.0, 1.0);
    if window <= 0.0 { return vec3f(0); }
    window *= window;

    let nv = clamp(dot(n, v), 1e-4, 1.0);
    let uv = ltc_coords(roughness, nv);
    let table = textureSampleLevel(ltc_table, ltc_sampler, uv, 0, 0.0);
    let magnitude = textureSampleLevel(ltc_table, ltc_sampler, uv, 1, 0.0).xy;
    let lobe_matrix = mat3x3f(vec3f(table.x, 0.0, table.z), vec3f(0.0, 1.0, 0.0), vec3f(table.y, 0.0, table.w));

    // Frame with the view direction in the xz plane, as the table was fitted.
    var t1 = v - n * dot(v, n);
    if dot(t1, t1) > 1e-8 {
        t1 = normalize(t1);
    } else {
        t1 = normalize(cross(n, select(vec3f(0, 1, 0), vec3f(1, 0, 0), abs(n.x) < 0.9)));
    }
    let to_local = transpose(mat3x3f(t1, cross(n, t1), n));
    let to_lobe = lobe_matrix * to_local;
    let corners = array<vec3f, 4>(center - right - up - p, center + right - up - p, center + right + up - p, center - right + up - p);
    var local: array<vec3f, 4>;
    var lobe: array<vec3f, 4>;
    for (var i = 0; i < 4; i++) {
        local[i] = to_local * corners[i];
        lobe[i] = to_lobe * corners[i];
    }
    let specular_form = ltc_integrate(lobe, two_sided);
    let diffuse_form = ltc_integrate(local, two_sided);
    var specular_tint = vec3f(1);
    var diffuse_tint = vec3f(1);
    if light.extra.y >= 0.0 {
        if specular_form.form > 0.0 { specular_tint = ltc_image(light.extra.y, lobe, specular_form.mean_direction); }
        if diffuse_form.form > 0.0 { diffuse_tint = ltc_image(light.extra.y, local, diffuse_form.mean_direction); }
    }
    if toon.x >= 0.0 {
        // Keep the LTC footprint and image tint, including lights straddling the horizon.
        let to_center = center - p;
        let cosine = dot(n, to_center) * inverseSqrt(max(dot(to_center, to_center), 1e-8));
        let diffuse = albedo * mix(vec3f(0.45), vec3f(1.35), toon_diffuse(cosine, toon.x)) * diffuse_form.form * diffuse_tint;
        let highlight = mix(vec3f(1), albedo, metallic) * step(0.15, specular_form.form) * toon.z * specular_tint;
        return light.color_offset.rgb * window * (diffuse + highlight);
    }
    let f0 = mix(vec3f(0.04), albedo, metallic);
    let specular = (f0 * magnitude.x + (1.0 - f0) * magnitude.y) * specular_form.form * specular_tint;
    let fresnel = f0 + (1.0 - f0) * pow(1.0 - nv, 5.0);
    let diffuse = (1.0 - fresnel) * (1.0 - metallic) * albedo * diffuse_form.form * diffuse_tint;
    return light.color_offset.rgb * window * (specular + diffuse);
}

// Share of the sunlight that passes the clouds on its way to a point (cloud_shadow.glsl). Texture rows start at the top,
// and cloud_shadow_fragment writes them that way.
fn cloud_shadow(p: vec3f) -> f32 {
    if frame.cloud_shadow.x <= 0.0 { return 1.0; }
    let rise = frame.cloud_shape.z - p.y;
    let at = p.xz + frame.cloud_shadow_sun.xy * rise - frame.cloud_shadow.zw;
    let light = textureSampleLevel(cloud_shadow_map, light_sampler, at / (frame.cloud_shadow.y + abs(at)) * 0.5 + 0.5, 0.0).r;
    return mix(light, 1.0, clamp(-rise / max(frame.cloud_shape.w, 1.0), 0.0, 1.0));
}

fn shadow(position: vec3f, normal: vec3f, light: vec3f) -> f32 {
    return cloud_shadow(position) * mapped_shadow(position, normal, light);
}

fn mapped_shadow(position: vec3f, normal: vec3f, light: vec3f) -> f32 {
    if frame.sun_direction.w == 0 { return 1; }
    let clip = frame.sun_projection * vec4f(position, 1);
    let uv = clip.xy * vec2f(0.5, -0.5) + 0.5;
    if any(uv <= vec2f(0)) || any(uv >= vec2f(1)) || clip.z < 0 || clip.z > 1 { return 1; }
    let texel = 1.0 / vec2f(textureDimensions(shadow_map));
    // A quality tier can shrink the map from 1024 texels, and a larger texel covers more depth.
    let bias = max(0.00025, 0.001 * (1.0 - dot(normal, light))) * max(1.0, 1024.0 * texel.x);
    var visibility = 0.0;
    for (var y = -1; y <= 1; y++) {
        for (var x = -1; x <= 1; x++) {
            visibility += textureSampleCompareLevel(shadow_map, shadow_sampler, uv + vec2f(f32(x), f32(y)) * texel, clip.z - bias);
        }
    }
    let edge = min(min(uv.x, uv.y), min(1.0 - uv.x, 1.0 - uv.y));
    return mix(1.0, visibility / 9.0, smoothstep(0.0, 0.045, edge));
}

fn orthographic_view() -> bool { return frame.view.w > 0.0; }

// View depth of a clip position: its w in perspective, linear in z for an orthographic camera, whose w is constant.
fn clip_view_depth(clip: vec4f) -> f32 {
    return select(clip.w, mix(frame.view.z, frame.view.w, clip.z), orthographic_view());
}

fn orthographic_forward() -> vec3f {
    return normalize(vec3f(frame.view_projection[0].z, frame.view_projection[1].z, frame.view_projection[2].z));
}

// Towards the eye (viewDirectionFrom in common.glsl). An orthographic camera sees every point along the same direction.
fn view_direction_from(position: vec3f) -> vec3f {
    if orthographic_view() { return -orthographic_forward(); }
    return direction(frame.eye_count.xyz - position);
}

// The froxel grid (fog_grid.glsl): exponential slices between the near and far planes.
fn fog_slice_depth(slice: f32) -> f32 {
    return frame.view.z * exp(frame.fog_grid.y * slice / max(frame.fog_grid.x, 1.0));
}

fn fog_slice_coordinate(depth: f32, near: f32, log_depth_range: f32) -> f32 {
    return log(max(depth, near) / near) * (frame.fog_grid.x / log_depth_range);
}

// Froxel and screen coordinates start at the top left, as fragment positions do; WebGPU NDC has Y up.
// A froxel column covers origin + direction * view depth.
struct FogRay {
    origin: vec3f,
    direction: vec3f,
};

fn fog_ray(uv: vec2f) -> FogRay {
    let p = frame.inverse_view_projection * vec4f(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, 0.0, 1.0);
    let near_point = p.xyz / p.w;
    if orthographic_view() {
        let forward = orthographic_forward();
        return FogRay(near_point - forward * frame.view.z, forward);
    }
    return FogRay(frame.eye_count.xyz, (near_point - frame.eye_count.xyz) / frame.view.z);
}

// Light scattered towards the eye in front of a pixel at a view depth (fog_surface.glsl), and the transmittance.
fn sample_fog(pixel: vec2f, view_depth: f32) -> vec4f {
    if frame.fog_grid.x == 0.0 { return vec4f(0, 0, 0, 1); }
    let slices = frame.fog_grid.x;
    let z = fog_slice_coordinate(view_depth, frame.view.z, frame.fog_grid.y);
    // Texel zero is the near plane and texel 'slices' is the far plane.
    let uvw = vec3f(pixel / frame.view.xy, (clamp(z, 0.0, slices) + 0.5) / (slices + 1.0));
    return textureSampleLevel(integrated_fog, fog_sampler, uvw, 0.0);
}

fn apply_fog(color: vec3f, pixel: vec2f, view_depth: f32) -> vec3f {
    let medium = sample_fog(pixel, view_depth);
    return color * medium.a + medium.rgb;
}

// Where rain and snow reach (weatherCoordinates and weatherSkyExposure in common.glsl). Texture rows start at the top,
// which WebGPU NDC puts at +Y.
fn weather_coordinates(world: vec3f) -> vec3f {
    let clip = (frame.weather_projection * vec4f(world, 1)).xyz;
    return vec3f(clip.x * 0.5 + 0.5, 0.5 - 0.5 * clip.y, clip.z);
}

fn weather_depth_at(uv: vec2f) -> f32 {
    let size = textureDimensions(weather_depth);
    return textureLoad(weather_depth, min(vec2u(uv * vec2f(size)), size - 1u), 0);
}

// How much of the sky reaches a surface with this normal, averaged over a 4x4 texel footprint with sliding weights
// and allowing for the surface's own slope (weatherSkyExposure in common.glsl, with loads in place of gathers).
fn weather_sky_exposure(world: vec3f, normal: vec3f) -> f32 {
    let size = vec2i(textureDimensions(weather_depth));
    let texel_metres = 2.0 / (frame.weather_projection[0][0] * f32(size.x));
    let uvz = weather_coordinates(world + vec3f(normal.x, 0, normal.z) * (2.0 * texel_metres));
    if any(uvz < vec3f(0)) || any(uvz > vec3f(1)) { return 1.0; }
    let tolerance = 0.08 + 0.18 * (1.0 - abs(normal.y));
    // Metres the surface falls per texel along the map's u (world +X) and v (world +Z).
    let fall = normal.xz / max(abs(normal.y), 0.5) * texel_metres;
    let depth = uvz.z * frame.weather_volume.y;
    let t = uvz.xy * vec2f(size) - 0.5;
    let base = floor(t);
    let f = t - base;
    var exposed = 0.0;
    for (var b = 0; b < 4; b++) {
        let wy = select(select(1.0, f.y, b == 3), 1.0 - f.y, b == 0);
        for (var a = 0; a < 4; a++) {
            let wx = select(select(1.0, f.x, a == 3), 1.0 - f.x, a == 0);
            let offset = vec2f(f32(a), f32(b)) - 1.0 - f;
            let texel = clamp(vec2i(base) + vec2i(a - 1, b - 1), vec2i(0), size - 1);
            let blocker = textureLoad(weather_depth, texel, 0) * frame.weather_volume.y;
            let allowed = tolerance + max(-dot(fall, offset), 0.0);
            exposed += (1.0 - smoothstep(allowed, allowed + 0.10, depth - blocker)) * wx * wy;
        }
    }
    return exposed / 9.0;
}

// A value in [0, 1) per integer cell, hashed from the integer coordinates so neighbouring cells agree on their shared
// corners (weatherNoiseHash in surface_lighting.glsl).
fn weather_noise_hash(cell: vec2i) -> f32 {
    return f32(weather_hash(u32(cell.x) ^ weather_hash(u32(cell.y))) >> 8u) * (1.0 / 16777216.0);
}

fn weather_noise(p: vec2f) -> f32 {
    let cell = vec2i(floor(p));
    var f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(weather_noise_hash(cell), weather_noise_hash(cell + vec2i(1, 0)), f.x),
        mix(weather_noise_hash(cell + vec2i(0, 1)), weather_noise_hash(cell + 1), f.x), f.y);
}

fn weather_region_weight(region: WeatherRegion, p: vec3f) -> f32 {
    let offset = p - region.center.xyz;
    let from_center = abs(vec3f(dot(offset, region.axis_x.xyz), dot(offset, region.axis_y.xyz), dot(offset, region.axis_z.xyz)));
    let from_box = length(max(from_center - vec3f(region.axis_x.w, region.axis_y.w, region.axis_z.w), vec3f(0)));
    let outside = select(from_box, length(offset) - region.axis_x.w, region.axis_y.w < 0.0);
    if outside <= 0.0 { return region.look.y; }
    if outside >= region.center.w { return 0.0; }
    return region.look.y * (1.0 - outside / region.center.w);
}

struct LocalWeather {
    amounts: vec4f, // rain, snow, wetness, snow cover
    puddles: f32,
};

// The scene's weather with the regions at a point blended over it (weatherAt in common.glsl).
fn weather_at(p: vec3f) -> LocalWeather {
    var here = LocalWeather(frame.weather, frame.weather_look.w);
    for (var i = 0u; i < u32(frame.weather_region_count.x); i++) {
        let weight = weather_region_weight(frame.weather_regions[i], p);
        here.amounts = mix(here.amounts, frame.weather_regions[i].amounts, weight);
        here.puddles = mix(here.puddles, frame.weather_regions[i].look.x, weight);
    }
    return here;
}

struct WeatheredSurface {
    n: vec3f,
    albedo: vec3f,
    metallic: f32,
    roughness: f32,
};

struct GroundMarked {
    n: vec3f,
    albedo: vec3f,
    occlusion: f32,
};

var<private> takes_ground_marks: bool; // For the debug view, which water has too.

fn ground_mark(p: vec2f, dx: vec2f, dy: vec2f) -> vec2f {
    return textureSampleGrad(ground_mark_map, cloud_noise_sampler, p * frame.ground_marks.x, dx, dy).rg;
}

// What marks do to a surface that takes them, seen by looking into them along the view (groundMarkSurface with relief in
// ground_marks.glsl).
fn ground_mark_surface(position: vec3f, dpdx_world: vec3f, dpdy_world: vec3f, geometric_normal: vec3f, input: GroundMarked) -> GroundMarked {
    var s = input;
    takes_ground_marks = instance.triplanar.w >= 2.0 && frame.ground_marks.w > 0.0;
    if !takes_ground_marks || geometric_normal.y < 0.5 || s.n.y <= 0.05 { return s; }
    let fade = 1.0 - smoothstep(0.9 * frame.ground_marks.z, frame.ground_marks.z, distance(position.xz, frame.ground_camera.xy));
    if fade <= 0.0 { return s; }
    var p = position.xz;
    let dx = dpdx_world.xz * frame.ground_marks.x;
    let dy = dpdy_world.xz * frame.ground_marks.x;
    if textureSampleLevel(ground_mark_map, cloud_noise_sampler, p * frame.ground_marks.x, 4.0).g <= 0.0 { return s; } // Nothing within half a metre.
    let view = view_direction_from(position);
    let slope = view.xz / max(view.y, 0.2);
    const STEPS = 12;
    let layer = 0.3 / f32(STEPS);
    var before = 0.0;
    var down = 0.0;
    for (var i = 0; i <= STEPS; i++) {
        down = f32(i) * layer;
        let gap = -ground_mark(p - slope * down, dx, dy).r - down;
        if gap <= 0.0 {
            if i > 0 { down -= layer * (1.0 - before / max(before - gap, 1e-6)); }
            break;
        }
        before = gap;
    }
    p -= slope * down;
    let mark = ground_mark(p, dx, dy);
    // Differences over a texel, or over the pixel where that is wider.
    let e = max(frame.ground_marks.y, 0.5 * max(length(dpdx_world.xz), length(dpdy_world.xz)));
    let rise = vec2f(ground_mark(p + vec2f(e, 0), dx, dy).r - ground_mark(p - vec2f(e, 0), dx, dy).r,
        ground_mark(p + vec2f(0, e), dx, dy).r - ground_mark(p - vec2f(0, e), dx, dy).r) / (2.0 * e);
    s.n = direction(s.n - vec3f(rise.x, 0, rise.y) * (fade * s.n.y));
    let pressed = select(0.0, fade, mark.r < 0.0);
    s.albedo *= 1.0 - mark.g * pressed;
    s.occlusion *= 1.0 - 0.45 * pressed * clamp(-mark.r / 0.12, 0.0, 1.0);
    return s;
}

// Wet, puddled and snowy surfaces where the sky reaches them (weatherSurface in surface_lighting.glsl).
fn weather_surface(position: vec3f, geometric_normal: vec3f, input: WeatheredSurface) -> WeatheredSurface {
    var s = input;
    let local_weather = weather_at(position);
    let weather = local_weather.amounts;
    if weather.z <= 0.0 && weather.w <= 0.0 { return s; }
    let exposed = weather_sky_exposure(position, geometric_normal);
    if exposed <= 0.0 { return s; }
    let p = position.xz;
    let grain = weather_noise(p * 1.43) * 0.74 + weather_noise(p * 5.2) * 0.26;
    let wet = weather.z * exposed * smoothstep(-0.15, 0.58, geometric_normal.y);
    let puddle = wet * smoothstep(0.982, 0.999, geometric_normal.y) * smoothstep(0.52, 0.73, grain) * local_weather.puddles;
    s.albedo *= 1.0 - 0.36 * wet - 0.24 * puddle;
    s.roughness = mix(s.roughness, max(0.09, s.roughness * 0.42), wet);
    s.roughness = mix(s.roughness, 0.055, puddle);
    if puddle > 0.0 && weather.x > 0.0 {
        let tile = vec2i(floor(p * 2.5));
        let seed = weather_noise_hash(tile);
        let local = fract(p * 2.5) - 0.5 - vec2f(seed - 0.5, weather_noise_hash(tile + 2) - 0.5) * 0.36;
        let radius = length(local);
        let age = fract(frame.cloud_wind.z * (0.8 + seed) + seed * 13.0);
        let ring = sin((radius - age * 0.57) * 44.0) * (1.0 - smoothstep(0.0, 0.16, abs(radius - age * 0.57)));
        let ripple = ring * (1.0 - age) * (1.0 - smoothstep(0.25, 0.5, length(fract(p * 2.5) - 0.5)));
        s.n = normalize(mix(s.n, geometric_normal, puddle * 0.8) +
            vec3f(local.x, 0, local.y) / max(radius, 0.01) * (0.09 * ripple * puddle * weather.x));
    }
    let snow = weather.w * exposed * smoothstep(0.48, 0.87, geometric_normal.y)
        * smoothstep(0.10, 0.67, grain + weather.w * 0.24);
    s.albedo = mix(s.albedo, vec3f(0.78, 0.86, 0.95), snow);
    s.metallic = mix(s.metallic, 0.0, snow);
    s.roughness = mix(s.roughness, 0.82, snow);
    s.n = normalize(mix(s.n, geometric_normal, snow * 0.75));
    return s;
}

// Decals (decal_surface.glsl): the shared DecalBatcher sorts the visible decals and bins them into 32 x 18 screen tiles,
// and each surface sample applies the decals of its tile in draw order, before lighting.
struct ProjectedDecal {
    world_to_box: mat4x4f,
    tint: vec4f,
    surface: vec4f, // blend, albedo weight (a wet mask's soaked height, -0.5 bottom to 0.5 top), roughness, metallic
    fade: vec4f,    // grazing cosines, distance fade range
    maps: vec4f,    // albedo and normal layers of decal_images (-1 none), normal strength, DecalMask (1 and 2 wet)
    layers: vec4u,  // x = receive mask
};
@group(0) @binding(17) var<storage, read> projected_decals: array<ProjectedDecal>;
@group(0) @binding(28) var<storage, read> decal_tiles: array<u32>;
@group(0) @binding(29) var decal_images: texture_2d_array<f32>;

fn apply_decals(position: vec3f, geometric: vec3f, receiver: u32, pixel: vec2f, dpdx_world: vec3f, dpdy_world: vec3f,
                input: WeatheredSurface) -> WeatheredSurface {
    var s = input;
    if receiver == 0u { return s; }
    let grid = vec2i(32, 18);
    let tile = clamp(vec2i(pixel * vec2f(grid) / frame.view.xy), vec2i(0), grid - 1);
    let header = u32(2 * (tile.y * grid.x + tile.x));
    let end = decal_tiles[header + 1u];
    for (var i = decal_tiles[header]; i < end; i++) {
        let decal = projected_decals[decal_tiles[i]];
        if (receiver & decal.layers.x) == 0u { continue; }
        let box = decal.world_to_box;
        let local = (box * vec4f(position, 1.0)).xyz;
        if any(abs(local) > vec3f(0.5)) { continue; }
        let axis = normalize(vec3f(box[0].z, box[1].z, box[2].z));
        var weight = smoothstep(decal.fade.x, decal.fade.y, dot(geometric, axis));
        if decal.fade.w > 0.0 {
            weight *= 1.0 - smoothstep(decal.fade.z, decal.fade.w, distance(position, frame.eye_count.xyz));
        }
        if weight <= 0.0 { continue; }

        if decal.maps.w > 0.0 {
            // Wet mask (DecalMask): soaked below the box height surface.y, drying out towards the top and the outline.
            let across = abs(local.xy) * 2.0;
            let outline = select(max(across.x, across.y), length(across), decal.maps.w > 1.5);
            let soak = weight * clamp(decal.surface.x, 0.0, 1.0) * (1.0 - smoothstep(decal.surface.y, 0.5, local.z))
                * (1.0 - smoothstep(0.7, 1.0, outline));
            s.albedo *= mix(vec3f(1.0), decal.tint.rgb, soak);
            if decal.surface.z >= 0.0 { s.roughness = mix(s.roughness, clamp(decal.surface.z, 0.045, 1.0), soak); }
            s.n = normalize(mix(s.n, geometric, 0.6 * soak));
            continue;
        }
        let u = vec3f(box[0].x, box[1].x, box[2].x);
        let v = -vec3f(box[0].y, box[1].y, box[2].y);
        let uv = vec2f(0.5 + local.x, 0.5 - local.y);
        let dx = vec2f(dot(u, dpdx_world), dot(v, dpdx_world));
        let dy = vec2f(dot(u, dpdy_world), dot(v, dpdy_world));
        var color = decal.tint;
        if decal.maps.x >= 0.0 {
            color *= textureSampleGrad(decal_images, light_sampler, uv, i32(decal.maps.x), dx, dy);
        }
        weight *= clamp(color.a * decal.surface.x, 0.0, 1.0);
        s.albedo = mix(s.albedo, color.rgb, weight * clamp(decal.surface.y, 0.0, 1.0));
        if decal.surface.z >= 0.0 { s.roughness = mix(s.roughness, clamp(decal.surface.z, 0.045, 1.0), weight); }
        if decal.surface.w >= 0.0 { s.metallic = mix(s.metallic, min(decal.surface.w, 1.0), weight); }
        if decal.maps.y >= 0.0 && decal.maps.z > 0.0 && weight > 0.0 {
            // Reconstruct the U/V tangent frame on the receiver, retaining the underlying normal map.
            var tangent = cross(v, geometric);
            tangent *= select(1.0, -1.0, dot(tangent, u) < 0.0);
            tangent -= s.n * dot(tangent, s.n);
            if dot(tangent, tangent) > 1e-10 {
                tangent = normalize(tangent);
                var bitangent = cross(s.n, tangent);
                bitangent *= select(1.0, -1.0, dot(bitangent, v) < 0.0);
                var mapped = textureSampleGrad(decal_images, light_sampler, uv, i32(decal.maps.y), dx, dy).xyz * 2.0 - 1.0;
                mapped = vec3f(mapped.xy * decal.maps.z * weight, mapped.z);
                s.n = normalize(tangent * mapped.x + bitangent * mapped.y + s.n * max(mapped.z, 0.01));
            }
        }
    }
    return s;
}

// Interleaved gradient noise that moves each frame by the golden ratio, which jitters ray marches across pixels.
fn cloud_jitter(pixel: vec2f, frame_index: f32) -> f32 {
    let spatial = fract(52.9829189 * fract(dot(pixel, vec2f(0.06711056, 0.00583715))));
    return fract(spatial + frame_index * 0.61803398875);
}

// Clouds (clouds.glsl): a slab of Perlin-Worley noise between the cloud altitude and its thickness, raymarched with a
// two-tap light march towards the sun, drifting with the wind or the weather.
const CLOUD_MAX_DISTANCE = 40000.0;
const CLEAR_CLOUD = vec4f(0.0, 0.0, 0.0, 1.0);

fn cloud_density(position: vec3f, height: f32, detail: bool) -> f32 {
    let p = position * max(1.0, frame.weather_drift.z);
    let shape = textureSampleLevel(cloud_shape_noise, cloud_noise_sampler, p * (0.00045 / 16.0), 0.0).r;
    let profile = smoothstep(0.0, 0.15, height) * (1.0 - smoothstep(0.55, 1.0, height));
    var d = shape * profile - (1.0 - frame.cloud_shape.x) * 0.75;
    if detail && d > 0.0 {
        let erosion = textureSampleLevel(cloud_detail_noise, cloud_noise_sampler, p * (0.00045 * 5.0 / 8.0), 0.0).r;
        d -= (erosion - 0.46) * 0.18;
    }
    return max(d, 0.0) * 4.0 * frame.cloud_shape.y;
}

fn henyey_greenstein(cos_theta: f32, g: f32) -> f32 {
    let g2 = g * g;
    return (1.0 - g2) / pow(1.0 + g2 - 2.0 * g * cos_theta, 1.5);
}

struct CloudSample {
    color: vec4f,    // premultiplied in-scattered radiance, transmittance
    distance: f32,   // opacity-weighted distance used to reproject the volume
};

fn march_clouds(origin: vec3f, direction: vec3f, jitter: f32, steps: i32) -> CloudSample {
    let bottom = frame.cloud_shape.z;
    let thickness = frame.cloud_shape.w;
    if frame.cloud_shape.x <= 0.0 || frame.cloud_shape.y <= 0.0 || thickness <= 0.0 || abs(direction.y) < 1e-3 {
        return CloudSample(CLEAR_CLOUD, 0.0);
    }
    let t_bottom = (bottom - origin.y) / direction.y;
    let t_top = (bottom + thickness - origin.y) / direction.y;
    let t_near = max(min(t_bottom, t_top), 0.0);
    let t_far = min(max(t_bottom, t_top), CLOUD_MAX_DISTANCE);
    if t_far <= t_near { return CloudSample(CLEAR_CLOUD, 0.0); }

    let step_length = (t_far - t_near) / f32(steps);
    let to_sun = normalize(-frame.sun_direction.xyz);
    let cos_theta = dot(direction, to_sun);
    let phase = mix(henyey_greenstein(cos_theta, -0.25), henyey_greenstein(cos_theta, 0.65), 0.7) * 0.25;
    let across = normalize(cross(to_sun, select(vec3f(1, 0, 0), vec3f(0, 1, 0), abs(to_sun.y) < 0.9)));
    let light_step = thickness * 0.3;
    let light_near = (to_sun + across * 0.12) * light_step * 0.5;
    let light_far = (to_sun - across * 0.22) * light_step * 1.5;
    let shift = select(frame.cloud_wind.xy * frame.cloud_wind.z, frame.weather_drift.xy, frame.weather_drift.z > 0.0);
    let noise_origin = origin - vec3f(shift.x, 0.0, shift.y);

    var transmittance = 1.0;
    var scattered = vec3f(0.0);
    var distance = 0.0;
    var empty = 0;
    var skipped = false;
    var i = 0;
    loop {
        if i >= steps { break; }
        let t = t_near + (f32(i) + jitter) * step_length;
        let height = (origin.y + direction.y * t - bottom) / thickness;
        let p = noise_origin + direction * t;
        let density = cloud_density(p, height, true);
        if density <= 0.001 {
            // Search at twice the spacing after empty samples. Keep the final sample as an anchor.
            empty++;
            skipped = empty >= 2 && i + 2 < steps;
            i += select(1, 2, skipped);
            continue;
        }
        if skipped {
            // Revisit the skipped interval before integrating the cloud boundary.
            skipped = false;
            empty = 0;
            i--;
            continue;
        }
        empty = 0;

        let h_near = height + light_near.y / thickness;
        let h_far = height + light_far.y / thickness;
        var light_depth = 0.0;
        if h_near > 0.0 && h_near < 1.0 { light_depth += cloud_density(p + light_near, h_near, false); }
        if h_far > 0.0 && h_far < 1.0 { light_depth += cloud_density(p + light_far, h_far, false); }
        light_depth *= light_step * 0.0012;
        let sun_visibility = exp(-light_depth) + 0.25 * exp(-light_depth * 0.2);
        let ambient = mix(frame.horizon.rgb, frame.zenith.rgb, height) * mix(0.6, 1.2, height);
        let light = frame.sun_color.rgb * sun_visibility * phase + ambient;
        let step_transmittance = exp(-density * step_length * 0.0012);
        let weight = transmittance * (1.0 - step_transmittance);
        scattered += weight * light;
        distance += weight * t;
        transmittance *= step_transmittance;
        if transmittance < 0.02 { break; }
        i++;
    }

    distance = distance / max(1.0 - transmittance, 1e-6);
    let fade = 1.0 - smoothstep(0.4, 1.0, t_near / CLOUD_MAX_DISTANCE);
    return CloudSample(vec4f(scattered * fade, mix(1.0, transmittance, fade)), distance);
}

// How much sunlight passes the clouds, for the points of their base that cloud_shadow looks up (cloud_shadow.frag).
fn cloud_transmittance(start: vec2f) -> f32 {
    let steps = 8;
    let thickness = frame.cloud_shape.w;
    let slope = frame.cloud_shadow_sun.xy;
    let shift = select(frame.cloud_wind.xy * frame.cloud_wind.z, frame.weather_drift.xy, frame.weather_drift.z > 0.0);
    var depth = 0.0;
    for (var i = 0; i < steps; i++) {
        let height = (f32(i) + 0.5) / f32(steps);
        let at = start + slope * (height * thickness) - shift;
        depth += cloud_density(vec3f(at.x, frame.cloud_shape.z + height * thickness, at.y), height, true);
    }
    return exp(-depth * thickness * sqrt(1.0 + dot(slope, slope)) / f32(steps) * 0.0012);
}

@fragment fn cloud_shadow_fragment(input: PostVaryings) -> @location(0) vec4f {
    let n = input.uv * 2.0 - 1.0;
    let start = frame.cloud_shadow.zw + n * frame.cloud_shadow.y / max(1.0 - abs(n), vec2f(1e-3));
    let taps = 6;
    var passed = 0.0;
    for (var i = 0; i < taps; i++) {
        let angle = f32(i) * 2.39996323;
        passed += cloud_transmittance(start + vec2f(cos(angle), sin(angle)) * (frame.cloud_shadow_sun.z * sqrt((f32(i) + 0.5) / f32(taps))));
    }
    passed /= f32(taps);
    // An overcast weather already dims the sun everywhere, and a shadow only counts where it is darker than that.
    return vec4f(min((1.0 - frame.cloud_shadow.x * (1.0 - passed)) / frame.cloud_shadow_sun.w, 1.0), 0, 0, 1);
}

// Radiance arriving from a direction: a gradient sky above the horizon, flat ground below (skyRadiance in common.glsl).
fn sky_radiance(direction: vec3f) -> vec3f {
    let sky = mix(frame.horizon.rgb, frame.zenith.rgb, pow(max(direction.y, 0.0), 0.5));
    return mix(frame.ground.rgb, sky, smoothstep(-0.08, 0.02, direction.y));
}

// What a mirror-like surface reflects where the screen holds nothing (the prefiltered cube env_sky.frag bakes on
// desktop): the gradient sky behind the clouds, without the sun disc, which the surfaces light analytically.
fn environment_radiance(direction: vec3f, pixel: vec2f) -> vec3f {
    let clouds = march_clouds(frame.eye_count.xyz, direction, cloud_jitter(pixel, 0.0), 16).color;
    return sky_radiance(direction) * clouds.a + clouds.rgb;
}


// Image-based lighting (IblMaps.cs): the sky and its clouds in a cube (env_sky.frag), its GGX-prefiltered copy with one
// roughness per mip, the irradiance cube and the split-sum BRDF table, read by surfaces, water and fog.
@group(0) @binding(23) var prefiltered_map: texture_cube<f32>;
@group(0) @binding(24) var irradiance_map: texture_cube<f32>;
@group(0) @binding(25) var brdf_lut: texture_2d<f32>;
// The full-resolution screen-space AO and premultiplied reflections, read by opaque surfaces only.
@group(0) @binding(26) var screen_ao: texture_2d<f32>;
@group(0) @binding(27) var screen_reflection: texture_2d<f32>;
override opaque_pass: bool = false;

// Reflection probes (reflection_probes.glsl): the baked pictures of the scene's surroundings, which replace the sky in
// reflections inside their volumes. Mirrors GpuReflectionProbe in ReflectionProbes.cs.
struct ReflectionProbe {
    axis_x: vec4f,
    axis_y: vec4f,
    axis_z: vec4f,
    center: vec4f,
    extent: vec4f,
    box_min: vec4f,
    box_max: vec4f,
    picture: vec4f,
};
struct ReflectionProbes {
    count: vec4u,
    items: array<ReflectionProbe, 16>,
};
@group(0) @binding(33) var<uniform> reflection_probes: ReflectionProbes;
@group(0) @binding(34) var reflection_probe_map: texture_cube_array<f32>;

fn probe_local(probe: ReflectionProbe, v: vec4f) -> vec3f {
    return vec3f(dot(probe.axis_x, v), dot(probe.axis_y, v), dot(probe.axis_z, v));
}

// 1 inside the volume, falling to 0 over the blend distance. The centimetre keeps walls on the boundary inside.
fn probe_weight(probe: ReflectionProbe, position: vec3f) -> f32 {
    let local = position - probe.center.xyz;
    let outside = select(length(max(abs(local) - probe.extent.xyz, vec3f(0))), length(local) - probe.extent.x, probe.extent.w > 0.0) - 0.01;
    if outside <= 0.0 { return 1.0; }
    return select(0.0, 1.0 - outside / probe.center.w, outside < probe.center.w);
}

// Where the reflection leaves the projection box, seen from the place of the picture (Lagarde and Zanuttini 2012).
fn probe_direction(probe: ReflectionProbe, local: vec3f, direction: vec3f) -> vec3f {
    let along = probe_local(probe, vec4f(direction, 0));
    if probe.box_min.w == 0.0 { return along; }
    let start = clamp(local, probe.box_min.xyz, probe.box_max.xyz);
    let safe = select(along, vec3f(1e-6), abs(along) < vec3f(1e-6));
    let reach = max((probe.box_min.xyz - start) / safe, (probe.box_max.xyz - start) / safe);
    let hit = start + along * min(reach.x, min(reach.y, reach.z));
    return select(along, hit, dot(hit, hit) > 1e-8);
}

// What a surface reflects of its surroundings: the first two probes that reach it, then the prefiltered sky.
fn reflected_surroundings(position: vec3f, direction: vec3f, roughness: f32) -> vec3f {
    let max_mip = f32(textureNumLevels(prefiltered_map) - 1);
    let sky = textureSampleLevel(prefiltered_map, light_sampler, direction, roughness * max_mip).rgb;
    var sum = vec3f(0);
    var remaining = 1.0;
    var used = 0;
    for (var i = 0u; i < reflection_probes.count.x && used < 2 && remaining > 0.0; i++) {
        let probe = reflection_probes.items[i];
        let local = probe_local(probe, vec4f(position, 1));
        let weight = probe_weight(probe, local);
        if weight <= 0.0 { continue; }
        sum += remaining * weight * probe.box_max.w * textureSampleLevel(reflection_probe_map, light_sampler,
            probe_direction(probe, local, direction), i32(probe.picture.x), probe.picture.y + roughness * probe.picture.z).rgb;
        remaining *= 1.0 - weight;
        used++;
    }
    return sum + remaining * sky;
}

struct IblFace {
    face_roughness: vec4f, // x = cube face, y = roughness of the prefiltered mip
};
@group(1) @binding(80) var<uniform> ibl_face: IblFace;
@group(1) @binding(81) var ibl_source: texture_cube<f32>;
@group(1) @binding(82) var ibl_level: texture_2d_array<f32>;
@group(1) @binding(83) var ibl_sampler: sampler;

// Direction through uv (0..1 from the top left) of a cube face, following the Vulkan face table (ibl_common.glsl).
fn cube_direction(face: u32, uv: vec2f) -> vec3f {
    let c = uv * 2.0 - 1.0;
    switch face {
        case 0u: { return vec3f(1, -c.y, -c.x); }
        case 1u: { return vec3f(-1, -c.y, c.x); }
        case 2u: { return vec3f(c.x, 1, c.y); }
        case 3u: { return vec3f(c.x, -1, -c.y); }
        case 4u: { return vec3f(c.x, -c.y, 1); }
        default: { return vec3f(-c.x, -c.y, -1); }
    }
}

fn hammersley(i: u32, count: u32) -> vec2f {
    return vec2f(f32(i) / f32(count), f32(reverseBits(i)) * 2.3283064365386963e-10);
}

// Half vector sampled from the GGX distribution around n; a is roughness squared.
fn importance_sample_ggx(xi: vec2f, n: vec3f, a: f32) -> vec3f {
    let phi = 2.0 * PI * xi.x;
    let cos_theta = sqrt((1.0 - xi.y) / (1.0 + (a * a - 1.0) * xi.y));
    let sin_theta = sqrt(max(1.0 - cos_theta * cos_theta, 0.0));
    let h = vec3f(sin_theta * cos(phi), sin_theta * sin(phi), cos_theta);
    let up = select(vec3f(1, 0, 0), vec3f(0, 0, 1), abs(n.z) < 0.999);
    let t = normalize(cross(up, n));
    let b = cross(n, t);
    return normalize(t * h.x + b * h.y + n * h.z);
}

// env_sky.frag: the gradient sky behind the clouds, without the sun disc, which surfaces light analytically.
@fragment fn env_sky(input: PostVaryings) -> @location(0) vec4f {
    let face = u32(ibl_face.face_roughness.x);
    return vec4f(environment_radiance(normalize(cube_direction(face, input.uv)), input.clip.xy), 1);
}

// The 2 x 2 box filter of a blit between mips: one bilinear tap at the centre of the four source texels.
@fragment fn env_downsample(input: PostVaryings) -> @location(0) vec4f {
    return textureSampleLevel(ibl_level, ibl_sampler, input.uv, i32(ibl_face.face_roughness.x), 0.0);
}

// ibl_prefilter.frag: the environment convolved with the GGX lobe of one roughness, reading coarser mips where the lobe
// is wide.
@fragment fn ibl_prefilter(input: PostVaryings) -> @location(0) vec4f {
    let n = normalize(cube_direction(u32(ibl_face.face_roughness.x), input.uv));
    let roughness = ibl_face.face_roughness.y;
    if roughness < 0.001 { return vec4f(textureSampleLevel(ibl_source, ibl_sampler, n, 0.0).rgb, 1); }
    let a = roughness * roughness;
    let a2 = a * a;
    let size = f32(textureDimensions(ibl_source).x);
    let texel_solid_angle = 4.0 * PI / (6.0 * size * size);
    let samples = 128u;
    var sum = vec3f(0);
    var weight = 0.0;
    for (var i = 0u; i < samples; i++) {
        let h = importance_sample_ggx(hammersley(i, samples), n, a);
        let l = normalize(2.0 * dot(n, h) * h - n);
        let nl = dot(n, l);
        if nl <= 0.0 { continue; }
        let nh = max(dot(n, h), 0.0);
        let denominator = nh * nh * (a2 - 1.0) + 1.0;
        let pdf = a2 / (PI * denominator * denominator) * 0.25; // With V = N, NdotH / (4 VdotH) is 1/4.
        let sample_solid_angle = 1.0 / (f32(samples) * pdf + 1e-4);
        let lod = max(0.5 * log2(sample_solid_angle / texel_solid_angle), 0.0);
        sum += textureSampleLevel(ibl_source, ibl_sampler, l, lod).rgb * nl;
        weight += nl;
    }
    return vec4f(sum / max(weight, 1e-4), 1);
}

// ibl_irradiance.frag: the cosine-weighted average radiance around each direction, from a coarse mip.
@fragment fn ibl_irradiance(input: PostVaryings) -> @location(0) vec4f {
    let n = normalize(cube_direction(u32(ibl_face.face_roughness.x), input.uv));
    let right = normalize(cross(select(vec3f(1, 0, 0), vec3f(0, 1, 0), abs(n.y) < 0.999), n));
    let up = cross(n, right);
    let phi_steps = 96;
    let theta_steps = 24;
    let d_phi = 2.0 * PI / f32(phi_steps);
    let d_theta = 0.5 * PI / f32(theta_steps);
    var sum = vec3f(0);
    for (var i = 0; i < phi_steps; i++) {
        let phi = (f32(i) + 0.5) * d_phi;
        for (var j = 0; j < theta_steps; j++) {
            let theta = (f32(j) + 0.5) * d_theta;
            let l = sin(theta) * cos(phi) * right + sin(theta) * sin(phi) * up + cos(theta) * n;
            sum += textureSampleLevel(ibl_source, ibl_sampler, l, 4.0).rgb * cos(theta) * sin(theta);
        }
    }
    return vec4f(sum * d_phi * d_theta / PI, 1);
}

// ibl_brdf.frag: the split-sum scale and bias applied to F0, indexed by (N.V, roughness).
@fragment fn ibl_brdf(input: PostVaryings) -> @location(0) vec4f {
    let nv = max(input.uv.x, 1e-3);
    let roughness = input.uv.y;
    let a = roughness * roughness;
    let k = a * 0.5;
    let v = vec3f(sqrt(1.0 - nv * nv), 0, nv);
    let samples = 256u;
    var scale = 0.0;
    var bias = 0.0;
    var sheen = 0.0;
    for (var i = 0u; i < samples; i++) {
        let xi = hammersley(i, samples);
        // The sheen's directional albedo: importance sample D_Charlie(H) * (N.H), then integrate the Neubelt visibility.
        let sin_theta = pow(xi.x, 1.0 / (2.0 + 1.0 / max(a, 0.0049)));
        let cos_theta = sqrt(max(1.0 - sin_theta * sin_theta, 0.0));
        let sheen_h = vec3f(sin_theta * vec2f(cos(2.0 * PI * xi.y), sin(2.0 * PI * xi.y)), cos_theta);
        let sheen_vh = dot(v, sheen_h);
        let sheen_nl = 2.0 * sheen_vh * cos_theta - nv;
        if sheen_nl > 0.0 { sheen += (sheen_vh * sheen_nl) / max(cos_theta * (nv + sheen_nl - nv * sheen_nl), 1e-5); }
        let h = importance_sample_ggx(xi, vec3f(0, 0, 1), a);
        let l = normalize(2.0 * dot(v, h) * h - v);
        if l.z <= 0.0 { continue; }
        let vh = max(dot(v, h), 0.0);
        let g = (nv / (nv * (1.0 - k) + k)) * (l.z / (l.z * (1.0 - k) + k));
        let visibility = g * vh / (h.z * nv);
        let fresnel = pow(1.0 - vh, 5.0);
        scale += (1.0 - fresnel) * visibility;
        bias += fresnel * visibility;
    }
    return vec4f(vec2f(scale, bias) / f32(samples), clamp(sheen / f32(samples), 0.0, 1.0), 0);
}

// The split-sum ambient of environment() in surface_lighting.glsl: irradiance for the diffuse lobe, the prefiltered
// cube for the specular one, with the screen-space AO and reflections on opaque surfaces.
fn environment(position: vec3f, albedo: vec3f, metallic: f32, roughness: f32, n: vec3f, v: vec3f, pixel: vec2f) -> vec3f {
    let ambient = ambient_light(position, albedo, metallic, roughness, n, v, pixel, 0.04);
    return ambient.diffuse + ambient.specular;
}

struct Ambient {
    diffuse: vec3f,
    specular: vec3f,
};

// environment() with its diffuse and specular lobes apart, for a dielectric reflectance of the material's index of refraction.
fn ambient_light(position: vec3f, albedo: vec3f, metallic: f32, roughness: f32, n: vec3f, v: vec3f, pixel: vec2f, dielectric: f32) -> Ambient {
    let nv = max(dot(n, v), 1e-4);
    let f0 = mix(vec3f(dielectric), albedo, metallic);
    let f = f0 + (max(vec3f(1.0 - roughness), f0) - f0) * pow(1.0 - nv, 5.0);
    let diffuse = (1.0 - f) * (1.0 - metallic) * albedo * textureSampleLevel(irradiance_map, light_sampler, n, 0.0).rgb;
    let prefiltered = reflected_surroundings(position, reflect(-v, n), roughness);
    let brdf = textureSampleLevel(brdf_lut, light_sampler, vec2f(nv, roughness), 0.0).rg;
    var ao = 1.0;
    var ssr = vec4f(0);
    if opaque_pass {
        let texel = vec2i(pixel);
        if frame.screen_space.x > 0.0 { ao = mix(1.0, textureLoad(screen_ao, texel, 0).r, frame.screen_space.x); }
        if frame.screen_space.y > 0.0 && roughness < frame.screen_space.z { ssr = textureLoad(screen_reflection, texel, 0); }
    }
    // Multi-bounce AO (Jimenez et al. 2016) and the specular occlusion of Lagarde and de Rousiers 2014.
    let bounced = max(vec3f(ao), ((2.0404 * albedo - 0.3324) * ao + (-4.7951 * albedo + 0.6417)) * ao * ao
        + (2.7552 * albedo + 0.6903) * ao);
    let specular_occlusion = clamp(pow(nv + ao, exp2(-16.0 * roughness - 1.0)) - 1.0 + ao, 0.0, 1.0);
    return Ambient(diffuse * min(bounced, vec3f(1)), (prefiltered * (1.0 - ssr.a) + ssr.rgb) * (f * brdf.x + brdf.y) * specular_occlusion);
}

// Toon shading (toonDiffuse, shadeToon and the ambient of lightSurface in surface_lighting.glsl). A ramp strip stores one
// RGB multiplier per band; level zero is fetched so that filtering cannot soften the steps.
fn toon_diffuse(cosine: f32, bands: f32) -> vec3f {
    let x = clamp(cosine, 0.0, 1.0);
    //#engine
    if bands == 0.0 {
        let width = i32(textureDimensions(toon_ramp, 0).x);
        return textureLoad(toon_ramp, vec2i(min(i32(x * f32(width)), width - 1), 0), 0).rgb;
    }
    //#end
    return vec3f(min(floor(x * bands), bands - 1.0) / (bands - 1.0));
}

fn shade_toon(n: vec3f, v: vec3f, l: vec3f, albedo: vec3f, roughness: f32, metallic: f32) -> vec3f {
    let cosine = dot(n, l);
    if cosine <= 0.0 { return vec3f(0); }
    let highlight = step(mix(0.995, 0.70, roughness), dot(n, direction(v + l)));
    let specular = mix(vec3f(1), albedo, metallic) * highlight * instance.toon.z;
    return albedo * toon_diffuse(cosine, instance.toon.x) / PI + specular;
}

fn toon_ambient(albedo: vec3f, n: vec3f, v: vec3f, pixel: vec2f, occlusion: f32) -> vec3f {
    var ao = 1.0;
    if opaque_pass && frame.screen_space.x > 0.0 { ao = mix(1.0, textureLoad(screen_ao, vec2i(pixel), 0).r, frame.screen_space.x); }
    let sky = textureSampleLevel(irradiance_map, light_sampler, vec3f(0, 1, 0), 0.0).rgb;
    let rim = smoothstep(0.68, 0.74, 1.0 - max(dot(n, v), 0.0));
    return albedo * sky * (ao * occlusion) + mix(vec3f(1), albedo, 0.35) * (rim * instance.toon.w);
}

// The clear coat and sheen lobes of layeredDirect and layeredEnvironment (surface_lighting.glsl). The browser draws the
// layers' factors without their maps; anisotropy, transmission and iridescence are not drawn.
fn max_channel(value: vec3f) -> f32 { return max(value.r, max(value.g, value.b)); }

fn ggx_distribution(nh: f32, alpha: f32) -> f32 {
    let a2 = alpha * alpha;
    let denominator = (1.0 - nh * nh) + nh * nh * a2;
    return a2 / (PI * denominator * denominator);
}

fn sheen_roughness() -> f32 { return clamp(instance.sheen.a, 0.07, 1.0); }
fn coat_roughness() -> f32 { return clamp(instance.coat.y, 0.045, 1.0); }

// The sheen's directional albedo toward the viewer, from the BRDF table's blue channel.
fn sheen_energy(n: vec3f, v: vec3f) -> f32 {
    if max_channel(instance.sheen.rgb) <= 0.0 { return 0.0; }
    return textureSampleLevel(brdf_lut, light_sampler, vec2f(max(dot(n, v), 0.0), sheen_roughness()), 0.0).b;
}

fn layered_direct(n: vec3f, coat_n: vec3f, v: vec3f, l: vec3f, albedo: vec3f, roughness: f32, metallic: f32, view_sheen: f32) -> vec3f {
    let nl = max(dot(n, l), 0.0);
    let nv = max(dot(n, v), 1e-4);
    let h = direction(v + l);
    let vh = max(dot(v, h), 0.0);
    var diffuse = vec3f(0);
    var specular = vec3f(0);
    if nl > 0.0 {
        let nh = max(dot(n, h), 0.0);
        let f0 = mix(vec3f(instance.coat.z), albedo, metallic);
        let f = f0 + (1.0 - f0) * pow(1.0 - vh, 5.0);
        let k = (roughness + 1.0) * (roughness + 1.0) / 8.0;
        let brdf = ggx_distribution(nh, roughness * roughness) * (nv / mix(nv, 1.0, k)) * (nl / mix(nl, 1.0, k)) / (4.0 * nv * nl + 1e-4);
        diffuse = (1.0 - f) * (1.0 - metallic) * albedo * nl / PI;
        specular = f * brdf * nl;
        let sheen = instance.sheen.rgb;
        if max_channel(sheen) > 0.0 {
            let alpha = sheen_roughness() * sheen_roughness();
            let charlie = (2.0 + 1.0 / alpha) * pow(max(1.0 - nh * nh, 0.0), 0.5 / alpha) / (2.0 * PI);
            let visibility = 1.0 / max(4.0 * (nv + nl - nv * nl), 1e-4);
            let energy = textureSampleLevel(brdf_lut, light_sampler, vec2f(nl, sheen_roughness()), 0.0).b;
            let base_scale = 1.0 - max_channel(sheen) * max(energy, view_sheen);
            diffuse *= base_scale;
            specular = specular * base_scale + sheen * (charlie * visibility * nl);
        }
    }
    let coat = instance.coat.x;
    if coat > 0.0 {
        let cl = max(dot(coat_n, l), 0.0);
        let ch = max(dot(coat_n, h), 0.0);
        let fc = coat * mix(0.04, 1.0, pow(1.0 - vh, 5.0));
        diffuse *= 1.0 - fc;
        specular *= (1.0 - fc) * (1.0 - fc);
        // Filament's Kelemen visibility for the isotropic top lobe.
        specular += fc * ggx_distribution(ch, coat_roughness() * coat_roughness()) * cl / max(4.0 * vh * vh, 1e-4);
    }
    return diffuse + specular;
}

fn layered_ambient(position: vec3f, base: Ambient, n: vec3f, coat_n: vec3f, v: vec3f, view_sheen: f32) -> vec3f {
    var ambient = base;
    let sheen = instance.sheen.rgb;
    if max_channel(sheen) > 0.0 {
        let energy = 1.0 - max_channel(sheen) * view_sheen;
        ambient.diffuse *= energy;
        ambient.specular = ambient.specular * energy
            + reflected_surroundings(position, reflect(-v, n), mix(0.55, 1.0, sheen_roughness())) * sheen * view_sheen;
    }
    let coat = instance.coat.x;
    if coat > 0.0 {
        let dfg = textureSampleLevel(brdf_lut, light_sampler, vec2f(max(dot(coat_n, v), 0.0), coat_roughness()), 0.0).rg;
        let coat_energy = coat * (dfg.x * 0.04 + dfg.y);
        ambient.diffuse *= 1.0 - coat_energy;
        ambient.specular = ambient.specular * (1.0 - coat_energy) * (1.0 - coat_energy)
            + reflected_surroundings(position, reflect(-v, coat_n), coat_roughness()) * coat_energy;
    }
    return ambient.diffuse + ambient.specular;
}

// Light arriving from direction l, per unit of radiance: toon, layered or plain, as the material's constants choose.
fn surface_light(n: vec3f, coat_n: vec3f, v: vec3f, l: vec3f, albedo: vec3f, roughness: f32, metallic: f32, view_sheen: f32) -> vec3f {
    if instance.toon.x >= 0.0 { return shade_toon(n, v, l, albedo, roughness, metallic); }
    if instance.coat.w > 0.0 { return layered_direct(n, coat_n, v, l, albedo, roughness, metallic, view_sheen); }
    return shade(n, v, l, albedo, roughness, metallic);
}

// Parallax relief (displacement_fragment.glsl without tessellation or depth writes): the UV the view ray meets the height
// field at, and the relief's self-shadow on the sun.
struct Relief {
    uv: vec2f,
    sun: f32,
};

fn height_at(uv: vec2f, dx: vec2f, dy: vec2f) -> f32 {
    var height = 1.0;
    //#engine
    height = textureSampleGrad(height_map, height_sampler, uv, dx, dy).r;
    //#end
    return height;
}

fn parallax(position: vec3f, normal: vec3f, uv: vec2f, dx: vec2f, dy: vec2f, dpdx_world: vec3f, dpdy_world: vec3f) -> Relief {
    var result = Relief(uv, 1.0);
    let settings = instance.relief;
    if settings.w == 0.0 { return result; }
    let n = direction(normal);
    // Convert world displacement to UV using the local UV Jacobian, which accounts for tiling, mirrored UVs and
    // non-uniform scale.
    let dual_x = cross(dpdy_world, n);
    let dual_y = cross(n, dpdx_world);
    let jacobian = dot(dpdx_world, dual_x);
    if abs(jacobian) < 1e-12 || abs(dx.x * dy.y - dx.y * dy.x) < 1e-12 { return result; }
    let grad_u = (dual_x * dx.x + dual_y * dy.x) / jacobian;
    let grad_v = (dual_x * dx.y + dual_y * dy.y) / jacobian;
    let view_delta = frame.eye_count.xyz - position;
    let distance_to_view = length(view_delta);
    var strength = 1.0 - smoothstep(25.0, 40.0, distance_to_view);
    if strength <= 0.0 { return result; }
    let view_ray = view_direction_from(position);
    let cosine = dot(n, view_ray);
    // Fade unreliable tangent rays out instead of displacing them an unbounded distance.
    strength *= smoothstep(0.025, 0.12, cosine);
    let scale = settings.x * strength;
    if scale <= 0.0 { return result; }
    let view_slope = vec2f(dot(grad_u, view_ray), dot(grad_v, view_ray)) / cosine * scale;
    let top = 1.0 - settings.y;
    let simple_depth = 1.0 - height_at(uv, dx, dy);
    let pom_weight = 1.0 - smoothstep(12.0, 25.0, distance_to_view);
    var hit = simple_depth;
    if pom_weight > 0.0 {
        let steps = i32(ceil(mix(32.0, 8.0, clamp(cosine, 0.0, 1.0))));
        let step_size = 1.0 / f32(steps);
        let start = uv + view_slope * top;
        var before = 1.0 - height_at(start, dx, dy);
        var depth = 0.0;
        for (var i = 1; i <= steps && before > 0.0; i++) {
            depth = f32(i) * step_size;
            let after = 1.0 - height_at(start - view_slope * depth, dx, dy) - depth;
            if after <= 0.0 || i == steps {
                depth -= step_size * (1.0 - clamp(before / max(before - after, 1e-6), 0.0, 1.0));
                break;
            }
            before = after;
        }
        hit = mix(simple_depth, depth, pom_weight);
        let sun = direction(-frame.sun_direction.xyz);
        let light_cosine = dot(n, sun);
        if light_cosine > 0.02 && depth > 0.02 {
            let sun_slope = vec2f(dot(grad_u, sun), dot(grad_v, sun)) * scale / light_cosine;
            let hit_uv = start - view_slope * depth;
            var blocker = 0.0;
            for (var i = 1; i <= 12; i++) {
                let rise = depth * f32(i) / 12.0;
                blocker = max(blocker, depth - rise - (1.0 - height_at(hit_uv + sun_slope * rise, dx, dy)) - 0.025);
            }
            result.sun = 1.0 - smoothstep(0.0, 0.12, blocker) * pom_weight * strength;
        }
    }
    result.uv = uv + view_slope * (top - hit);
    return result;
}

// The debug views the browser draws (debugSurface in surface_lighting.glsl). DebugViews.ForBrowser sends 0 for the others.
const DEBUG_UNLIT = 1;
const DEBUG_NORMALS = 4;
const DEBUG_ROUGHNESS = 5;
const DEBUG_METALLIC = 6;
const DEBUG_AMBIENT_OCCLUSION = 7;
const DEBUG_DEPTH = 8;
const DEBUG_LIGHTING_ONLY = 10;
const DEBUG_LIGHT_COMPLEXITY = 16;
const DEBUG_GROUND_MARKS = 17;
const DEBUG_MESH_LOD = 18;

fn debug_view() -> i32 { return i32(frame.sun_color.w); }

// Whether the picture shows values of the surfaces, without sky, effects or outlines.
fn shows_data() -> bool { return debug_view() != 0 && debug_view() != DEBUG_LIGHTING_ONLY; }

// The values are written for an sRGB target, so a value of 0.5 reads 128 in a screenshot.
fn debug_display(value: vec3f) -> vec4f {
    let v = clamp(value, vec3f(0), vec3f(1));
    return vec4f(select(v / 12.92, pow((v + 0.055) / 1.055, vec3f(2.4)), v > vec3f(0.04045)), 1);
}

// Blue, cyan, green, yellow, red from 0 to 1.
fn debug_ramp(value: f32) -> vec3f {
    let t = clamp(value, 0.0, 1.0) * 4.0;
    var color = mix(vec3f(0.10, 0.18, 0.75), vec3f(0.05, 0.70, 0.90), clamp(t, 0.0, 1.0));
    color = mix(color, vec3f(0.15, 0.75, 0.25), clamp(t - 1.0, 0.0, 1.0));
    color = mix(color, vec3f(0.98, 0.82, 0.12), clamp(t - 2.0, 0.0, 1.0));
    return mix(color, vec3f(0.90, 0.12, 0.10), clamp(t - 3.0, 0.0, 1.0));
}

fn debug_light_count(position: vec3f, channels: u32) -> i32 {
    var count = 0;
    for (var i = 0u; i < u32(frame.eye_count.w); i++) {
        let light = frame.lights[i];
        if (light.masks.x & channels) == 0u { continue; }
        if light.extra.x > 0.5 {
            let delta = position - light.position_range.xyz;
            let lit = light.extra.w > 0.5 || dot(delta, light.direction_scale.xyz) > 0.0;
            if lit && dot(delta, delta) < light.position_range.w * light.position_range.w { count++; }
            continue;
        }
        var l: vec3f;
        if light_attenuation(light, position, &l) > 0.0 { count++; }
    }
    return count;
}

fn debug_surface(position: vec3f, n: vec3f, albedo: vec3f, metallic: f32, roughness: f32, occlusion: f32, pixel: vec2f, channels: u32) -> vec4f {
    switch debug_view() {
        case DEBUG_UNLIT: { return vec4f(albedo, 1); }
        case DEBUG_NORMALS: { return debug_display(n * 0.5 + 0.5); }
        case DEBUG_ROUGHNESS: { return debug_display(vec3f(roughness)); }
        case DEBUG_METALLIC: { return debug_display(vec3f(metallic)); }
        case DEBUG_AMBIENT_OCCLUSION: {
            var ao = 1.0;
            if opaque_pass && frame.screen_space.x > 0.0 { ao = mix(1.0, textureLoad(screen_ao, vec2i(pixel), 0).r, frame.screen_space.x); }
            return debug_display(vec3f(ao * occlusion));
        }
        case DEBUG_GROUND_MARKS: { // Blue to red with the depth of a mark up to 15 cm, white on a raised rim.
            var height = 0.0;
            if takes_ground_marks {
                height = textureSampleLevel(ground_mark_map, cloud_noise_sampler, position.xz * frame.ground_marks.x, 0.0).r
                    * (1.0 - smoothstep(0.9 * frame.ground_marks.z, frame.ground_marks.z, distance(position.xz, frame.ground_camera.xy)));
            }
            let light = 0.35 + 0.65 * max(n.y, 0.0);
            if height < -0.001 { return debug_display(debug_ramp(-height / 0.15) * light); }
            return debug_display(mix(vec3f(0.16), vec3f(1), clamp(height / 0.04, 0.0, 1.0)) * light);
        }
        case DEBUG_DEPTH: { // Logarithmic from the near plane (black) to the far plane (white).
            let corner = frame.inverse_view_projection * vec4f(0, 0, 1, 1);
            let far = clip_view_depth(frame.view_projection * vec4f(corner.xyz / corner.w, 1));
            let depth = clip_view_depth(frame.view_projection * vec4f(position, 1));
            return debug_display(vec3f(log(max(depth / frame.view.z, 1.0)) / log(max(far / frame.view.z, 1.001))));
        }
        // Water and sprites have no levels; fragment_main handles the meshes that do.
        case DEBUG_MESH_LOD: { return debug_display(vec3f(0.3)); }
        default: {
            let count = debug_light_count(position, channels);
            if count == 0 { return debug_display(vec3f(0.08, 0.09, 0.12)); }
            return debug_display(debug_ramp(f32(count - 1) / 7.0));
        }
    }
}

// The light patterns water throws, as caustics.glsl computes them on desktop.
const WATER_IOR = 1.333;
const SMALL_WAVES = 6;

fn caustic_pattern(index: u32, p: vec2f, focus: f32) -> f32 {
    var entry = p;
    var hessian = vec3f(0); // xx, zz, xz
    for (var i = 0; i < 3; i++) {
        var slope = vec2f(0);
        hessian = vec3f(0);
        for (var j = 0; j < SMALL_WAVES; j++) {
            let wave = frame.underwater.waters[index].waves[j];
            let phase = dot(wave.xy, entry) + wave.w;
            slope += wave.xy * (wave.z * cos(phase));
            hessian -= vec3f(wave.xy * wave.xy, wave.x * wave.y) * (wave.z * sin(phase));
        }
        if i < 2 { entry = p + focus * slope; }
    }
    let area = (1.0 - focus * hessian.x) * (1.0 - focus * hessian.y) - focus * focus * hessian.z * hessian.z;
    return inverseSqrt(area * area + 0.04);
}

// xy = what the long waves bend a ray by per metre of depth, z = metres from the point up to the surface.
fn caustic_depth(index: u32, position: vec3f) -> vec3f {
    let center = frame.underwater.waters[index].center;
    let slope = frame.underwater.waters[index].slope;
    var level = center.y + dot(slope.xy, position.xz - center.xz);
    var bend = vec2f(0);
    for (var i = SMALL_WAVES; i < SMALL_WAVES + 2; i++) {
        let wave = frame.underwater.waters[index].waves[i];
        let phase = dot(wave.xy, position.xz) + wave.w;
        level += wave.z * sin(phase);
        bend += wave.xy * (wave.z * cos(phase));
    }
    return vec3f(bend * slope.w, level - position.y);
}

fn caustic_inside(index: u32, xz: vec2f) -> bool {
    let center = frame.underwater.waters[index].center;
    let axes = frame.underwater.waters[index].axes;
    if center.w == 0.0 { return true; }
    let offset = xz - center.xz;
    let unit = vec2f(dot(axes.xy, offset), dot(axes.zw, offset));
    return select(max(abs(unit.x), abs(unit.y)), dot(unit, unit), center.w == 2.0) <= 1.0;
}

// The factor on the sunlight that reaches a point under water. sun = towards the sun.
fn caustic_sunlight(position: vec3f, sun: vec3f) -> f32 {
    var light = 1.0;
    if sun.y <= 0.02 { return light; }
    let bent = sun.xz / WATER_IOR;
    let lean = bent / sqrt(max(1.0 - dot(bent, bent), 0.1));
    for (var i = 0u; i < u32(frame.underwater.count.x); i++) {
        let look = frame.underwater.waters[i].look;
        if look.x <= 0.0 { continue; }
        let swing = caustic_depth(i, position);
        let depth = swing.z;
        if depth <= 0.0 || depth > frame.underwater.waters[i].slope.z { continue; }
        let contrast = look.x * exp(-depth / look.y) * smoothstep(0.0, 0.12, depth);
        let entry = position.xz + lean * depth;
        if contrast < 0.003 || !caustic_inside(i, entry) { continue; }
        let pattern = caustic_pattern(i, entry + swing.xy * min(depth, 8.0), 1.4 * (1.0 - exp(-2.0 * depth)));
        light *= max(1.0 + contrast * (pattern - 1.0), 0.0);
    }
    return light;
}

// Diffuse light, before the albedo and the sun's colour, that water below the point mirrors up.
fn mirrored_caustics(position: vec3f, normal: vec3f, sun: vec3f) -> f32 {
    var light = 0.0;
    if sun.y <= 0.05 { return light; }
    let facing = dot(normal, vec3f(sun.x, -sun.y, sun.z));
    if facing <= 0.0 { return light; }
    for (var i = 0u; i < u32(frame.underwater.count.x); i++) {
        let look = frame.underwater.waters[i].look;
        if look.z <= 0.0 { continue; }
        let swing = caustic_depth(i, position);
        let height = -swing.z;
        let contrast = look.z * exp(-height / look.w);
        if height <= 0.0 || contrast < 0.003 { continue; }
        let source = position.xz + sun.xz * (height / sun.y);
        if !caustic_inside(i, source) { continue; }
        let pattern = caustic_pattern(i, source - swing.xy * min(height, 4.0), 1.4 * (1.0 - exp(-2.0 * height)));
        let fresnel = 0.10 + 0.90 * pow(1.0 - sun.y, 5.0);
        light += contrast * fresnel * facing * max(pattern - 0.45, 0.0) * smoothstep(0.0, 0.1, height)
            * sun_visibility(vec3f(source.x, position.y - height + 0.05, source.y)) / PI;
    }
    return light;
}

fn shade_surface(input: Varyings) -> vec4f {
    // Cookies pick their mip from these; derivatives need uniform control flow, so they come before the light loop.
    let dpdx_world = dpdx(input.position);
    let dpdy_world = dpdy(input.position);
    let uv_dx = dpdx(input.uv);
    let uv_dy = dpdy(input.uv);
    let relief = parallax(input.position, input.normal, input.uv, uv_dx, uv_dy, dpdx_world, dpdy_world);
    let uv = relief.uv;
    map_surface(input.position, input.normal, uv, uv_dx, uv_dy, dpdx_world, dpdy_world);
    var albedo = sample_surface(albedo_map, albedo_sampler) * instance.base_color * input.color;
    let mr = sample_surface(metallic_roughness_map, metallic_roughness_sampler).gb;
    // Occlusion is baked ambient shadowing, so it dims the environment only, as on desktop.
    var occlusion = mix(1.0, sample_surface(occlusion_map, occlusion_sampler).r, instance.emissive_occlusion.w);
    var emissive = sample_surface(emissive_map, emissive_sampler).rgb * instance.emissive_occlusion.rgb;
    // Layer textures sample with derivatives too.
    var layered = apply_layers(surface_graph(LayeredSurface(albedo.rgb, clamp(instance.surface.x * mr.y, 0.0, 1.0),
        clamp(instance.surface.y * mr.x, 0.045, 1.0)), input.color, uv, uv_dx, uv_dy), input.layer_uv);
    let geometric_normal = direction(input.normal);
    var n: vec3f;
    if CUSTOM_SURFACE {
        let custom = custom_shading(input.position, input.normal, input.tangent, uv, input.color);
        albedo = vec4f(custom.albedo, custom.alpha);
        occlusion = clamp(custom.occlusion, 0.0, 1.0);
        emissive = custom.emissive;
        layered = LayeredSurface(custom.albedo, clamp(custom.metallic, 0.0, 1.0), clamp(custom.roughness, 0.045, 1.0));
        n = custom_normal(custom, geometric_normal, input.tangent);
    } else {
        if instance.surface.z == -2.0 { return albedo; }
        n = mapped_normal(geometric_normal, input.tangent);
    }
    if albedo.a < instance.surface.z { discard; }

    let v = view_direction_from(input.position);
    let soaked = apply_decals(input.position, geometric_normal, bitcast<u32>(instance.layers.y), input.clip.xy,
        dpdx_world, dpdy_world, WeatheredSurface(n, layered.albedo, layered.metallic, max(layered.roughness, 0.045)));
    var weathered = weather_surface(input.position, geometric_normal, soaked);
    let marked = ground_mark_surface(input.position, dpdx_world, dpdy_world, geometric_normal, GroundMarked(weathered.n, weathered.albedo, occlusion));
    weathered.albedo = marked.albedo;
    occlusion = marked.occlusion;
    n = marked.n;
    if debug_view() == DEBUG_MESH_LOD && instance.relief.z >= 1.0 {
        return vec4f(debug_display(debug_ramp((instance.relief.z - 1.0) / 4.0)).rgb, albedo.a);
    }
    if shows_data() {
        let glow = select(vec3f(0), emissive, debug_view() == DEBUG_UNLIT);
        return vec4f(debug_surface(input.position, n, weathered.albedo + glow, weathered.metallic, weathered.roughness,
            occlusion, input.clip.xy, bitcast<u32>(instance.layers.w)).rgb, albedo.a);
    }
    if CUSTOM_UNLIT && debug_view() == 0 {
        let depth = clip_view_depth(frame.view_projection * vec4f(input.position, 1));
        return vec4f(apply_fog(weathered.albedo + emissive, input.clip.xy, depth), albedo.a);
    }
    let lighting_only = debug_view() == DEBUG_LIGHTING_ONLY;
    let color = select(weathered.albedo, vec3f(0.5), lighting_only);
    let roughness = weathered.roughness;
    let metallic = select(weathered.metallic, 0.0, lighting_only);
    let sun = direction(-frame.sun_direction.xyz);
    let toon = instance.toon;
    let coated = toon.x < 0.0 && instance.coat.w > 0.0;
    // Without a clear coat normal map the coat follows the geometry, as on desktop.
    let coat_n = geometric_normal;
    let view_sheen = sheen_energy(n, v);
    var result: vec3f;
    if toon.x >= 0.0 {
        result = toon_ambient(color, n, v, input.clip.xy, occlusion);
    } else {
        let ambient = ambient_light(input.position, color, metallic, roughness, n, v, input.clip.xy, select(0.04, instance.coat.z, coated));
        result = select(ambient.diffuse + ambient.specular, layered_ambient(input.position, ambient, n, coat_n, v, view_sheen), coated) * occlusion;
    }
    let sun_visibility = shadow(input.position, geometric_normal, sun) * relief.sun;
    // A toon surface takes the sun only where its shadow is lighter than the threshold.
    let sun_light = select(sun_visibility, step(toon.y, sun_visibility), toon.x >= 0.0);
    let channels = bitcast<u32>(instance.layers.w);
    result += sun_on(channels) * (sun_light * caustic_sunlight(input.position, sun)) * surface_light(n, coat_n, v, sun, color, roughness, metallic, view_sheen);
    result += sun_on(channels) * color * ((1.0 - metallic) * mirrored_caustics(input.position, n, sun));
    for (var i = 0u; i < u32(frame.eye_count.w); i++) {
        let light = frame.lights[i];
        if (light.masks.x & channels) == 0u { continue; }
        if light.extra.x > 0.5 {
            if !coated {
                result += rect_light(light, input.position, n, v, color, metallic, roughness, toon);
                continue;
            }
            // Quadrature across the emitter so that every layer sees the same directions (lightLayeredSurface).
            let area = 4.0 * length(cross(light.axis_a.xyz, light.axis_b.xyz));
            for (var corner = 0; corner < 4; corner++) {
                let offset = vec2f(select(-1.0, 1.0, (corner & 1) != 0), select(-1.0, 1.0, (corner & 2) != 0)) * 0.57735;
                let delta = light.position_range.xyz + light.axis_a.xyz * offset.x + light.axis_b.xyz * offset.y - input.position;
                let d2 = max(dot(delta, delta), 1e-4);
                let l = delta * inverseSqrt(d2);
                var emitting = dot(-l, light.direction_scale.xyz);
                emitting = select(max(emitting, 0.0), abs(emitting), light.extra.w > 0.5);
                let ratio = d2 / (light.position_range.w * light.position_range.w);
                let window = max(1.0 - ratio * ratio, 0.0);
                var tint = vec3f(1);
                if light.extra.y >= 0.0 {
                    tint = textureSampleLevel(light_images, light_sampler, vec2f(offset.x, -offset.y) * 0.5 + 0.5, i32(light.extra.y), 0.0).rgb;
                }
                result += tint * light.color_offset.rgb * (emitting * window * window * area / (4.0 * d2))
                    * layered_direct(n, coat_n, v, l, color, roughness, metallic, view_sheen);
            }
            continue;
        }
        var l: vec3f;
        let attenuation = light_attenuation(light, input.position, &l);
        if attenuation <= 0.0 { continue; }
        result += light.color_offset.rgb * attenuation * light_cookie(light, input.position, dpdx_world, dpdy_world) *
            surface_light(n, coat_n, v, l, color, roughness, metallic, view_sheen);
    }
    let view_depth = clip_view_depth(frame.view_projection * vec4f(input.position, 1));
    return vec4f(apply_fog(result + select(emissive, vec3f(0), lighting_only), input.clip.xy, view_depth), albedo.a);
}

@fragment fn fragment_main(input: Varyings) -> @location(0) vec4f { return shade_surface(input); }

// Weighted blended transparency (weighted_transparency.glsl): the sums weightedComposite in webgpu.js puts over the scene.
struct WeightedLayer {
    @location(0) color: vec4f,
    @location(1) weight: vec4f,
};
@fragment fn weighted_fragment(input: Varyings) -> WeightedLayer {
    let surface = shade_surface(input);
    let alpha = saturate(surface.a);
    let depth = abs(clip_view_depth(frame.view_projection * vec4f(input.position, 1)));
    var weight = alpha * clamp(1.0 / (1e-6 + pow(depth / 10.0, 3.0) + pow(depth / 200.0, 6.0)), 1e-3, 300.0);
    // Half floats end at 65504: a very bright surface counts less, so that the sum of a hundred of them does not overflow.
    let color = surface.rgb * alpha;
    weight = min(weight, 512.0 / max(max(color.r, max(color.g, color.b)), 1e-4));
    return WeightedLayer(vec4f(color * weight, alpha), vec4f(alpha * weight, 0, 0, alpha));
}

// The screen prepass (mesh_prepass.frag): the weathered roughness and the mapped normal of each opaque surface, which
// the reflection trace reads, over a depth of its own.
@fragment fn prepass_fragment(input: Varyings) -> @location(0) vec4f {
    let dpdx_world = dpdx(input.position);
    let dpdy_world = dpdy(input.position);
    let uv_dx = dpdx(input.uv);
    let uv_dy = dpdy(input.uv);
    let uv = parallax(input.position, input.normal, input.uv, uv_dx, uv_dy, dpdx_world, dpdy_world).uv;
    map_surface(input.position, input.normal, uv, uv_dx, uv_dy, dpdx_world, dpdy_world);
    var albedo = sample_surface(albedo_map, albedo_sampler) * instance.base_color * input.color;
    let mr = sample_surface(metallic_roughness_map, metallic_roughness_sampler).gb;
    var layered = apply_layers(surface_graph(LayeredSurface(albedo.rgb, clamp(instance.surface.x * mr.y, 0.0, 1.0),
        clamp(instance.surface.y * mr.x, 0.045, 1.0)), input.color, uv, uv_dx, uv_dy), input.layer_uv);
    let geometric_normal = direction(input.normal);
    var n: vec3f;
    if CUSTOM_SURFACE {
        let custom = custom_shading(input.position, input.normal, input.tangent, uv, input.color);
        albedo.a = custom.alpha;
        layered = LayeredSurface(custom.albedo, clamp(custom.metallic, 0.0, 1.0), clamp(custom.roughness, 0.045, 1.0));
        n = custom_normal(custom, geometric_normal, input.tangent);
    } else {
        n = mapped_normal(geometric_normal, input.tangent);
    }
    if albedo.a < instance.surface.z { discard; }
    let soaked = apply_decals(input.position, geometric_normal, bitcast<u32>(instance.layers.y), input.clip.xy,
        dpdx_world, dpdy_world, WeatheredSurface(n, layered.albedo, layered.metallic, max(layered.roughness, 0.045)));
    let weathered = weather_surface(input.position, geometric_normal, soaked);
    return vec4f(weathered.roughness, n * 0.5 + 0.5);
}

// The half-resolution cloud march and its temporal filter (cloud_march.glsl, cloud_temporal.frag), then the sky with the
// upsampled clouds, the sun and the lightning glow (sky.frag).
struct CloudHistory {
    previous_view_projection: mat4x4f,
    previous_camera: vec4f,         // xyz = position, w = history valid
    wind_delta_and_jitter: vec4f,   // xyz = drift since the previous frame, w = jitter frame
};
struct CloudTargets {
    @location(0) cloud: vec4f,
    @location(1) distance: f32,     // negative for foreground, zero for clear sky, positive for a cloud hit in metres
};
@group(1) @binding(50) var<uniform> cloud_history: CloudHistory;
@group(1) @binding(51) var cloud_scene_depth: texture_depth_2d;
@group(1) @binding(52) var current_cloud: texture_2d<f32>;
@group(1) @binding(53) var current_distance: texture_2d<f32>;
@group(1) @binding(54) var previous_cloud: texture_2d<f32>;
@group(1) @binding(55) var previous_distance: texture_2d<f32>;
@group(1) @binding(56) var cloud_linear: sampler;
@group(1) @binding(57) var cloud_nearest: sampler;

fn cloud_direction(uv: vec2f) -> vec3f {
    let far = frame.inverse_view_projection * vec4f(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, 1.0, 1.0);
    return normalize(far.xyz / far.w - frame.eye_count.xyz);
}

fn has_sky(pixel: vec2u) -> bool {
    return textureLoad(cloud_scene_depth, pixel, 0) >= 1.0;
}

@fragment fn cloud_march(input: PostVaryings) -> CloudTargets {
    let size = textureDimensions(cloud_scene_depth);
    let corner = vec2u(max(vec2i(input.uv * vec2f(size) - 0.5), vec2i(0)));
    let next = min(corner + 1u, size - 1u);
    // Keep a low-resolution sample whenever its footprint includes sky.
    if !has_sky(corner) && !has_sky(vec2u(next.x, corner.y)) && !has_sky(vec2u(corner.x, next.y)) && !has_sky(next) {
        return CloudTargets(CLEAR_CLOUD, -1.0);
    }
    let jitter = cloud_jitter(input.clip.xy, cloud_history.wind_delta_and_jitter.w);
    let clouds = march_clouds(frame.eye_count.xyz, cloud_direction(input.uv), jitter, 24);
    return CloudTargets(clouds.color, clouds.distance);
}

@fragment fn cloud_temporal(input: PostVaryings) -> @location(0) vec4f {
    let pixel = vec2i(input.clip.xy);
    let distance_now = textureLoad(current_distance, pixel, 0).r;
    let now = textureLoad(current_cloud, pixel, 0);
    // The filtered history read comes before any early return, which keeps it in uniform control flow.
    let direction = cloud_direction(input.uv);
    var world = frame.eye_count.xyz + direction * select(20000.0, distance_now, distance_now > 0.0);
    world += cloud_history.wind_delta_and_jitter.xyz;
    let clip = cloud_history.previous_view_projection * vec4f(world, 1.0);
    let old_ndc = clip.xy / clip.w;
    let old_uv = vec2f(0.5 + 0.5 * old_ndc.x, 0.5 - 0.5 * old_ndc.y);
    let old_distances = textureGather(0, previous_distance, cloud_nearest, old_uv);
    let old = textureSampleLevel(previous_cloud, cloud_linear, old_uv, 0.0);
    if cloud_history.previous_camera.w == 0.0 || distance_now < 0.0 { return now; }
    if clip.w <= 0.0 { return now; }
    if any(old_uv < vec2f(0)) || any(old_uv >= vec2f(1)) { return now; }

    let expected_distance = distance(world, cloud_history.previous_camera.xyz);
    if any(old_distances < vec4f(0.0)) { return now; } // Foreground in the previous footprint.
    if distance_now > 0.0 && any(abs(old_distances - expected_distance) > vec4f(max(500.0, expected_distance * 0.20))) {
        return now;
    }
    let difference = abs(old - now);
    let radiance = max(max(now.r, now.g), now.b);
    if difference.a > 0.38 || max(max(difference.r, difference.g), difference.b) > 0.16 + radiance * 0.4 { return now; }

    // A cross footprint clips stale lighting while avoiding taps through the foreground silhouette.
    let limit = vec2i(textureDimensions(current_cloud)) - 1;
    let offsets = array<vec2i, 4>(vec2i(-1, 0), vec2i(1, 0), vec2i(0, -1), vec2i(0, 1));
    var lo = now;
    var hi = now;
    for (var i = 0; i < 4; i++) {
        let p = clamp(pixel + offsets[i], vec2i(0), limit);
        if textureLoad(current_distance, p, 0).r < 0.0 { continue; }
        let sample_cloud = textureLoad(current_cloud, p, 0);
        lo = min(lo, sample_cloud);
        hi = max(hi, sample_cloud);
    }
    return mix(now, clamp(old, lo, hi), 0.85);
}

// The resolved half-resolution clouds at a full-resolution sky pixel. Low-resolution taps whose footprint was covered by
// foreground are ignored and the rest renormalized.
fn upsample_cloud(uv: vec2f) -> vec4f {
    let visible = step(vec4f(0.0), textureGather(0, current_distance, cloud_nearest, uv));
    let filtered = textureSampleLevel(current_cloud, cloud_linear, uv, 0.0);
    if all(visible == vec4f(1.0)) { return filtered; }
    let size = vec2i(textureDimensions(current_cloud));
    let texel = uv * vec2f(size) - 0.5;
    let f = fract(texel);
    let weight = visible * vec4f((1.0 - f.x) * f.y, f.x * f.y, f.x * (1.0 - f.y), (1.0 - f.x) * (1.0 - f.y));
    let sum = dot(weight, vec4f(1.0));
    if sum <= 0.0001 { return CLEAR_CLOUD; }
    let base = vec2i(floor(texel));
    let limit = size - 1;
    return (weight.x * textureLoad(current_cloud, clamp(base + vec2i(0, 1), vec2i(0), limit), 0) +
            weight.y * textureLoad(current_cloud, clamp(base + vec2i(1, 1), vec2i(0), limit), 0) +
            weight.z * textureLoad(current_cloud, clamp(base + vec2i(1, 0), vec2i(0), limit), 0) +
            weight.w * textureLoad(current_cloud, clamp(base, vec2i(0), limit), 0)) / sum;
}

@vertex fn sky_vertex(@builtin(vertex_index) index: u32) -> Screen {
    // One triangle that covers the screen, on the far plane, behind everything the opaque pass drew.
    let ndc = array<vec2f, 3>(vec2f(-1, -1), vec2f(3, -1), vec2f(-1, 3))[index];
    return Screen(vec4f(ndc, 1, 1), ndc);
}

@fragment fn sky_fragment(input: Screen) -> @location(0) vec4f {
    if shows_data() { return vec4f(0.012, 0.014, 0.018, 1); }
    let near = frame.inverse_view_projection * vec4f(input.ndc, 0, 1);
    let far = frame.inverse_view_projection * vec4f(input.ndc, 1, 1);
    let view_direction = direction(far.xyz / far.w - near.xyz / near.w);
    // A target view has no cloud history of its own (screen_space.w): it marches the clouds at every pixel.
    var clouds = upsample_cloud(input.clip.xy / frame.view.xy);
    if frame.screen_space.w > 0.0 { clouds = march_clouds(frame.eye_count.xyz, view_direction, cloud_jitter(input.clip.xy, 0.0), 16).color; }
    var color = sky_radiance(view_direction);
    let toward_sun = max(dot(view_direction, normalize(-frame.sun_direction.xyz)), 0.0);
    color += frame.sun_color.rgb * (pow(toward_sun, 3000.0) * 20.0 + pow(toward_sun, 60.0) * 0.08);
    if frame.cloud_shape.x > 0.0 && frame.cloud_shape.y > 0.0 && frame.cloud_shape.w > 0.0 {
        color = color * clouds.a + clouds.rgb;
        if frame.lightning.w > 0.0 {
            let flash_direction = normalize(frame.lightning.xyz + vec3f(0, 54, 0) - frame.eye_count.xyz);
            let glow = 0.13 + 1.5 * pow(max(dot(view_direction, flash_direction), 0.0), 7.0);
            color += vec3f(0.51, 0.67, 1.0) * (1.0 - clouds.a) * glow * frame.lightning.w;
        }
    }
    return vec4f(apply_fog(color, input.clip.xy, fog_slice_depth(frame.fog_grid.x)), 1);
}

// Rain, snow and splashes (precipitation.vert and precipitation.frag): camera-centred instanced quads, kept off
// sheltered ground by the occlusion map and faded where they meet the scene.
struct WeatherDraw {
    kind: vec4u, // x = rain, snow, splash ring or splash droplets
};
struct PrecipitationVaryings {
    @builtin(position) clip: vec4f,
    @location(0) uv: vec2f,
    @location(1) world_position: vec3f,
    @location(2) @interpolate(flat) effect: vec2f,
    @location(3) view_depth: f32,
};
@group(1) @binding(30) var<uniform> weather_draw: WeatherDraw;
@group(1) @binding(31) var scene_depth: texture_depth_2d;

fn weather_hash(value: u32) -> u32 {
    var x = value;
    x ^= x >> 16u;
    x *= 0x7feb352du;
    x ^= x >> 15u;
    x *= 0x846ca68bu;
    return x ^ (x >> 16u);
}

fn random01(x: u32) -> f32 { return f32(weather_hash(x) >> 8u) * (1.0 / 16777216.0); }

// GLSL's mod, which floors where WGSL's % truncates.
fn glsl_mod(x: vec2f, y: f32) -> vec2f { return x - y * floor(x / y); }
fn glsl_mod1(x: f32, y: f32) -> f32 { return x - y * floor(x / y); }

@vertex fn precipitation_vertex(@builtin(vertex_index) vertex: u32, @builtin(instance_index) instance: u32)
    -> PrecipitationVaryings {
    let corners = array<vec2f, 6>(vec2f(-1, -1), vec2f(1, -1), vec2f(1, 1), vec2f(-1, -1), vec2f(1, 1), vec2f(-1, 1));
    let kind = weather_draw.kind.x;
    let id = select(instance, instance / 4u, kind == 3u) * 11u + 13u;
    let random = vec3f(random01(id), random01(id + 1u), random01(id + 2u));
    let uv = corners[vertex];
    let time = frame.cloud_wind.z;
    let camera = frame.eye_count.xyz;
    let wind = frame.cloud_wind.xy;
    var center: vec3f;
    var world_position: vec3f;
    var effect = vec2f(1.0);

    if kind >= 2u {
        let clock = time * (1.05 + random.z * 0.8) + random.y * 19.0;
        let age = fract(clock);
        let cycle = u32(floor(clock)) * 541u;
        var sample_xz = vec2f(random01(id + cycle), random01(id + cycle + 1u)) * 37.0;
        sample_xz = camera.xz + glsl_mod(sample_xz - camera.xz + 18.5, 37.0) - 18.5;
        let map_uv = weather_coordinates(vec3f(sample_xz.x, camera.y, sample_xz.y)).xy;
        let depth = weather_depth_at(map_uv);
        let hit = frame.weather_volume.x - depth * frame.weather_volume.y;
        let progress = age / 0.29;
        center = vec3f(sample_xz.x, hit + 0.05, sample_xz.y);
        let radius = mix(0.035, 0.22, progress) * mix(0.5, 1.3, random.z);
        world_position = center + vec3f(uv.x, 0.0, uv.y) * radius;
        effect.x = select(0.0, max(1.0 - progress, 0.0), depth < 1.0);
        if kind == 3u {
            let angle = (f32(instance % 4u) + random.y) * 1.5708;
            let side = normalize(cross(camera - center, vec3f(0, 1, 0)) + vec3f(1e-5, 0, 0));
            let arc = 4.0 * progress * max(1.0 - progress, 0.0) * (0.10 + random.z * 0.13);
            world_position = center + vec3f(cos(angle) * radius, arc, sin(angle) * radius)
                + (side * uv.x + vec3f(0, uv.y, 0)) * 0.021;
        }
    } else {
        let snow = kind == 1u;
        let speed = select(mix(13.0, 24.0, random.z), mix(0.9, 2.3, random.z), snow);
        let altitude = camera.y + glsl_mod1(random.y * 24.0 - speed * time - camera.y + 12.0, 24.0) - 12.0;
        var drift = frame.weather_drift.xy * select(0.65, 0.72, snow);
        if snow { drift += 0.46 * vec2f(sin(time * 2.3 + random.x * 47.0), cos(time * 1.7 + random.z * 43.0)); }
        let offset = glsl_mod(random.xz * 44.0 + drift - camera.xz + 22.0, 44.0) - 22.0;
        center = vec3f(camera.x + offset.x, altitude, camera.z + offset.y);
        let sight = normalize(camera - center + vec3f(0, 0, 1e-5));
        let axis = select(normalize(vec3f(wind.x * 0.65, -speed, wind.y * 0.65)), vec3f(0, 1, 0), snow);
        let side = normalize(cross(sight, axis) + vec3f(1e-5, 0, 0));
        let up = select(axis, cross(side, sight), snow);
        let width = select(mix(0.008, 0.023, random.y), mix(0.019, 0.065, random.x), snow);
        let height = select(speed * mix(0.012, 0.027, random.x), width, snow);
        world_position = center + side * (uv.x * width) + up * (uv.y * height);
        let edge = max(max(abs(offset.x), abs(offset.y)) / 22.0, abs(altitude - camera.y) / 12.0);
        let distance_to_camera = distance(center, camera);
        effect.x = (1.0 - smoothstep(0.78, 1.0, edge)) * smoothstep(0.35, 1.25, distance_to_camera);
        effect.y = random.z;
    }

    // The draw has enough for the region where it rains or snows most; elsewhere the last ones stay away.
    if frame.weather_region_count.x > 0.0 {
        let amounts = weather_at(center).amounts;
        // Instances at full intensity (WeatherRendering.PrecipitationCounts).
        let capacity = array<f32, 4>(9500.0, 6500.0, 650.0, 2600.0);
        if f32(instance) >= ceil(select(amounts.x, amounts.y, kind == 1u) * capacity[kind]) { effect.x = 0.0; }
    }

    let clip = frame.view_projection * vec4f(world_position, 1.0);
    return PrecipitationVaryings(select(vec4f(0, 0, -1, 1), clip, effect.x > 0.0), uv, world_position, effect, clip_view_depth(clip));
}

@fragment fn precipitation_fragment(input: PrecipitationVaryings) -> @location(0) vec4f {
    if shows_data() { discard; }
    // A camera under water sees rain only through the surface, not in the water around it.
    if frame.underwater.count.y > 0.0 && caustic_inside(0u, input.world_position.xz) && caustic_depth(0u, input.world_position).z > 0.0 { discard; }
    let kind = weather_draw.kind.x;
    var alpha: f32;
    var color: vec3f;
    let radius = length(input.uv);
    if kind >= 2u {
        alpha = select((1.0 - smoothstep(0.16, 1.0, radius)) * 0.82,
            (1.0 - smoothstep(0.09, 0.26, abs(radius - 0.65))) * 0.58, kind == 2u);
        color = vec3f(0.66, 0.82, 1.0);
    } else {
        let exposed = weather_sky_exposure(input.world_position, vec3f(0, 1, 0));
        if exposed <= 0.0 { discard; }
        if kind == 0u {
            alpha = pow(max(1.0 - abs(input.uv.x), 0.0), 1.4) * max(1.0 - abs(input.uv.y), 0.0) * 0.65;
            color = vec3f(0.49, 0.68, 0.87) * mix(0.55, 1.2, input.effect.y);
        } else {
            alpha = (1.0 - smoothstep(0.23, 1.0, radius)) * 0.9;
            color = vec3f(0.8, 0.88, 1.0) * mix(0.6, 1.12, input.effect.y);
        }
        let depth = textureLoad(scene_depth, vec2u(input.clip.xy), 0);
        if depth < 1.0 {
            let pixel = input.clip.xy / frame.view.xy;
            let scene = frame.inverse_view_projection * vec4f(pixel.x * 2.0 - 1.0, 1.0 - pixel.y * 2.0, depth, 1.0);
            alpha *= clamp(length(scene.xyz / scene.w - input.world_position) / 0.24, 0.0, 1.0);
        }
        alpha *= exposed;
    }
    // Drops and splashes show the sky around them, so they are only as bright as that light. The colours above are
    // their look under the default daylight sky, whose mean luminance (0.3525) is the reference.
    let sky = dot(0.5 * (frame.zenith.rgb + frame.horizon.rgb), vec3f(0.2126, 0.7152, 0.0722));
    color *= sky / 0.3525;
    return vec4f(apply_fog(color, input.clip.xy, input.view_depth), alpha * input.effect.x);
}

// Particles (particle.vert, particle.frag and soft_particles.glsl): one camera-facing quad per ParticleInstance, faded
// where it nears the opaque scene and fogged as on desktop. The additive pipeline folds coverage into the colour.
struct ParticleAxes {
    right: vec4f,
    up: vec4f,
};
struct ParticleVaryings {
    @builtin(position) clip: vec4f,
    @location(0) uv: vec2f,
    @location(1) color: vec4f,
    @location(2) @interpolate(flat) softness: f32,
    @location(3) view_depth: f32,
};
@group(1) @binding(130) var<uniform> particle_axes: ParticleAxes;
@group(1) @binding(131) var particle_scene_depth: texture_depth_2d;
@group(2) @binding(132) var particle_sprite: texture_2d<f32>;
@group(2) @binding(133) var particle_sampler: sampler;
override particle_additive: bool = false;

@vertex fn particle_vertex(@builtin(vertex_index) vertex: u32, @location(0) position_size: vec4f, @location(1) color: vec4f,
    @location(2) rotation_softness: vec2f, @location(3) stretch: vec3f) -> ParticleVaryings {
    let corners = array<vec2f, 6>(vec2f(-0.5, -0.5), vec2f(0.5, -0.5), vec2f(0.5, 0.5),
        vec2f(-0.5, -0.5), vec2f(0.5, 0.5), vec2f(-0.5, 0.5));
    let corner = corners[vertex];
    let size = position_size.w;
    // A velocity-stretched streak as particle.vert draws it: its part square to the view, head at the particle.
    let to_eye = view_direction_from(position_size.xyz);
    let streak = stretch - to_eye * dot(stretch, to_eye);
    let len = length(streak);
    var world: vec3f;
    if len > 1e-6 {
        let along = streak / len;
        let side = cross(along, to_eye);
        world = position_size.xyz - along * (0.5 * len) + side * (corner.x * size) + along * (corner.y * (size + len));
    } else {
        let s = sin(rotation_softness.x);
        let c = cos(rotation_softness.x);
        let rotated = vec2f(corner.x * c - corner.y * s, corner.x * s + corner.y * c);
        world = position_size.xyz + (particle_axes.right.xyz * rotated.x + particle_axes.up.xyz * rotated.y) * size;
    }
    let clip = frame.view_projection * vec4f(world, 1.0);
    return ParticleVaryings(clip, vec2f(corner.x + 0.5, 0.5 - corner.y), color, rotation_softness.y, clip_view_depth(clip));
}

@fragment fn particle_fragment(input: ParticleVaryings) -> @location(0) vec4f {
    if shows_data() { discard; }
    let texel = textureSample(particle_sprite, particle_sampler, input.uv) * input.color;
    return soft_blended(texel, input.clip.xy, input.view_depth, input.softness);
}

// Fades a particle or trail texel where it nears the opaque scene and fogs it; the additive pipeline folds coverage into the colour.
fn soft_blended(color: vec4f, pixel_position: vec2f, view_depth: f32, softness: f32) -> vec4f {
    var texel = color;
    if softness > 0.0 {
        let depth = textureLoad(particle_scene_depth, vec2u(pixel_position), 0);
        if depth < 1.0 {
            // The view depth of the opaque surface behind the pixel, from its world position.
            let pixel = pixel_position / frame.view.xy;
            let scene = frame.inverse_view_projection * vec4f(pixel.x * 2.0 - 1.0, 1.0 - pixel.y * 2.0, depth, 1.0);
            let scene_depth = clip_view_depth(frame.view_projection * vec4f(scene.xyz / scene.w, 1.0));
            texel.a *= clamp((scene_depth - view_depth) / softness, 0.0, 1.0);
        }
    }
    let fog = sample_fog(pixel_position, view_depth);
    if particle_additive { return vec4f(texel.rgb * (texel.a * fog.a), texel.a); }
    return vec4f(texel.rgb * fog.a + fog.rgb, texel.a);
}

// Trail ribbons (trail.vert and trail.frag): one triangle strip of TrailVertex per trail, built on the CPU by TrailBatcher,
// textured with U across and V along, faded near the opaque scene and fogged like particles. The trail's softness arrives as
// its one instance.
struct TrailVaryings {
    @builtin(position) clip: vec4f,
    @location(0) uv: vec2f,
    @location(1) color: vec4f,
    @location(2) @interpolate(flat) softness: f32,
    @location(3) view_depth: f32,
};

@vertex fn trail_vertex(@location(0) position: vec3f, @location(1) color: vec4f, @location(2) uv: vec2f,
    @location(3) softness: f32) -> TrailVaryings {
    let clip = frame.view_projection * vec4f(position, 1.0);
    return TrailVaryings(clip, uv, color, softness, clip_view_depth(clip));
}

@fragment fn trail_fragment(input: TrailVaryings) -> @location(0) vec4f {
    if shows_data() { discard; }
    let texel = textureSample(particle_sprite, particle_sampler, input.uv) * input.color;
    return soft_blended(texel, input.clip.xy, input.view_depth, input.softness);
}

// Sprites (sprite.vert, sprite.frag and sprite_lit.frag): one quad per SpriteInstance, which SpriteBatcher packs. The lit
// entry point takes the sun, the local lights and the environment like a rough mesh surface.
struct SpriteInstance {
    @location(0) origin: vec4f, // xyz = corner at the start of both axes, w = normal map strength
    @location(1) axis_x: vec4f, // xyz = width, w = repetitions
    @location(2) axis_y: vec4f, // xyz = height, w = repetitions
    @location(3) uv: vec4f,     // left, bottom, right, top
    @location(4) uv_clamp: vec4f,
    @location(5) color: vec4f,
    @location(6) glow: vec4f,   // rgb = emission, w = SpriteBatcher.Code
};
// Where the instances of a draw are: the world for sprites, the map for tiles (SpriteSpace).
struct SpriteSpace {
    @location(7) x: vec4f,
    @location(8) y: vec4f,
    @location(9) z: vec4f,
    @location(10) origin: vec4f,
    @location(11) tint: vec4f,
    @location(12) normal_strength: vec4f, // x, and y = the code of the layer
};
struct SpriteVaryings {
    @builtin(position) clip: vec4f,
    @location(0) position: vec3f,
    @location(1) tile: vec2f,
    @location(2) @interpolate(flat) uv: vec4f,
    @location(3) @interpolate(flat) uv_clamp: vec4f,
    @location(4) @interpolate(flat) color: vec4f,
    @location(5) axis_x: vec3f, // the directions of the width and the height, which turn along a bent part
    @location(6) axis_y: vec3f,
    @location(7) @interpolate(flat) relief: vec3f, // x = normal map strength, yz = repetitions along the width and the height
    @location(8) view_depth: f32,
    @location(9) @interpolate(flat) glow: vec4f,
};
@group(1) @binding(134) var sprite_texture: texture_2d<f32>;
@group(1) @binding(135) var sprite_sampler: sampler;
@group(1) @binding(136) var sprite_normals: texture_2d<f32>;
@group(1) @binding(137) var sprite_normal_sampler: sampler;
@group(1) @binding(138) var sprite_emission: texture_2d<f32>;
@group(1) @binding(139) var sprite_emission_sampler: sampler;

@vertex fn sprite_vertex(@builtin(vertex_index) vertex: u32, sprite: SpriteInstance, space: SpriteSpace) -> SpriteVaryings {
    const corners = array<vec2f, 6>(vec2f(0, 0), vec2f(1, 0), vec2f(1, 1), vec2f(0, 0), vec2f(1, 1), vec2f(0, 1));
    let corner = corners[vertex];
    let to_world = mat4x4f(space.x, space.y, space.z, space.origin);
    let world = (to_world * vec4f(sprite.origin.xyz + sprite.axis_x.xyz * corner.x + sprite.axis_y.xyz * corner.y, 1.0)).xyz;
    let clip = frame.view_projection * vec4f(world, 1.0);
    return SpriteVaryings(clip, world, corner * vec2f(sprite.axis_x.w, sprite.axis_y.w), sprite.uv, sprite.uv_clamp, sprite.color * space.tint,
        (to_world * vec4f(sprite.axis_x.xyz, 0.0)).xyz, (to_world * vec4f(sprite.axis_y.xyz, 0.0)).xyz,
        vec3f(sprite.origin.w * space.normal_strength.x, sprite.axis_x.w, sprite.axis_y.w), clip_view_depth(clip),
        vec4f(sprite.glow.rgb, sprite.glow.w + space.normal_strength.y));
}

// The parts of the sprite rigs (sprite_skin.vert): per part five vectors, per bone the rows of its matrix.
@group(3) @binding(153) var<storage, read> sprite_skins: array<vec4f>;

@vertex fn sprite_skin_vertex(@location(0) position: vec2f, @location(1) uv: vec2f, @location(2) joints: vec4u, @location(3) weights: vec4f,
    @location(4) part: u32) -> SpriteVaryings {
    let placement = sprite_skins[part + 3];
    let axes = sprite_skins[part + 4];
    let bones = u32(placement.y);
    var rows = mat3x4f();
    for (var i = 0; i < 4; i++) {
        let bone = bones + joints[i] * 3;
        rows += weights[i] * mat3x4f(sprite_skins[bone], sprite_skins[bone + 1], sprite_skins[bone + 2]);
    }
    let world = vec4f(position, 0.0, 1.0) * rows;
    let clip = frame.view_projection * vec4f(world, 1.0);
    return SpriteVaryings(clip, world, uv, vec4f(0, 0, 1, 1), sprite_skins[part + 2], sprite_skins[part],
        vec4f(axes.xy, 0.0, 0.0) * rows, vec4f(axes.zw, 0.0, 0.0) * rows, vec3f(placement.x, 1.0, 1.0), clip_view_depth(clip), sprite_skins[part + 1]);
}

// The texture coordinate under the fragment. Interpolation may pass the last edge by a rounding error, which stays in the
// last repetition.
fn sprite_uv(input: SpriteVaryings) -> vec2f {
    let last = ceil(input.relief.yz) - 1.0;
    let local = input.tile - clamp(floor(input.tile), vec2f(0), last);
    return clamp(input.uv.xy + (input.uv.zw - input.uv.xy) * local, input.uv_clamp.xy, input.uv_clamp.zw);
}

fn sprite_code(input: SpriteVaryings) -> i32 { return i32(input.glow.w + 0.5); }

// The light of the sprite itself, whatever shines on it.
fn sprite_glow(input: SpriteVaryings, uv: vec2f, dx: vec2f, dy: vec2f) -> vec3f {
    return input.glow.rgb * textureSampleGrad(sprite_emission, sprite_emission_sampler, uv, dx, dy).rgb;
}

// The fogged colour. An additive sprite lies over the picture like light: its coverage goes into its colour, because its
// blend factors are one.
fn sprite_blended(input: SpriteVaryings, color: vec3f, alpha: f32) -> vec4f {
    let medium = sample_fog(input.clip.xy, input.view_depth);
    if sprite_code(input) >= 4096 { return vec4f(color * (alpha * medium.a), 0.0); }
    return vec4f(color * medium.a + medium.rgb, alpha);
}

@fragment fn sprite_fragment(input: SpriteVaryings) -> @location(0) vec4f {
    // The derivatives come from the unwrapped coordinate, which has no jump between repetitions.
    let span = input.uv.zw - input.uv.xy;
    let uv = sprite_uv(input);
    let uv_dx = dpdx(input.tile) * span;
    let uv_dy = dpdy(input.tile) * span;
    let texel = textureSampleGrad(sprite_texture, sprite_sampler, uv, uv_dx, uv_dy) * input.color;
    let glow = sprite_glow(input, uv, uv_dx, uv_dy);
    if texel.a <= 0.0 { discard; }
    if debug_view() != 0 {
        if debug_view() == DEBUG_LIGHTING_ONLY { return vec4f(vec3f(0.5), texel.a); }
        let face = direction(cross(input.axis_x, input.axis_y));
        let n = select(face, -face, dot(face, view_direction_from(input.position)) < 0.0);
        return vec4f(debug_surface(input.position, n, texel.rgb, 0.0, 1.0, 1.0, input.clip.xy, frame.light_masks.y).rgb, texel.a);
    }
    return sprite_blended(input, texel.rgb + glow, texel.a);
}

// The 2D lights on a lit sprite, packed by Light2DPacker: the functions of lights2d.glsl, light2d_shadow.vert and
// light2d_shadow.frag, where the comments on the method are.
struct Light2D {
    position_type: vec4f, // xy = world position, z = height, w = Light2DType
    color_blend: vec4f,   // rgb = colour, w = 1 adds the light over the sprite
    reach: vec4f,         // radius, inner radius, falloff, radius of the source
    cone: vec4f,          // xy = direction, z = cosine of the outer angle, w = of the inner one
    shadow: vec4f,        // first row or -1, distance of depth 1, distance of the nearest edge, strength
    outline: vec4f,       // first edge, edges, image layer, groups of sorting layers as bits
    cookie_u: vec4f,
    cookie_v: vec4f,
    cookie_rect: vec4f,
};
struct Lights2D {
    header: vec4u, // x = lights, y = 1 without the scene's lights, z and w = samples of a soft shadow: the search, then the penumbra
    lights: array<Light2D>,
};
struct Light2DSum {
    multiplied: vec3f, // lights the sprite's colour
    added: vec3f,      // lies over it
};
@group(2) @binding(150) var<storage, read> lights2d: Lights2D;
@group(2) @binding(151) var<storage, read> light2d_outlines: array<vec4f>;
@group(2) @binding(152) var light2d_shadows: texture_depth_2d;
const LIGHT2D_DIRECTIONS = 2048;
const LIGHT2D_ROWS = 256.0;
const TURN = 6.28318531;

struct Light2DShadowVaryings {
    @builtin(position) clip: vec4f,
    @location(0) @interpolate(flat) edge: vec4f,
    @location(1) @interpolate(flat) range: f32,
};

@vertex fn light2d_shadow_vertex(@builtin(vertex_index) vertex: u32, @location(0) edge: vec4f, @location(1) row: vec4f) -> Light2DShadowVaryings {
    const corners = array<vec2f, 6>(vec2f(0, 0), vec2f(1, 0), vec2f(1, 1), vec2f(0, 0), vec2f(1, 1), vec2f(0, 1));
    let corner = corners[vertex % 6];
    let angle = atan2(edge.y, edge.x);
    let turn = atan2(edge.x * edge.w - edge.y * edge.z, dot(edge.xy, edge.zw));
    let seam = select(select(2.0, -2.0, angle + turn * 0.5 > 0.0), 0.0, vertex < 6);
    return Light2DShadowVaryings(vec4f((angle + turn * corner.x) / (TURN * 0.5) + seam, 1.0 - (row.x + corner.y) / LIGHT2D_ROWS * 2.0, 0.5, 1.0), edge, row.y);
}

@fragment fn light2d_shadow_fragment(input: Light2DShadowVaryings) -> @builtin(frag_depth) f32 {
    let angle = (input.clip.x / f32(LIGHT2D_DIRECTIONS) - 0.5) * TURN;
    let along = input.edge.zw - input.edge.xy;
    let across = cos(angle) * along.y - sin(angle) * along.x;
    let ends = vec2f(length(input.edge.xy), length(input.edge.zw));
    var distance = min(ends.x, ends.y);
    if abs(across) >= 1e-9 { distance = (input.edge.x * along.y - input.edge.y * along.x) / across; }
    return clamp(clamp(distance, 0.0, max(ends.x, ends.y)) / input.range, 0.0, 1.0);
}

fn blocker_2d(row: i32, angle: f32, range: f32) -> f32 {
    let column = i32(floor((angle / TURN + 0.5) * f32(LIGHT2D_DIRECTIONS))) & (LIGHT2D_DIRECTIONS - 1);
    return textureLoad(light2d_shadows, vec2i(column, row), 0) * range;
}

fn source_offset_2d(near: f32, angle: f32, far: f32) -> f32 {
    return near * sin(angle) * far / max(far - near * cos(angle), 1e-5);
}

fn spacing_2d(u: f32) -> f32 { return u * mix(abs(u), 1.0, 0.25); }

fn light2d_visibility(light: Light2D, row: i32, to_point: vec2f, pixel: vec2f) -> f32 {
    let far = length(to_point);
    let range = light.shadow.y;
    if far <= light.shadow.z { return 1.0; }
    let middle = atan2(to_point.y, to_point.x);
    let texel = TURN / f32(LIGHT2D_DIRECTIONS);
    let limit = far - max(far * 0.0004, 1e-5);
    let source = light.reach.w;

    let reach = max(asin(min(source / max(light.shadow.z, 1e-4), 0.95)), 2.0 * texel);
    var nearest = far;
    let search = i32(lights2d.header.z);
    for (var i = 0; i < search; i++) {
        let u = (f32(i) + 0.5) / f32(search) * 2.0 - 1.0;
        let angle = reach * u * abs(u);
        let distance = blocker_2d(row, middle + angle, range);
        if distance < limit && abs(source_offset_2d(distance, angle, far)) <= source + 2.0 * texel * distance * far / (far - distance) {
            nearest = min(nearest, distance);
        }
    }
    if nearest >= limit { return 1.0; }

    if source < 1.5 * texel * nearest * far / (far - nearest) {
        let column = (middle / TURN + 0.5) * f32(LIGHT2D_DIRECTIONS);
        let left = blocker_2d(row, middle - 0.5 * texel, range);
        let right = blocker_2d(row, middle + 0.5 * texel, range);
        let here = 1.0 / mix(1.0 / max(left, 1e-5), 1.0 / max(right, 1e-5), fract(column - 0.5));
        let covered = select(limit, far * (1.0 + 8.0 * texel), here < limit);
        var dark = 0.0;
        for (var i = -2; i <= 2; i++) {
            let at = floor(column) + f32(i);
            let weight = clamp(min(at + 1.0, column + 1.5) - max(at, column - 1.5), 0.0, 1.0);
            if blocker_2d(row, ((at + 0.5) / f32(LIGHT2D_DIRECTIONS) - 0.5) * TURN, range) < covered { dark += weight; }
        }
        return 1.0 - dark / 3.0;
    }

    var bend = min(source * (far - nearest) / (nearest * far), 1.0);
    bend = min(source * (far - nearest * sqrt(1.0 - bend * bend)) / (nearest * far), 1.0);
    let window = asin(bend) + texel;
    let jitter = fract(52.9829189 * fract(dot(floor(pixel), vec2f(0.06711056, 0.00583715)))) - 0.5;
    var hidden = 0.0;
    var start = -window;
    let samples = i32(lights2d.header.w);
    for (var i = 0; i < samples; i++) {
        let end = spacing_2d((f32(i) + 1.0) / f32(samples) * 2.0 - 1.0) * window;
        let distance = blocker_2d(row, middle + mix(start, end, 0.5 + jitter * 0.9), range);
        if distance < limit {
            hidden += max(min(source_offset_2d(distance, end, far), source) - max(source_offset_2d(distance, start, far), -source), 0.0);
        }
        start = end;
    }
    return 1.0 - clamp(hidden / (2.0 * source), 0.0, 1.0);
}

fn outline_distance_2d(first: i32, count: i32, at: vec2f) -> f32 {
    var nearest = 1e20;
    var inside = false;
    for (var i = 0; i < count; i++) {
        let edge = light2d_outlines[first + i];
        let along = edge.zw - edge.xy;
        let to = at - edge.xy;
        let off = to - along * clamp(dot(to, along) / max(dot(along, along), 1e-12), 0.0, 1.0);
        nearest = min(nearest, dot(off, off));
        if (edge.y > at.y) != (edge.w > at.y) && at.x < along.x * to.y / along.y + edge.x { inside = !inside; }
    }
    return select(sqrt(nearest), 0.0, inside);
}

fn lights_2d(at: vec2f, normal: vec3f, code: i32, pixel: vec2f) -> Light2DSum {
    var sum = Light2DSum(vec3f(0), vec3f(0));
    let layers = 1u << u32(code & 31);
    let shadow_row = (code >> 5u) - 1;
    for (var i = 0u; i < lights2d.header.x; i++) {
        let light = lights2d.lights[i];
        if (u32(light.outline.w) & layers) == 0u { continue; }
        let kind = i32(light.position_type.w);
        let to_point = at - light.position_type.xy;
        var color = light.color_blend.rgb;
        if kind != 2 {
            let away = length(to_point);
            var strength = 1.0;
            if kind == 3 {
                strength = 1.0 - outline_distance_2d(i32(light.outline.x), i32(light.outline.y), at) / light.reach.x;
            } else if kind == 4 {
                let uv = vec2f(dot(light.cookie_u.xyz, vec3f(to_point, 1.0)), dot(light.cookie_v.xyz, vec3f(to_point, 1.0)));
                if any(uv < vec2f(0)) || any(uv > vec2f(1)) || light.outline.z < 0.0 { continue; }
                let image = textureSampleLevel(light_images, light_sampler, mix(light.cookie_rect.xy, light.cookie_rect.zw, uv), i32(light.outline.z), 0.0);
                color *= image.rgb * image.a;
            } else {
                strength = min((light.reach.x - away) / max(light.reach.x - light.reach.y, 1e-4), 1.0);
                if kind == 1 && away > 1e-5 { strength *= smoothstep(light.cone.z, light.cone.w, dot(to_point / away, light.cone.xy)); }
            }
            if strength <= 0.0 { continue; }
            if kind != 4 { color *= pow(strength, light.reach.z); }
            if light.shadow.x >= 0.0 && shadow_row >= 0 {
                color *= 1.0 - light.shadow.w * (1.0 - light2d_visibility(light, i32(light.shadow.x) + shadow_row, to_point, pixel));
            }
            let to = normalize(vec3f(-to_point, max(light.position_type.z, 1e-3)));
            if light.color_blend.w < 0.5 { color *= max(dot(normal, to) + 1.0 - to.z, 0.0); }
        }
        if light.color_blend.w < 0.5 { sum.multiplied += color; } else { sum.added += color; }
    }
    return sum;
}

@fragment fn sprite_lit_fragment(input: SpriteVaryings) -> @location(0) vec4f {
    let dpdx_world = dpdx(input.position);
    let dpdy_world = dpdy(input.position);
    let span = input.uv.zw - input.uv.xy;
    let uv = sprite_uv(input);
    let uv_dx = dpdx(input.tile) * span;
    let uv_dy = dpdy(input.tile) * span;
    var texel = textureSampleGrad(sprite_texture, sprite_sampler, uv, uv_dx, uv_dy) * input.color;
    let glow = sprite_glow(input, uv, uv_dx, uv_dy);
    let slope = (textureSampleGrad(sprite_normals, sprite_normal_sampler, uv, uv_dx, uv_dy).xy * 2.0 - 1.0) * input.relief.x;
    if texel.a <= 0.0 { discard; }
    let t = direction(input.axis_x);
    let b = direction(input.axis_y);
    let v = view_direction_from(input.position);
    // Both faces show, so the normal turns to whoever looks.
    var face = direction(cross(t, b));
    face = select(face, -face, dot(face, v) < 0.0);
    let n = direction(t * slope.x + b * slope.y + face * sqrt(max(1.0 - dot(slope, slope), 0.01)));
    if shows_data() { return vec4f(debug_surface(input.position, n, texel.rgb, 0.0, 1.0, 1.0, input.clip.xy, frame.light_masks.y).rgb, texel.a); }
    if debug_view() == DEBUG_LIGHTING_ONLY { texel = vec4f(vec3f(0.5), texel.a); }
    let lights = lights_2d(input.position.xy, vec3f(n.xy, abs(n.z)), sprite_code(input) & 4095, input.clip.xy);
    var result = texel.rgb * lights.multiplied + lights.added;
    if debug_view() == 0 { result += glow; }
    // The scene's lights, unless the scene leaves its sprites to the 2D ones.
    if lights2d.header.y == 0u {
        let sun = direction(-frame.sun_direction.xyz);
        result += environment(input.position, texel.rgb, 0.0, 1.0, n, v, input.clip.xy);
        result += sun_on(frame.light_masks.y) * shadow(input.position, face, sun) * shade(n, v, sun, texel.rgb, 1.0, 0.0);
        for (var i = 0u; i < u32(frame.eye_count.w); i++) {
            let light = frame.lights[i];
            if (light.masks.x & frame.light_masks.y) == 0u { continue; }
            if light.extra.x > 0.5 {
                result += rect_light(light, input.position, n, v, texel.rgb, 0.0, 1.0, vec4f(-1));
                continue;
            }
            var l: vec3f;
            let attenuation = light_attenuation(light, input.position, &l);
            if attenuation <= 0.0 { continue; }
            result += light.color_offset.rgb * attenuation * light_cookie(light, input.position, dpdx_world, dpdy_world)
                * shade(n, v, l, texel.rgb, 1.0, 0.0);
        }
    }
    return sprite_blended(input, result, texel.a);
}

// Water (water.glsl, water_vertex.glsl, water_fragment.glsl and water_ripple.comp): flowing and still surfaces with the
// ripple grid, rain rings, refraction through Beer-Lambert absorption, screen-space and sky reflections, sun and local
// highlights, the shore blend, and the analytic ocean waves inside a shape or out to the horizon.
const RIPPLE_SIZE = 128;
const GRAVITY = 9.81;
const CHOPPINESS = 0.9;

// WaterUniforms.cs, the push constants of water.glsl plus the scene's screen-space reflection settings.
struct Water {
    origin_time: vec4f, // xy = ocean grid centre, z = elevation, w = time
    ripple_grid: vec4f, // xy = world origin, z = reciprocal spacing, w = 0 open ocean, 1 flowing or still, 2 ocean in a shape
    absorption: vec4f,  // rgb = extinction, w = normal tiling
    deep_color: vec4f,  // rgb = deep colour, w = flow distance
    flow: vec4f,        // xy = phase offsets, z = weight of the second layer, w = WaterPreset
    shore: vec4f,       // x = shore blend depth, y = screen reflections, z = rain rings, w = roughness
    medium: vec4f,      // rgb = extinction in the view under water, w = daylight lost with depth as a share of it
    view: vec4f,        // x = the camera is 0 outside, 1 at the surface, 2 under it; y = god rays, z = distortion, w = particles
};
struct OceanWaves {
    waves: array<vec4f, 8>,
    cartoon: array<vec4f, 3>,
};
struct WaterVaryings {
    @builtin(position) clip: vec4f,
    @location(0) world_position: vec3f,
    @location(1) rest_position: vec2f,
    @location(2) river_normal: vec3f,
    @location(3) tex_coord: vec2f,
    @location(4) river_position: vec3f,
};
@group(1) @binding(40) var<uniform> water: Water;
@group(1) @binding(41) var<storage, read> ripple: array<vec2f>;
@group(1) @binding(42) var flow_map: texture_2d<f32>;
@group(1) @binding(43) var water_normal_map: texture_2d<f32>;
@group(1) @binding(44) var water_sampler: sampler;
@group(1) @binding(45) var opaque_color: texture_2d<f32>;
@group(1) @binding(46) var opaque_depth: texture_depth_2d;
@group(1) @binding(47) var opaque_sampler: sampler;
@group(1) @binding(48) var<uniform> ocean: OceanWaves;

fn ripple_height(position: vec2f) -> f32 {
    let grid = (position - water.ripple_grid.xy) * water.ripple_grid.z;
    if any(grid < vec2f(0)) || any(grid >= vec2f(f32(RIPPLE_SIZE - 1))) { return 0.0; }
    let cell = vec2i(grid);
    let i = cell.y * RIPPLE_SIZE + cell.x;
    let f = fract(grid);
    return mix(mix(ripple[i].x, ripple[i + 1].x, f.x), mix(ripple[i + RIPPLE_SIZE].x, ripple[i + RIPPLE_SIZE + 1].x, f.x), f.y);
}

fn wave_phase(wave: vec4f, position: vec2f) -> f32 {
    return dot(wave.xy, position) - sqrt(GRAVITY * length(wave.xy)) * water.origin_time.w + wave.w;
}

fn toon_phase(wave: vec4f, position: vec2f) -> f32 {
    return dot(wave.xy, position) - wave.w * water.origin_time.w;
}

// Adds the ocean waves at rest position xz. Shaped water moves only vertically so it keeps its outline.
fn add_ocean_waves(p: vec3f, xz: vec2f, lateral: bool) -> vec3f {
    var result = p;
    if water.flow.w == 2.0 {
        for (var i = 0; i < 3; i++) {
            let wave = ocean.cartoon[i];
            result.y += wave.z * sin(toon_phase(wave, xz));
        }
    } else {
        for (var i = 0; i < 8; i++) {
            let wave = ocean.waves[i];
            let phase = wave_phase(wave, xz);
            if lateral {
                let sway = CHOPPINESS * wave.z * cos(phase) * normalize(wave.xy);
                result += vec3f(sway.x, 0, sway.y);
            }
            result.y += wave.z * sin(phase);
        }
    }
    return result;
}

@vertex fn water_vertex(input: VertexData) -> WaterVaryings {
    var world = input.position;
    var rest = input.position.xz + water.origin_time.xy;
    if water.ripple_grid.w == 0.0 {
        world = add_ocean_waves(vec3f(rest.x, water.origin_time.z, rest.y), rest, true);
    } else {
        // Shaped surfaces are stored with the level taken out, so a script can raise the water for free.
        world.y += water.origin_time.z;
        if water.ripple_grid.w == 2.0 {
            rest = input.position.xz;
            world = add_ocean_waves(world, rest, false);
        }
    }
    world.y += ripple_height(world.xz);
    return WaterVaryings(frame.view_projection * vec4f(world, 1), world, rest, input.normal, input.uv, input.position);
}

fn river_surface_normal(input: WaterVaryings) -> vec3f {
    let dpdx_p = dpdx(input.river_position);
    let dpdy_p = dpdy(input.river_position);
    let face = cross(dpdx_p, dpdy_p);
    let duvdx = dpdx(input.tex_coord);
    let duvdy = dpdy(input.tex_coord);
    let velocity = (textureSample(flow_map, water_sampler, input.tex_coord).rg * 2.0 - 1.0) * water.deep_color.w;
    let detail_uv = input.tex_coord * water.absorption.w;
    let a = textureSample(water_normal_map, water_sampler, detail_uv - velocity * water.flow.x).xyz * 2.0 - 1.0;
    let b = textureSample(water_normal_map, water_sampler, detail_uv - velocity * water.flow.y + vec2f(0.37, 0.19)).xyz * 2.0 - 1.0;
    let n = select(normalize(select(face, -face, face.y < 0.0)), normalize(input.river_normal),
        dot(input.river_normal, input.river_normal) > 1e-6);
    let det = duvdx.x * duvdy.y - duvdx.y * duvdy.x;
    if abs(det) < 1e-12 { return n; }
    var tangent = (dpdx_p * duvdy.y - dpdy_p * duvdx.y) * sign(det);
    let bitangent = (dpdx_p * duvdy.x - dpdy_p * duvdx.x) * sign(det);
    tangent = normalize(tangent - n * dot(n, tangent));
    let b2 = normalize(cross(n, tangent)) * sign(dot(cross(n, tangent), bitangent));
    let detail = mix(a, b, water.flow.z);
    return normalize(mat3x3f(tangent, b2, n) * detail);
}

struct OceanSurface {
    normal: vec3f,
    foam: f32,
    crest: f32,
};

fn ocean_surface_normal(rest: vec2f) -> OceanSurface {
    var tangent_x = vec3f(1, 0, 0);
    var tangent_z = vec3f(0, 0, 1);
    var crest = 0.0;
    for (var i = 0; i < 8; i++) {
        let wave = ocean.waves[i];
        let phase = wave_phase(wave, rest);
        let height = wave.z * sin(phase);
        let lateral = -CHOPPINESS * height * normalize(wave.xy);
        let derivative = vec3f(lateral.x, wave.z * cos(phase), lateral.y);
        tangent_x += derivative * wave.x;
        tangent_z += derivative * wave.y;
        crest += height;
    }
    let jacobian = tangent_x.x * tangent_z.z - tangent_x.z * tangent_z.x;
    return OceanSurface(normalize(cross(tangent_z, tangent_x)), 1.0 - smoothstep(0.24, 0.60, jacobian), crest);
}

fn toon_normal(rest: vec2f) -> vec3f {
    var slope = vec2f(0);
    for (var i = 0; i < 3; i++) {
        let wave = ocean.cartoon[i];
        slope += wave.xy * wave.z * cos(toon_phase(wave, rest));
    }
    return normalize(vec3f(-slope.x, 1, -slope.y));
}

// WebGPU NDC has Y up while texture rows start at the top.
fn screen_to_world(uv: vec2f, depth: f32) -> vec3f {
    let hit = frame.inverse_view_projection * vec4f(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, depth, 1);
    return hit.xyz / hit.w;
}

fn world_to_screen(p: vec3f) -> vec3f {
    let clip = frame.view_projection * vec4f(p, 1);
    return vec3f(0.5 + 0.5 * clip.x / clip.w, 0.5 - 0.5 * clip.y / clip.w, clip.z / clip.w);
}

fn opaque_depth_at(uv: vec2f) -> f32 {
    let size = textureDimensions(opaque_depth);
    return textureLoad(opaque_depth, min(vec2u(clamp(uv, vec2f(0), vec2f(1)) * vec2f(size)), size - 1u), 0);
}

fn thickness_at(position: vec3f, uv: vec2f, ray: vec3f, depth: f32) -> f32 {
    if depth >= 1.0 { return 80.0; }
    return clamp(dot(screen_to_world(uv, depth) - position, ray), 0.0, 80.0);
}

fn rain_hash(cell: vec2f) -> vec3f {
    var n = fract(vec3f(cell.xyx) * vec3f(0.1031, 0.1030, 0.0973));
    n += dot(n, n.yxz + 33.33);
    return fract((n.xxy + n.yzz) * n.zyx);
}

// Height slope of the rings raindrops leave on calm water: one drop per cell of a jittered grid, each ring widening and
// fading over its life, so rings overlap without a visible grid.
fn rain_ring_slope(position: vec2f, seconds: f32) -> vec2f {
    let spacing = 0.46;
    let grid = position / spacing;
    let base_cell = floor(grid - 0.5);
    var slope = vec2f(0);
    for (var z = 0; z < 2; z++) {
        for (var x = 0; x < 2; x++) {
            let cell = base_cell + vec2f(f32(x), f32(z));
            let seed = rain_hash(cell + 17.0);
            let age = fract(seconds * (1.29 + 0.64 * seed.x) + 7.3 * seed.z);
            let delta = (grid - cell - mix(vec2f(0.22), vec2f(0.78), seed.xy)) * spacing;
            let radius = length(delta);
            let wave = radius - age * (0.18 + 0.043 * seed.y);
            let window = 1.0 - smoothstep(0.005, 0.041, abs(wave));
            let life = smoothstep(0.0, 0.13, age) * (1.0 - smoothstep(0.35, 0.97, age));
            slope += delta / max(0.006, radius) * (cos(wave * 225.0) * window * life);
        }
    }
    return slope * 0.21;
}

fn water_specular(n: vec3f, v: vec3f, l: vec3f, roughness: f32) -> f32 {
    let nv = max(dot(n, v), 0.0);
    let nl = max(dot(n, l), 0.0);
    if nv == 0.0 || nl == 0.0 { return 0.0; }
    let h = normalize(v + l);
    let nh = max(dot(n, h), 0.0);
    let a2 = pow(roughness, 4.0);
    let d = nh * nh * (a2 - 1.0) + 1.0;
    let distribution = a2 / (PI * d * d);
    let visibility = 0.5 / (nl * sqrt(nv * nv * (1.0 - a2) + a2) + nv * sqrt(nl * nl * (1.0 - a2) + a2));
    let fresnel = 0.0204 + 0.9796 * pow(1.0 - clamp(dot(v, h), 0.0, 1.0), 5.0);
    return distribution * visibility * fresnel * nl;
}

// Highlights of the point lights on the water (waterPointHighlights). Spots and area lights are left out as on desktop.
fn water_point_highlights(position: vec3f, normal: vec3f, view: vec3f, roughness: f32, stylized: bool,
    dpdx_world: vec3f, dpdy_world: vec3f) -> vec3f {
    var color = vec3f(0);
    for (var i = 0u; i < u32(frame.eye_count.w); i++) {
        let light = frame.lights[i];
        if (light.masks.x & frame.light_masks.y) == 0u || light.extra.x != 0.0 || light.direction_scale.w != 0.0 { continue; }
        var l: vec3f;
        let attenuation = light_attenuation(light, position, &l);
        if attenuation <= 0.0 || dot(normal, l) <= 0.0 { continue; }
        let highlight = select(water_specular(normal, view, l, roughness),
            0.35 * step(0.97, dot(normal, normalize(l + view))), stylized);
        color += light.color_offset.rgb * attenuation * light_cookie(light, position, dpdx_world, dpdy_world) * highlight;
    }
    return color;
}

// The material SSR pass traced this surface flat from the screen prepass and holds its reflection premultiplied by the
// confidence. Ripples bend that image: they turn the reflected ray from flat to rippled, which moves the mirrored point as
// if it lay as far beyond the surface as the eye is in front of it. The bent read stays on pixels under the water
// (screenSpaceReflection in water_fragment.glsl).
fn reflection_at(uv: vec2f) -> vec4f {
    let size = vec2f(textureDimensions(screen_reflection));
    return textureLoad(screen_reflection, vec2i(min(uv * size, size - 1.0)), 0);
}

fn water_screen_reflection(uv: vec2f, flat_normal: vec3f, normal: vec3f, view: vec3f, position: vec3f) -> vec4f {
    let still = reflection_at(uv);
    var rippled = reflect(-view, normal);
    rippled = normalize(vec3f(rippled.x, max(rippled.y, 0.02), rippled.z));
    let image = rippled - 2.0 * dot(rippled, flat_normal) * flat_normal;
    let reach = length(frame.eye_count.xyz - position);
    let clip = frame.view_projection * vec4f(position + image * reach, 1.0);
    if clip.w <= 1e-4 { return still; }
    let bent_uv = clamp(vec2f(0.5 + 0.5 * clip.x / clip.w, 0.5 - 0.5 * clip.y / clip.w), vec2f(0), vec2f(1));
    let depth = opaque_depth_at(bent_uv);
    if depth >= 1.0 || dot(screen_to_world(bent_uv, depth) - position, flat_normal) > 0.0 { return still; }
    return reflection_at(bent_uv);
}

// Still and flowing water with screen reflections joins the screen prepass as a flat surface, so the material SSR pass
// traces it like any opaque surface (water_prepass.frag).
@fragment fn water_prepass(input: WaterVaryings) -> @location(0) vec4f {
    let n = select(vec3f(0, 1, 0), input.river_normal, dot(input.river_normal, input.river_normal) > 1e-6);
    return vec4f(water.shore.w, normalize(n) * 0.5 + 0.5);
}

fn toon_water(position: vec3f, uv: vec2f, depth: f32, normal: vec3f, view: vec3f, light: vec3f) -> vec3f {
    var gap = 80.0;
    if depth < 1.0 { gap = max(position.y - screen_to_world(uv, depth).y, 0.0); }
    var color = water.deep_color.rgb * vec3f(0.55, 0.83, 1.35);
    if gap < 2.2 { color = water.deep_color.rgb * vec3f(1.8, 1.6, 1.85); }
    if gap < 0.85 { color = mix(water.deep_color.rgb, vec3f(0.055, 0.57, 0.53), 0.72); }
    if gap < 0.30 { color = vec3f(0.17, 0.67, 0.57); }
    let shine = dot(normal, normalize(light + view));
    color += vec3f(0.75, 0.90, 0.95) * (step(0.973, shine) * 0.11 + step(0.991, shine) * 0.48) * step(0.0, light.y);
    let wobble = 0.04 * sin(dot(position.xz, vec2f(2.3, 1.7)) - water.origin_time.w * 2.8);
    var line = 1.0 - smoothstep(0.028, 0.065, abs(gap - 0.11 - wobble));
    let sweep = fract(water.origin_time.w * 0.65);
    line = max(line, sin(sweep * PI) * (1.0 - smoothstep(0.02, 0.054, abs(gap - 0.15 - 0.45 * sweep + wobble))));
    return mix(color, vec3f(0.86, 0.97, 0.94), line * 0.9);
}

// The view under water (underwater.glsl, water_underside.glsl and underwater_view.glsl): light in the water around the
// camera, the surface seen from below, and the pass over the finished picture. frame.underwater.waters[0] is the water
// the camera is in.
fn still_level(xz: vec2f) -> f32 {
    return frame.underwater.waters[0].center.y + dot(frame.underwater.waters[0].slope.xy, xz - frame.underwater.waters[0].center.xz);
}

fn depth_under(position: vec3f) -> f32 { return max(still_level(position.xz) - position.y, 0.0); }

fn sun_in_water() -> vec3f {
    let bent = -frame.sun_direction.xz / WATER_IOR;
    return vec3f(bent.x, sqrt(max(1.0 - dot(bent, bent), 0.0)), bent.y);
}

fn daylight_left(depth: f32) -> vec3f { return exp(-water.medium.rgb * (water.medium.w * depth)); }

fn daylight_above() -> vec3f {
    return textureSampleLevel(irradiance_map, light_sampler, vec3f(0, 1, 0), 0.0).rgb
        + sun_on(frame.light_masks.y) * (max(-frame.sun_direction.y, 0.0) / PI);
}

fn scattered_light(origin: vec3f, along: vec3f, reach: f32) -> vec3f {
    let glow = pow(max(dot(along, sun_in_water()), 0.0), 6.0) * step(1e-3, -frame.sun_direction.y);
    let extinction = max(water.medium.rgb, vec3f(1e-4));
    let rate = extinction * (1.0 - water.medium.w * along.y);
    let x = rate * reach;
    let thin = abs(x) < vec3f(1e-3);
    let integral = select((1.0 - exp(-clamp(x, vec3f(-30), vec3f(80)))) / select(rate, vec3f(1), thin), vec3f(reach), thin);
    return water.deep_color.rgb * daylight_above() * (1.0 + 1.5 * glow) * extinction * daylight_left(depth_under(origin)) * integral;
}

fn through_water(color: vec3f, origin: vec3f, along: vec3f, reach: f32, depth: f32) -> vec3f {
    return color * exp(-water.medium.rgb * reach) * daylight_left(depth) + scattered_light(origin, along, reach);
}

fn inside_screen(uv: vec2f, border: f32) -> f32 {
    let edge = smoothstep(vec2f(0), vec2f(border), uv) * smoothstep(vec2f(0), vec2f(border), 1.0 - uv);
    return edge.x * edge.y;
}

// What a refracted ray meets above the water: the picture where it shows that direction, the environment elsewhere.
fn above_water(position: vec3f, along: vec3f, light: vec3f) -> vec3f {
    let sky = reflected_surroundings(position, along, 0.0)
        + sun_on(frame.light_masks.y) * (12.0 * smoothstep(0.9975, 0.9995, dot(along, light)));
    var reach = 1000.0;
    for (var i = 0; i < 3; i++) {
        let p = position + along * reach;
        if (frame.view_projection * vec4f(p, 1)).w <= 1e-4 { return sky; }
        let uv = world_to_screen(p).xy;
        let weight = inside_screen(uv, 0.08);
        if weight <= 0.0 { return sky; }
        let depth = opaque_depth_at(uv);
        let seen = textureSampleLevel(opaque_color, opaque_sampler, uv, 0.0).rgb;
        if depth >= 1.0 { return mix(sky, seen, weight); }
        let hit = screen_to_world(uv, depth);
        if hit.y < position.y - 0.02 { return sky; }
        let away = max(dot(hit - position, along), 0.05);
        if i == 2 || abs(away - reach) < 0.05 * reach { return mix(sky, seen, weight); }
        reach = away;
    }
    return sky;
}

// What the mirrored ray meets below: the bed where the picture has it, else open water.
fn mirrored_depths(position: vec3f, along: vec3f) -> vec3f {
    let reach = min(4.0 / max(min(water.medium.r, min(water.medium.g, water.medium.b)), 0.05), 40.0);
    var previous = 0.0;
    for (var i = 1; i <= 16; i++) {
        let share = f32(i) / 16.0;
        let t = share * share * reach;
        let p = position + along * t;
        if (frame.view_projection * vec4f(p, 1)).w <= frame.view.z { break; }
        let uv = world_to_screen(p).xy;
        if any(uv < vec2f(0)) || any(uv > vec2f(1)) { break; }
        let depth = opaque_depth_at(uv);
        if depth < 1.0 {
            let hit = screen_to_world(uv, depth);
            let behind = distance(p, frame.eye_count.xyz) - distance(hit, frame.eye_count.xyz);
            if behind > 0.0 && behind < 2.0 * (t - previous) + 0.2 {
                let found = through_water(textureSampleLevel(opaque_color, opaque_sampler, uv, 0.0).rgb, position, along, t, depth_under(hit));
                return mix(scattered_light(position, along, 1000.0), found, inside_screen(uv, 0.1));
            }
        }
        previous = t;
    }
    return scattered_light(position, along, 1000.0);
}

// down is the surface's normal at the eye's side.
fn underside_color(position: vec3f, down: vec3f, view: vec3f, light: vec3f, foam: f32) -> vec3f {
    var normal = down;
    var inside = dot(normal, view);
    if inside < 0.02 {
        normal = normalize(normal + view * (0.02 - inside));
        inside = dot(normal, view);
    }
    var mirrored = reflect(-view, normal);
    mirrored = normalize(vec3f(mirrored.x, min(mirrored.y, -0.01), mirrored.z));
    let sine = WATER_IOR * WATER_IOR * (1.0 - inside * inside);
    var fresnel = 1.0;
    var color = vec3f(0);
    if sine < 1.0 {
        let outside = sqrt(1.0 - sine);
        let s = (WATER_IOR * inside - outside) / (WATER_IOR * inside + outside);
        let p = (WATER_IOR * outside - inside) / (WATER_IOR * outside + inside);
        fresnel = 0.5 * (s * s + p * p);
        let leaving = refract(-view, normal, WATER_IOR);
        color = above_water(position, normalize(vec3f(leaving.x, max(leaving.y, 0.005), leaving.z)), light) * (1.0 - fresnel);
    }
    if fresnel > 0.01 { color += mirrored_depths(position, mirrored) * fresnel; }
    return mix(color, daylight_above() * vec3f(0.30, 0.38, 0.40), foam * 0.7);
}

// The surface over an XZ point as water_vertex draws it.
fn drawn_height(xz: vec2f) -> f32 {
    if water.ripple_grid.w != 0.0 {
        var p = vec3f(xz.x, still_level(xz), xz.y);
        if water.ripple_grid.w == 2.0 { p = add_ocean_waves(p, xz, false); }
        return p.y + ripple_height(xz);
    }
    var rest = xz;
    for (var i = 0; i < 4; i++) { rest += xz - add_ocean_waves(vec3f(rest.x, 0, rest.y), rest, true).xz; }
    let spacing = 0.5;
    let cell = floor(rest / spacing) * spacing;
    var corners: array<vec3f, 4>;
    for (var i = 0; i < 4; i++) {
        let corner = cell + spacing * vec2f(f32(i >> 1u), f32(i & 1));
        corners[i] = add_ocean_waves(vec3f(corner.x, water.origin_time.z, corner.y), corner, true);
        corners[i].y += ripple_height(corners[i].xz);
    }
    let diagonal = corners[2].xz - corners[1].xz;
    let aside = xz - corners[1].xz;
    let first = corners[0].xz - corners[1].xz;
    let lower = (diagonal.x * aside.y - diagonal.y * aside.x) * (diagonal.x * first.y - diagonal.y * first.x) >= 0.0;
    let a = select(corners[3], corners[0], lower);
    let ab = corners[1].xz - a.xz;
    let ac = corners[2].xz - a.xz;
    let ap = xz - a.xz;
    let area = ab.x * ac.y - ab.y * ac.x;
    let u = (ap.x * ac.y - ap.y * ac.x) / area;
    let v = (ab.x * ap.y - ab.y * ap.x) / area;
    return a.y + u * (corners[1].y - a.y) + v * (corners[2].y - a.y);
}

fn outline_exit(origin: vec3f, along: vec3f) -> f32 {
    let center = frame.underwater.waters[0].center;
    let axes = frame.underwater.waters[0].axes;
    if center.w == 0.0 { return 1e6; }
    let offset = origin.xz - center.xz;
    let p = vec2f(dot(axes.xy, offset), dot(axes.zw, offset));
    var d = vec2f(dot(axes.xy, along.xz), dot(axes.zw, along.xz));
    if center.w == 2.0 {
        let a = dot(d, d);
        let b = dot(p, d);
        if a < 1e-10 { return 1e6; }
        return max((-b + sqrt(max(b * b - a * (dot(p, p) - 1.0), 0.0))) / a, 0.0);
    }
    d = select(d, vec2f(1e-6), abs(d) < vec2f(1e-6));
    let exits = max((1.0 - p) / d, (-1.0 - p) / d);
    return max(min(exits.x, exits.y), 0.0);
}

fn speck_hash(cell: vec3f) -> f32 {
    var p = fract(cell * 0.1031);
    p += dot(p, p.zyx + 31.32);
    return fract((p.x + p.y) * p.z);
}

fn sun_shafts(origin: vec3f, along: vec3f, far: f32, pixel: vec2f) -> vec3f {
    let sun = sun_in_water();
    if -frame.sun_direction.y <= 0.02 { return vec3f(0); }
    let reach = min(far, 28.0);
    let jitter = fract(52.9829189 * fract(dot(pixel, vec2f(0.06711056, 0.00583715))));
    var sum = vec3f(0);
    for (var i = 0; i < 16; i++) {
        let share = (f32(i) + jitter) / 16.0;
        let t = share * share * reach;
        let stride = (2.0 * f32(i) + 1.0) / 256.0 * reach;
        let p = origin + along * t;
        let depth = depth_under(p);
        let entry = p.xz + sun.xz * (depth / sun.y);
        var gathered = 0.0;
        for (var j = 0; j < 4; j++) {
            let wave = frame.underwater.waters[0].waves[j];
            gathered += sin(dot(wave.xy, entry) * 0.6 + wave.w * select(-1.0, 1.0, j < 2));
        }
        gathered = clamp(gathered * 0.25 + 0.42, 0.0, 1.0);
        gathered *= gathered * gathered * 3.0;
        if gathered > 0.01 && caustic_inside(0u, entry) {
            sum += exp(-water.medium.rgb * t) * daylight_left(depth / sun.y) * (gathered * sun_visibility(p) * stride);
        }
    }
    let forward = 0.12 + 0.88 * pow(max(dot(along, sun), 0.0), 5.0);
    return sun_on(frame.light_masks.y) * water.deep_color.rgb * water.medium.rgb * sum * (3.0 * forward * water.view.y);
}

fn specks(eye: vec3f, along: vec3f, far: f32) -> vec4f {
    let size = 0.35;
    let time = water.origin_time.w;
    let origin = eye - vec3f(0.05, 0.012, 0.03) * time;
    let start = origin / size;
    var cell = floor(start);
    let safe = select(along, vec3f(1e-5), abs(along) < vec3f(1e-5));
    let to_next = size / abs(safe);
    var side = (step(vec3f(0), safe) - fract(start)) * sign(safe) * to_next;
    var sum = vec4f(0);
    let pixel = 1.6 / frame.view.y;
    let reach = min(far, 5.0);
    for (var i = 0; i < 18; i++) {
        let seed = speck_hash(cell);
        if seed < water.view.w * 0.55 {
            var place = vec3f(speck_hash(cell + 7.1), speck_hash(cell + 13.7), speck_hash(cell + 29.3));
            place = 0.2 + 0.6 * place + 0.12 * sin(time * (0.3 + 0.4 * place.yzx) + 40.0 * place.zxy);
            let center = (cell + place) * size - origin;
            let ahead = dot(center, along);
            if ahead > 0.15 && ahead < reach {
                let radius = mix(0.0006, 0.0022, fract(seed * 91.7));
                let drawn = max(radius, pixel * ahead);
                var cover = (1.0 - smoothstep(0.35 * drawn, drawn, distance(center, along * ahead))) * (radius * radius) / (drawn * drawn);
                cover *= smoothstep(0.15, 0.5, ahead) * (1.0 - smoothstep(3.0, 5.0, ahead)) * 0.7;
                sum += vec4f(exp(-water.medium.rgb * ahead), 1) * cover;
            }
        }
        let next = min(side.x, min(side.y, side.z));
        if next > reach { break; }
        let advance = step(side, vec3f(next));
        side += advance * to_next;
        cell += advance * sign(safe);
    }
    return min(sum, vec4f(1));
}

// opaque_color and opaque_depth hold copies of the finished picture and its depth with the water surface.
@fragment fn underwater_fragment(@builtin(position) clip: vec4f) -> @location(0) vec4f {
    let uv = clip.xy / frame.view.xy;
    let scene = textureSampleLevel(opaque_color, opaque_sampler, uv, 0.0).rgb;
    let near = screen_to_world(uv, 0.0);
    var cover = 1.0;
    var pixels = 1e4;
    if water.view.x == 1.0 {
        let under = drawn_height(near.xz) - near.y;
        pixels = clamp(under / max(fwidth(under), 1e-7), -1e4, 1e4);
        cover = clamp(pixels + 0.5, 0.0, 1.0);
    }
    let band = 0.007 * frame.view.y;
    let climb = select(0.0, cos(clamp(pixels / band, -1.0, 1.0) * 1.5707963), abs(pixels) < band);
    if cover <= 0.0 && climb <= 0.0 { return vec4f(scene, 1); }

    let time = water.origin_time.w;
    let sway = vec2f(sin(uv.y * 17.0 + time * 1.7) + 0.5 * sin(uv.y * 41.0 - uv.x * 9.0 + time * 2.6),
        sin(uv.x * 15.0 + time * 1.4) + 0.5 * sin(uv.x * 37.0 + uv.y * 11.0 - time * 2.3));
    let half_pixel = 0.5 / frame.view.xy;
    let seen = clamp(uv + sway * (0.0028 * water.view.z * clamp(pixels / 60.0, 0.0, 1.0)), half_pixel, 1.0 - half_pixel);
    let depth = opaque_depth_at(seen);
    let origin = screen_to_world(seen, 0.0);
    let hit = screen_to_world(seen, min(depth, 0.999999));
    let along = normalize(hit - origin);
    var reach = select(distance(hit, origin), 1e5, depth >= 1.0);
    var leaves = outline_exit(origin, along);
    if depth >= 1.0 && along.y > 1e-4 { leaves = min(leaves, depth_under(origin) / along.y); }
    let hit_depth = select(depth_under(hit), 0.0, depth >= 1.0 || leaves < reach);
    reach = min(reach, leaves);

    var color = through_water(textureSampleLevel(opaque_color, opaque_sampler, seen, 0.0).rgb, origin, along, reach, hit_depth);
    if water.view.y > 0.0 { color += sun_shafts(origin, along, reach, clip.xy); }
    if water.view.w > 0.0 {
        let drift = specks(origin, along, reach);
        color = color * (1.0 - drift.a) + drift.rgb * daylight_above() * daylight_left(depth_under(origin)) * 0.45;
    }
    let mixed = mix(scene, color, cover);
    if climb <= 0.0 { return vec4f(mixed, 1); }
    let bent = textureSampleLevel(opaque_color, opaque_sampler, clamp(uv + vec2f(0, -climb * 0.03), vec2f(0), vec2f(1)), 0.0).rgb;
    let lens = mix(bent, color, 0.45) * mix(1.15, 0.55, smoothstep(-1.0, 1.0, pixels / band));
    return vec4f(mix(mixed, lens, climb * 0.85), 1);
}

@fragment fn water_fragment(input: WaterVaryings) -> @location(0) vec4f {
    let position = input.world_position;
    // Derivatives and implicit-lod samples need uniform control flow, so every path's normal is taken up front.
    let river = river_surface_normal(input);
    let dpdx_world = dpdx(position);
    let dpdy_world = dpdy(position);
    let open_waves = ocean_surface_normal(input.rest_position);
    let stylized = water.ripple_grid.w != 1.0 && water.flow.w == 2.0;
    var foam = 0.0;
    var crest = 0.0;
    var normal = river;
    if water.ripple_grid.w != 1.0 {
        if stylized {
            normal = toon_normal(input.rest_position);
        } else {
            normal = open_waves.normal;
            foam = open_waves.foam;
            crest = open_waves.crest;
        }
    }
    let cell_size = 1.0 / water.ripple_grid.z;
    let x = vec2f(cell_size, 0);
    let z = x.yx;
    let p = position.xz;
    var slope = vec2f(ripple_height(p + x) - ripple_height(p - x), ripple_height(p + z) - ripple_height(p - z)) * (0.5 / cell_size);
    let rain = weather_at(position).amounts.x;
    if water.ripple_grid.w == 1.0 && water.shore.z > 0.0 && rain > 0.0 {
        slope += rain_ring_slope(p, water.origin_time.w) * rain * weather_sky_exposure(position, vec3f(0, 1, 0));
    }
    normal = normalize(normal - vec3f(slope.x, 0, slope.y) * max(normal.y, 0.0));

    let view = view_direction_from(position);
    let light = normalize(-frame.sun_direction.xyz);
    let face = cross(dpdx_world, dpdy_world);
    // The camera is in this water and sees the surface from below.
    if water.view.x > 0.0 && !shows_data() && dot(select(face, -face, face.y < 0.0), view) < 0.0 {
        return vec4f(underside_color(position, select(-normal, normal, normal.y < 0.0), view, light, foam), 1);
    }
    if dot(normal, view) < 0.0 { normal = -normal; }
    let pixel_uv = input.clip.xy / frame.view.xy;
    var uv = pixel_uv;
    let depth = opaque_depth_at(uv);
    if shows_data() {
        return debug_surface(position, normal, water.deep_color.rgb, 0.0, select(0.16, water.shore.w, water.ripple_grid.w == 1.0), 1.0, input.clip.xy, frame.light_masks.y);
    }
    if stylized {
        let highlights = water_point_highlights(position, normal, view, 0.2, true, dpdx_world, dpdy_world);
        return vec4f(toon_water(position, uv, depth, normal, view, light) + highlights, 1);
    }
    let shaped = water.ripple_grid.w == 1.0;
    let roughness = select(mix(0.16, 0.42, foam), water.shore.w, shaped);
    let fresnel = 0.0204 + 0.9796 * pow(1.0 - clamp(dot(normal, view), 0.0, 1.0), 5.0);
    let mirrored = reflect(-view, normal);
    var reflected = reflected_surroundings(position, mirrored, roughness);
    var sun = 1.0;
    if shaped {
        sun = shadow(position, normal, light);
        if water.shore.y > 0.0 && frame.screen_space.y > 0.0 {
            let flat_normal = select(vec3f(0, 1, 0), normalize(input.river_normal), dot(input.river_normal, input.river_normal) > 1e-6);
            let scene = water_screen_reflection(pixel_uv, flat_normal, normal, view, position);
            reflected = reflected * (1.0 - scene.a) + scene.rgb;
        }
    }
    var thickness = thickness_at(position, uv, -view, depth);
    let distorted = frame.view_projection * vec4f(position + vec3f(normal.x, 0, normal.z) * (0.30 * smoothstep(0.0, 2.0, thickness)), 1.0);
    let distorted_ndc = distorted.xy / max(distorted.w, 1e-5);
    let refracted_uv = vec2f(0.5 + 0.5 * distorted_ndc.x, 0.5 - 0.5 * distorted_ndc.y);
    if all(refracted_uv > vec2f(0)) && all(refracted_uv < vec2f(1)) {
        let refracted_depth = opaque_depth_at(refracted_uv);
        // Reject displaced samples above the local water plane or in front of the surface.
        if refracted_depth > input.clip.z
            && (refracted_depth >= 1.0 || dot(screen_to_world(refracted_uv, refracted_depth) - position, normal) < 0.0) {
            uv = refracted_uv;
            thickness = thickness_at(position, uv, -view, refracted_depth);
        }
    }
    let transmission = exp(-max(water.absorption.rgb, vec3f(0)) * thickness);
    let refracted = mix(water.deep_color.rgb, textureSampleLevel(opaque_color, opaque_sampler, uv, 0.0).rgb, transmission);
    var color = mix(refracted, reflected, fresnel);
    color += sun_on(frame.light_masks.y) * sun * water_specular(normal, view, light, roughness);
    color += water_point_highlights(position, normal, view, roughness, false, dpdx_world, dpdy_world);
    let backlight = pow(max(dot(light, -view), 0.0), 3.0) * max(light.y, 0.0);
    color += (1.0 - fresnel) * smoothstep(0.25, 1.5, crest) * backlight * water.deep_color.rgb * (0.55 + 0.2 * sun_on(frame.light_masks.y));
    let foam_light = 0.52 * frame.horizon.rgb + 0.25 + 0.17 * sun_on(frame.light_masks.y) * cloud_shadow(position) * max(dot(normal, light), 0.0);
    color = mix(color, vec3f(0.80, 0.91, 0.94) * foam_light, foam * 0.85);
    // Thin water at the edge lets the ground beneath show through, so the waterline follows the level.
    if shaped && water.shore.x > 0.0 && depth < 1.0 {
        let gap = position.y - screen_to_world(pixel_uv, depth).y;
        color = mix(textureSampleLevel(opaque_color, opaque_sampler, pixel_uv, 0.0).rgb, color, smoothstep(0.0, water.shore.x, gap));
    }
    // As on desktop, flowing, still and analytic water skip the volumetric fog.
    return vec4f(color, 1);
}

// water_ripple.comp: one damped wave step, or one impulse, of a 128 x 128 ripple grid, read from one buffer into the other.
struct RippleStep {
    impulse: vec4f,  // xy = grid centre, z = radius, w = velocity increment
    settings: vec4f, // x = Courant number squared, y = velocity damping
};
@group(0) @binding(70) var<storage, read> ripple_current: array<vec2f>;
@group(0) @binding(71) var<storage, read_write> ripple_next: array<vec2f>;
@group(0) @binding(72) var<uniform> ripple_step: RippleStep;

@compute @workgroup_size(8, 8, 1) fn water_ripple(@builtin(global_invocation_id) id: vec3u) {
    let p = vec2i(id.xy);
    let i = p.y * RIPPLE_SIZE + p.x;
    if p.x == 0 || p.y == 0 || p.x == RIPPLE_SIZE - 1 || p.y == RIPPLE_SIZE - 1 {
        ripple_next[i] = vec2f(0);
        return;
    }
    var state = ripple_current[i];
    if ripple_step.impulse.z > 0.0 {
        let weight = max(1.0 - distance(vec2f(p), ripple_step.impulse.xy) / ripple_step.impulse.z, 0.0);
        state.y += ripple_step.impulse.w * weight * weight;
    } else {
        let laplacian = ripple_current[i - 1].x + ripple_current[i + 1].x
            + ripple_current[i - RIPPLE_SIZE].x + ripple_current[i + RIPPLE_SIZE].x - 4.0 * state.x;
        state.y = ripple_step.settings.y * state.y + ripple_step.settings.x * laplacian;
        state.x += state.y;
    }
    ripple_next[i] = state;
}

// The post chain of PostProcess.cs, with the same order and math: bloom (bloom_down.frag, bloom_up.frag), tone mapping
// with grading (tonemap.frag), then FXAA (fxaa.frag). Each pass reads one image; values and extra are the desktop push
// constants.
struct PostPass {
    values: vec4f,
    extra: vec4f,
};
struct PostVaryings {
    @builtin(position) clip: vec4f,
    @location(0) uv: vec2f,
};
@group(0) @binding(20) var<uniform> post: PostPass;
@group(0) @binding(21) var post_source: texture_2d<f32>;
@group(0) @binding(22) var post_sampler: sampler;

// fullscreen.vert: one triangle over the target, with uv from the top left as in texture space.
@vertex fn post_vertex(@builtin(vertex_index) index: u32) -> PostVaryings {
    let ndc = array<vec2f, 3>(vec2f(-1, -1), vec2f(3, -1), vec2f(-1, 3))[index];
    return PostVaryings(vec4f(ndc, 0, 1), vec2f(0.5 + 0.5 * ndc.x, 0.5 - 0.5 * ndc.y));
}

fn post_texel(uv: vec2f) -> vec3f {
    return textureSampleLevel(post_source, post_sampler, uv, 0).rgb;
}

// Four bilinear taps average a 4x4 block; the cap stops a single very bright pixel flickering across the bloom.
@fragment fn bloom_down(input: PostVaryings) -> @location(0) vec4f {
    let t = post.values.xy;
    let uv = input.uv;
    let color = post_texel(uv + vec2f(-t.x, -t.y)) + post_texel(uv + vec2f(t.x, -t.y)) +
        post_texel(uv + vec2f(-t.x, t.y)) + post_texel(uv + t);
    return vec4f(min(color * 0.25, vec3f(64)), 1);
}

// 3x3 tent filter; the pipeline adds the result to what the target already holds.
@fragment fn bloom_up(input: PostVaryings) -> @location(0) vec4f {
    let t = post.values.xy;
    let uv = input.uv;
    var color = post_texel(uv) * 4.0;
    color += (post_texel(uv + vec2f(t.x, 0)) + post_texel(uv - vec2f(t.x, 0)) +
        post_texel(uv + vec2f(0, t.y)) + post_texel(uv - vec2f(0, t.y))) * 2.0;
    color += post_texel(uv + t) + post_texel(uv - t) + post_texel(uv + vec2f(t.x, -t.y)) + post_texel(uv + vec2f(-t.x, t.y));
    return vec4f(color / 16.0 * post.values.z, 1);
}

fn luminance(c: vec3f) -> f32 {
    return dot(c, vec3f(0.2126, 0.7152, 0.0722));
}

// Hash noise in -0.5..0.5, different for every pixel and frame.
fn grain_noise(pixel: vec2f, frame_number: f32) -> f32 {
    var p = fract(vec3f(pixel, frame_number) * vec3f(0.1031, 0.1030, 0.0973));
    p += dot(p, p.yzx + 33.33);
    return fract((p.x + p.y) * p.z) - 0.5;
}

// PostUniforms, all of it.
struct TonePass {
    grade: vec4f,   // contrast, saturation, temperature, exposure
    finish: vec4f,  // vignette, film grain, frame number, 1 for neutral tone mapping
    effects: vec4f, // read by the other passes
    lift: vec4f,    // w: green-magenta tint
    gamma: vec4f,   // w: levels per channel of the colour table, 0 without one
    gain: vec4f,    // w: strength of the colour table
    filter_red_green: vec4f, // what the player's colour filter adds to red, then to green
    filter_blue: vec4f,      // xy: what it adds to blue
};
@group(0) @binding(23) var color_table: texture_2d<f32>;
@group(0) @binding(25) var<uniform> tone: TonePass;

fn to_screen(c: vec3f) -> vec3f {
    return select(c * 12.92, 1.055 * pow(max(c, vec3f(0.0031308)), vec3f(1.0 / 2.4)) - 0.055, c > vec3f(0.0031308));
}

fn to_linear(c: vec3f) -> vec3f {
    return select(c / 12.92, pow((c + 0.055) / 1.055, vec3f(2.4)), c > vec3f(0.04045));
}

fn table_entry(cell: vec3f, levels: f32) -> vec3f {
    return to_screen(textureLoad(color_table, vec2i(vec2f(cell.r + cell.b * levels, cell.g)), 0).rgb);
}

// The strip of ColorLut: one tile per level of blue, red to the right and green downwards. The image is sRGB, so it reads
// linear; the four entries around the colour blend as screen values, which keeps a neutral table neutral.
fn look_up(screen: vec3f, levels: f32) -> vec3f {
    let cell = clamp(screen, vec3f(0), vec3f(1)) * (levels - 1.0);
    let low = min(floor(cell), vec3f(levels - 2.0));
    let f = cell - low;
    // The tetrahedron that holds the colour: its corners step along the channels from the largest fraction to the smallest.
    let larger = step(f.yzx, f);
    let smaller = 1.0 - larger;
    let high = max(f.r, max(f.g, f.b));
    let least = min(f.r, min(f.g, f.b));
    let middle = f.r + f.g + f.b - high - least;
    return table_entry(low, levels) * (1.0 - high) + table_entry(low + min(larger, smaller.zxy), levels) * (high - middle) +
        table_entry(low + max(larger, smaller.zxy), levels) * (middle - least) + table_entry(low + 1.0, levels) * least;
}

// AgX as in tonemap.frag, which has the source of its numbers. look = 0 for none, 1 for Punchy, 2 for Golden.
fn agx(color: vec3f, look: f32) -> vec3f {
    var x = mat3x3f(0.842479062253094, 0.0423282422610123, 0.0423756549057051,
        0.0784335999999992, 0.878468636469772, 0.0784336,
        0.0792237451477643, 0.0791661274605434, 0.879142973793104) * color;
    x = clamp((log2(max(x, vec3f(1e-10))) + 12.47393) / 16.5, vec3f(0), vec3f(1));
    let x2 = x * x;
    let x4 = x2 * x2;
    x = 15.5 * x4 * x2 - 40.14 * x4 * x + 31.96 * x4 - 6.868 * x2 * x + 0.4298 * x2 + 0.1191 * x - 0.00232;
    x = max(x, vec3f(0));
    if look > 0.5 {
        let golden = look > 1.5;
        let grey = luminance(x);
        x = select(pow(x, vec3f(1.35)), pow(x * vec3f(1.0, 0.9, 0.5), vec3f(0.8)), golden);
        x = grey + select(1.4, 0.8, golden) * (x - grey);
    }
    x = mat3x3f(1.19687900512017, -0.0528968517574562, -0.0529716355144438,
        -0.0980208811401368, 1.15190312990417, -0.0980434501171241,
        -0.0990297440797205, -0.0989611768448433, 1.15107367264116) * x;
    return pow(clamp(x, vec3f(0), vec3f(1)), vec3f(2.2));
}

// finish.w holds the ToneMapping value. ACES is Narkowicz's fit of the filmic curve.
fn tone_curve(color: vec3f, curve: f32) -> vec3f {
    if curve > 1.5 { return agx(color, curve - 2.0); }
    if curve > 0.5 { return min(color, vec3f(1)); }
    return clamp((color * (2.51 * color + 0.03)) / (color * (2.43 * color + 0.59) + 0.14), vec3f(0), vec3f(1));
}

@fragment fn tone_map(input: PostVaryings) -> @location(0) vec4f {
    let grade = tone.grade;
    let finish = tone.finish;
    var color = post_texel(input.uv) * grade.w;
    // White balance tilts red against blue, saturation blends with the pixel's grey, contrast pivots on middle grey.
    color *= vec3f(1.0 + 0.25 * grade.z, 1.0, 1.0 - 0.25 * grade.z);
    color *= vec3f(1.0 + 0.1 * tone.lift.w, 1.0 - 0.2 * tone.lift.w, 1.0 + 0.1 * tone.lift.w);
    color = max(mix(vec3f(luminance(color)), color, grade.y), vec3f(0));
    color = 0.18 * pow(color / 0.18, vec3f(grade.x));
    var mapped = tone_curve(color, finish.w);
    // Lift, gamma and gain shape the shadows, midtones and highlights as they look on screen. Neutral values skip it.
    if (any(tone.lift.rgb != vec3f(0)) || any(tone.gamma.rgb != vec3f(1)) || any(tone.gain.rgb != vec3f(1))) {
        var shown = to_screen(mapped);
        shown = shown * tone.gain.rgb + tone.lift.rgb * (1.0 - shown);
        mapped = to_linear(pow(clamp(shown, vec3f(0), vec3f(1)), 1.0 / tone.gamma.rgb));
    }
    if (tone.gamma.w > 0.0) {
        mapped = mix(mapped, to_linear(look_up(to_screen(mapped), tone.gamma.w)), tone.gain.w);
    }
    // The player's colour filter: every channel takes a share of its difference to the other two.
    mapped = max(mapped + vec3f(dot(tone.filter_red_green.xy, mapped.gb - mapped.r), dot(tone.filter_red_green.zw, mapped.rb - mapped.g),
        dot(tone.filter_blue.xy, mapped.rg - mapped.b)), vec3f(0));
    let corner = length(input.uv - 0.5) * 1.4142136;
    mapped *= 1.0 - finish.x * smoothstep(0.3, 1.0, corner);
    // Grain is strongest in mid tones, so black and white stay clean.
    let mid = 4.0 * luminance(mapped) * (1.0 - luminance(mapped));
    mapped += grain_noise(input.clip.xy, finish.z) * finish.y * 0.12 * (0.3 + 0.7 * mid);
    return vec4f(max(mapped, vec3f(0)), 1); // The sRGB target applies gamma.
}

const fxaa_edge_threshold = 0.125;
const fxaa_edge_threshold_min = 0.0312;
const fxaa_subpixel_quality = 0.75;
const fxaa_search_steps = 12;
const fxaa_search_step = array<f32, 12>(1.0, 1.0, 1.0, 1.0, 1.0, 1.5, 2.0, 2.0, 2.0, 2.0, 4.0, 8.0);

fn fxaa_luma_of(c: vec3f) -> f32 {
    return sqrt(max(dot(c, vec3f(0.299, 0.587, 0.114)), 0.0));
}

fn fxaa_luma(uv: vec2f) -> f32 {
    return fxaa_luma_of(post_texel(uv));
}

// Lottes' FXAA: find edges by luma contrast, search along them for their ends and shift the sample across the edge.
// values.xy is the size of one texel.
@fragment fn fxaa(input: PostVaryings) -> @location(0) vec4f {
    let px = post.values.xy;
    let uv = input.uv;
    let center_color = post_texel(uv);
    let l_m = fxaa_luma_of(center_color);
    let l_n = fxaa_luma(uv + vec2f(0, -px.y));
    let l_s = fxaa_luma(uv + vec2f(0, px.y));
    let l_w = fxaa_luma(uv + vec2f(-px.x, 0));
    let l_e = fxaa_luma(uv + vec2f(px.x, 0));
    let l_max = max(l_m, max(max(l_n, l_s), max(l_w, l_e)));
    let l_min = min(l_m, min(min(l_n, l_s), min(l_w, l_e)));
    let range = l_max - l_min;
    if range < max(fxaa_edge_threshold_min, l_max * fxaa_edge_threshold) {
        return vec4f(center_color, 1);
    }

    let l_nw = fxaa_luma(uv + vec2f(-px.x, -px.y));
    let l_ne = fxaa_luma(uv + vec2f(px.x, -px.y));
    let l_sw = fxaa_luma(uv + vec2f(-px.x, px.y));
    let l_se = fxaa_luma(uv + vec2f(px.x, px.y));
    let edge_h = abs(l_nw + l_ne - 2.0 * l_n) + 2.0 * abs(l_w + l_e - 2.0 * l_m) + abs(l_sw + l_se - 2.0 * l_s);
    let edge_v = abs(l_nw + l_sw - 2.0 * l_w) + 2.0 * abs(l_n + l_s - 2.0 * l_m) + abs(l_ne + l_se - 2.0 * l_e);
    let horizontal = edge_h >= edge_v;

    let l1 = select(l_w, l_n, horizontal);
    let l2 = select(l_e, l_s, horizontal);
    let g1 = abs(l1 - l_m);
    let g2 = abs(l2 - l_m);
    let first_side = g1 >= g2;
    let gradient = 0.25 * max(g1, g2);
    let l_edge = 0.5 * (select(l2, l1, first_side) + l_m);
    var across = select(px.x, px.y, horizontal);
    if first_side { across = -across; }

    var edge_uv = uv;
    if horizontal { edge_uv.y += 0.5 * across; } else { edge_uv.x += 0.5 * across; }
    let along = select(vec2f(0, px.y), vec2f(px.x, 0), horizontal);
    var uv_a = edge_uv - along;
    var uv_b = edge_uv + along;
    var d_a = fxaa_luma(uv_a) - l_edge;
    var d_b = fxaa_luma(uv_b) - l_edge;
    var done_a = abs(d_a) >= gradient;
    var done_b = abs(d_b) >= gradient;
    for (var i = 1; i < fxaa_search_steps && !(done_a && done_b); i++) {
        if !done_a {
            uv_a -= along * fxaa_search_step[i];
            d_a = fxaa_luma(uv_a) - l_edge;
            done_a = abs(d_a) >= gradient;
        }
        if !done_b {
            uv_b += along * fxaa_search_step[i];
            d_b = fxaa_luma(uv_b) - l_edge;
            done_b = abs(d_b) >= gradient;
        }
    }

    let dist_a = select(uv.y - uv_a.y, uv.x - uv_a.x, horizontal);
    let dist_b = select(uv_b.y - uv.y, uv_b.x - uv.x, horizontal);
    let near_a = dist_a < dist_b;
    let offset = 0.5 - min(dist_a, dist_b) / (dist_a + dist_b);
    // Move only when the near end of the edge bends the same way as this pixel's contrast.
    let end_varies = select(d_b, d_a, near_a) < 0.0;
    let edge_offset = select(0.0, offset, end_varies != (l_m < l_edge));

    // Thin lines and isolated pixels have no clean edge: blend them toward their neighbourhood average.
    let l_average = (2.0 * (l_n + l_s + l_w + l_e) + l_nw + l_ne + l_sw + l_se) / 12.0;
    let sub = smoothstep(0.0, 1.0, clamp(abs(l_average - l_m) / range, 0.0, 1.0));
    let shift = max(edge_offset, sub * sub * fxaa_subpixel_quality) * across;
    var final_uv = uv;
    if horizontal { final_uv.y += shift; } else { final_uv.x += shift; }
    return vec4f(post_texel(final_uv), 1);
}

// pixel_upscale.frag: every texel of a pixel-perfect 2D camera's picture covers a square of canvas pixels. extra.xy is the
// canvas pixel where the picture starts and extra.z its scale.
@fragment fn pixel_upscale(input: PostVaryings) -> @location(0) vec4f {
    let texel = (vec2i(input.clip.xy) - vec2i(post.extra.xy)) / i32(post.extra.z);
    return vec4f(textureLoad(post_source, clamp(texel, vec2i(0), vec2i(textureDimensions(post_source)) - 1), 0).rgb, 1);
}

// Volumetric fog (fog_inject.comp and fog_integrate.comp): scattering and extinction per froxel, then the light
// scattered towards the eye and the transmittance accumulated from the near plane through every slice.

fn hash_cell(value: vec3f) -> f32 {
    var p = fract(value * 0.1031);
    p += dot(p, p.zyx + 31.32);
    return fract((p.x + p.y) * p.z);
}

fn density_noise(p: vec3f) -> f32 {
    let cell = floor(p);
    let f = fract(p);
    let w = f * f * (3.0 - 2.0 * f);
    return mix(mix(mix(hash_cell(cell), hash_cell(cell + vec3f(1, 0, 0)), w.x),
                   mix(hash_cell(cell + vec3f(0, 1, 0)), hash_cell(cell + vec3f(1, 1, 0)), w.x), w.y),
               mix(mix(hash_cell(cell + vec3f(0, 0, 1)), hash_cell(cell + vec3f(1, 0, 1)), w.x),
                   mix(hash_cell(cell + vec3f(0, 1, 1)), hash_cell(cell + vec3f(1, 1, 1)), w.x), w.y), w.z);
}

fn extinction_at(p: vec3f) -> f32 {
    // CPU reference: FogMath.LocalDensity. Added volumes sum; clear volumes then scale the total.
    var density = fog.height.x * exp(-fog.height.y * max(p.y - fog.height.z, 0.0));
    var kept = 1.0;
    for (var i = 0; i < i32(fog.previous_grid.w); i++) {
        let volume = fog.volumes[i];
        if volume.center_density.w <= 0.0 { continue; }
        let flags = u32(volume.extents_shape.w + 0.5);
        let q = abs(p - volume.center_density.xyz) / volume.extents_shape.xyz;
        let distance = select(max(q.x, max(q.y, q.z)), length(q), (flags & 1u) != 0u);
        let weight = volume.center_density.w * (1.0 - smoothstep(0.75, 1.0, distance));
        if (flags & 2u) != 0u {
            kept *= 1.0 - weight;
        } else {
            density += weight;
        }
    }
    density *= kept;
    if density > 0.0 && fog.height.w > 0.0 {
        let advected = (p - fog.drift.xyz) * 0.25;
        density *= 1.0 + fog.height.w * (2.0 * density_noise(advected) - 1.0);
    }
    return min(density, 10.0);
}

fn phase(cosine: f32) -> f32 {
    let g = fog.albedo_phase.w;
    let g2 = g * g;
    let d = 1.0 + g2 - 2.0 * g * clamp(cosine, -1.0, 1.0);
    return (1.0 - g2) * 0.07957747155 / (d * sqrt(d));
}

fn fog_cookie(light: Light, position: vec3f) -> vec3f {
    if light.extra.y >= 0.0 {
        return textureSampleLevel(light_images, light_sampler, spot_cookie_uv(light, position), i32(light.extra.y), 0.0).rgb;
    }
    if light.extra.z >= 0.0 {
        let d = position - light.position_range.xyz;
        let face = cube_face(d);
        return textureSampleLevel(light_images, light_sampler, cube_face_uv(d, face), i32(light.extra.z) + face, 0.0).rgb;
    }
    return vec3f(1);
}

fn local_light(light: Light, p: vec3f, ray_direction: vec3f) -> vec3f {
    var to_light: vec3f;
    let attenuation = light_attenuation(light, p, &to_light);
    if attenuation <= 0.0 { return vec3f(0); }
    return light.color_offset.rgb * fog_cookie(light, p) * (light.axis_a.w * attenuation * phase(dot(ray_direction, to_light)));
}

// The sun's shadow map with one comparison per froxel, as the desktop fog reads its cascades.
fn sun_visibility(position: vec3f) -> f32 {
    return cloud_shadow(position) * mapped_sun_visibility(position);
}

fn mapped_sun_visibility(position: vec3f) -> f32 {
    if frame.sun_direction.w == 0 { return 1; }
    let clip = frame.sun_projection * vec4f(position, 1);
    let uv = clip.xy * vec2f(0.5, -0.5) + 0.5;
    if any(uv <= vec2f(0)) || any(uv >= vec2f(1)) || clip.z < 0 || clip.z > 1 { return 1; }
    let visibility = textureSampleCompareLevel(shadow_map, shadow_sampler, uv, clip.z);
    let edge = min(min(uv.x, uv.y), min(1.0 - uv.x, 1.0 - uv.y));
    return mix(1.0, visibility, smoothstep(0.0, 0.045, edge));
}

fn incident_sky(p: vec3f, ray_direction: vec3f) -> vec3f {
    // The opposing cosine lobes give a low-frequency estimate of the incident ambient radiance.
    let ambient = 0.5 * (textureSampleLevel(irradiance_map, light_sampler, vec3f(0, 1, 0), 0.0).rgb
        + textureSampleLevel(irradiance_map, light_sampler, vec3f(0, -1, 0), 0.0).rgb);
    let to_sun = direction(-frame.sun_direction.xyz);
    return ambient + sun_on(frame.light_masks.z) * phase(dot(ray_direction, to_sun)) * sun_visibility(p);
}

// Spot lights use fixed quadrature points on the froxel's centre ray, so a narrow cone never slips between samples.
fn spot_scattering(light: Light, center_ray: FogRay, slice: f32) -> vec3f {
    let start = fog_slice_depth(slice);
    let end = fog_slice_depth(slice + 1.0);
    let gauss_offset = 0.28867513459; // 1 / (2 * sqrt(3))
    let ray_direction = normalize(center_ray.direction);
    let near_position = center_ray.origin + center_ray.direction * mix(start, end, 0.5 - gauss_offset);
    let far_position = center_ray.origin + center_ray.direction * mix(start, end, 0.5 + gauss_offset);
    let near_extinction = extinction_at(near_position);
    let far_extinction = extinction_at(far_position);
    var scatter = vec3f(0);
    if near_extinction > 0.0 { scatter += local_light(light, near_position, ray_direction) * near_extinction; }
    if far_extinction > 0.0 { scatter += local_light(light, far_position, ray_direction) * far_extinction; }
    return 0.5 * scatter;
}

fn scattering_at(p: vec3f, ray_direction: vec3f, extinction: f32, center_ray: FogRay, slice: f32) -> vec3f {
    var incident = vec3f(0);
    if extinction > 0.0 { incident = incident_sky(p, ray_direction); }
    var spots = vec3f(0);
    // The web frame has no light clusters: every light of the frame is tested against the froxel.
    for (var i = 0u; i < u32(frame.eye_count.w); i++) {
        let light = frame.lights[i];
        if light.extra.x > 0.5 || light.axis_a.w <= 0.0 || (light.masks.x & frame.light_masks.z) == 0u { continue; }
        if light.direction_scale.w > 0.0 {
            spots += spot_scattering(light, center_ray, slice);
        } else if extinction > 0.0 {
            incident += local_light(light, p, ray_direction);
        }
    }
    return incident * fog.albedo_phase.rgb * extinction + spots * fog.albedo_phase.rgb;
}

fn reproject(current: vec4f, center: vec3f) -> vec4f {
    if fog.previous_grid.z == 0.0 { return current; }
    let clip = fog.previous_view_projection * vec4f(center, 1);
    if clip.w <= 0.0 || clip.z < 0.0 || clip.z > clip.w { return current; }
    let uv = vec2f(0.5 + 0.5 * clip.x / clip.w, 0.5 - 0.5 * clip.y / clip.w);
    if any(uv < vec2f(0)) || any(uv > vec2f(1)) { return current; }
    // The history stores scattering and extinction at froxel centres, unlike the integrated volume.
    // An orthographic view has a constant clip w and a clip z that is linear between the near and far planes.
    let clip_w = vec3f(fog.previous_view_projection[0].w, fog.previous_view_projection[1].w, fog.previous_view_projection[2].w);
    let previous_near = fog.previous_grid.x;
    let previous_depth = select(clip.w, mix(previous_near, previous_near * exp(fog.previous_grid.y), clip.z), dot(clip_w, clip_w) == 0.0);
    let z = fog_slice_coordinate(previous_depth, fog.previous_grid.x, fog.previous_grid.y) / frame.fog_grid.x;
    var history = textureSampleLevel(scattering_history, history_sampler, vec3f(uv, z), 0.0);
    let relative_change = abs(current.a - history.a) / max(max(current.a, history.a), 1e-4);
    // Reject disoccluded density, and limit how much a bright light can leave behind when it moves.
    history = vec4f(clamp(history.rgb, current.rgb * 0.25, current.rgb * 4.0), history.a);
    return mix(current, history, 0.9 * (1.0 - smoothstep(0.2, 0.8, relative_change)));
}

@compute @workgroup_size(8, 8, 1) fn fog_inject(@builtin(global_invocation_id) cell: vec3u) {
    let size = textureDimensions(scattering_out);
    if any(cell >= size) { return; }
    let uv = (vec2f(cell.xy) + fog.jitter.xy) / vec2f(size.xy);
    let depth = fog_slice_depth(f32(cell.z) + fog.jitter.z);
    let ray = fog_ray(uv);
    let p = ray.origin + ray.direction * depth;
    let extinction = extinction_at(p);
    let center_ray = fog_ray((vec2f(cell.xy) + 0.5) / vec2f(size.xy));
    let scattering = scattering_at(p, normalize(ray.direction), extinction, center_ray, f32(cell.z));
    let center = center_ray.origin + center_ray.direction * fog_slice_depth(f32(cell.z) + 0.5);
    textureStore(scattering_out, cell, reproject(vec4f(clamp(scattering, vec3f(0), vec3f(65504)), extinction), center));
}

@compute @workgroup_size(8, 8, 1) fn fog_integrate(@builtin(global_invocation_id) cell: vec3u) {
    let size = textureDimensions(scattering_in);
    if any(cell.xy >= size.xy) { return; }
    let metres_per_depth = length(fog_ray((vec2f(cell.xy) + 0.5) / vec2f(size.xy)).direction);
    var radiance = vec3f(0);
    var transmittance = 1.0;
    textureStore(integrated_out, vec3u(cell.xy, 0u), vec4f(radiance, transmittance));
    var start = frame.view.z;
    let depth_ratio = exp(frame.fog_grid.y / f32(size.z));
    for (var z = 0u; z < size.z; z++) {
        let end = start * depth_ratio;
        let distance = (end - start) * metres_per_depth;
        let medium = textureLoad(scattering_in, vec3u(cell.xy, z), 0);
        let thickness = medium.a * distance;
        let transmission = exp(-thickness);
        // The small-thickness limit avoids cancellation and covers zero extinction.
        let weight = select((1.0 - transmission) / medium.a, distance * (1.0 - 0.5 * thickness), thickness < 1e-3);
        radiance += transmittance * weight * medium.rgb;
        transmittance *= transmission;
        textureStore(integrated_out, vec3u(cell.xy, z + 1u), vec4f(min(radiance, vec3f(65504)), transmittance));
        start = end;
    }
}

// CloudNoise.Bake on the GPU: the tiling Perlin-Worley shape volume and the Worley detail volume, with the same hash.
struct NoiseBake {
    size: u32,
    cells: u32,
    shape: u32,
};
@group(0) @binding(60) var<uniform> noise_bake: NoiseBake;
@group(0) @binding(61) var noise_out: texture_storage_3d<rgba8unorm, write>;

fn noise_hash(x: i32, y: i32, z: i32, period: i32) -> u32 {
    // All bake periods are powers of two, so this also wraps negative cell positions.
    let mask = period - 1;
    var h = (u32(x & mask) * 0x9E3779B9u) ^ (u32(y & mask) * 0x85EBCA6Bu) ^ (u32(z & mask) * 0xC2B2AE35u);
    h = (h ^ (h >> 16u)) * 0x7FEB352Du;
    h = (h ^ (h >> 15u)) * 0x846CA68Bu;
    return h ^ (h >> 16u);
}

fn worley(p: vec3f, period: i32) -> f32 {
    let cell = vec3i(floor(p));
    let f = p - vec3f(cell);
    var nearest = 1.0;
    for (var z = -1; z <= 1; z++) {
        for (var y = -1; y <= 1; y++) {
            for (var x = -1; x <= 1; x++) {
                let hash = noise_hash(cell.x + x, cell.y + y, cell.z + z, period);
                let feature = vec3f(f32(hash & 1023u), f32((hash >> 10u) & 1023u), f32((hash >> 20u) & 1023u)) / 1024.0;
                let offset = f - (vec3f(f32(x), f32(y), f32(z)) + feature);
                nearest = min(nearest, dot(offset, offset));
            }
        }
    }
    return 1.0 - sqrt(nearest);
}

fn perlin_corner(cell: vec3i, f: vec3f, i: i32, j: i32, k: i32, period: i32) -> f32 {
    let h = noise_hash(cell.x + i, cell.y + j, cell.z + k, period);
    let d = f - vec3f(f32(i), f32(j), f32(k));
    let u = select(d.x, d.y, h % 3u == 0u);
    let v = select(d.z, d.y, h % 3u == 2u);
    return select(-u, u, (h & 4u) == 0u) + select(-v, v, (h & 8u) == 0u);
}

fn perlin(p: vec3f, period: i32) -> f32 {
    let cell = vec3i(floor(p));
    let f = p - vec3f(cell);
    let t = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    let a = mix(perlin_corner(cell, f, 0, 0, 0, period), perlin_corner(cell, f, 1, 0, 0, period), t.x);
    let b = mix(perlin_corner(cell, f, 0, 1, 0, period), perlin_corner(cell, f, 1, 1, 0, period), t.x);
    let c = mix(perlin_corner(cell, f, 0, 0, 1, period), perlin_corner(cell, f, 1, 0, 1, period), t.x);
    let d = mix(perlin_corner(cell, f, 0, 1, 1, period), perlin_corner(cell, f, 1, 1, 1, period), t.x);
    return mix(mix(a, b, t.y), mix(c, d, t.y), t.z);
}

@compute @workgroup_size(8, 8, 1) fn cloud_noise(@builtin(global_invocation_id) voxel: vec3u) {
    let size = noise_bake.size;
    if any(voxel >= vec3u(size)) { return; }
    let cells = i32(noise_bake.cells);
    let p = (vec3f(voxel) + 0.5) * (f32(cells) / f32(size));
    var noise = worley(p, cells);
    if noise_bake.shape != 0u {
        let broad = 0.58 * perlin(p, cells) + 0.29 * perlin(p * 2.0 + vec3f(3, 5, 7), cells * 2)
            + 0.13 * perlin(p * 4.0 + vec3f(9, 2, 4), cells * 4);
        // Modulate the broad Perlin lobes with Worley cells while keeping the coverage threshold and density scale.
        noise = 0.44 + broad * 0.70 + (noise - 0.48) * 0.20;
    }
    textureStore(noise_out, voxel, vec4f(clamp(noise, 0.0, 1.0)));
}

// Sun shafts and lens flare (sun_mask.frag, god_rays.frag, lens_flare.frag), added to the HDR image before bloom. Both
// read a half-resolution mask of the sun disc; post.extra holds the sun in uv space and the aspect ratio.
fn sun_bright(p: vec2f) -> vec3f {
    // Only the sun disc is far brighter than anything the scene lights, so luminance alone separates it from lit
    // surfaces; geometry in front of it hides it, which is what shapes the shafts.
    let c = post_texel(p);
    return min(c, vec3f(32.0)) * smoothstep(6.0, 14.0, luminance(c));
}

@fragment fn sun_mask(input: PostVaryings) -> @location(0) vec4f {
    // A small gather widens the disc so the shafts are thick enough to read.
    var sum = sun_bright(input.uv);
    for (var i = 0; i < 8; i++) {
        let a = f32(i) * 0.785398;
        let d = vec2f(cos(a), sin(a));
        sum += sun_bright(input.uv + d * vec2f(0.012, 0.012 * 1.78)) + sun_bright(input.uv + d * vec2f(0.03, 0.03 * 1.78));
    }
    return vec4f(sum / 17.0, 1);
}

@fragment fn god_rays(input: PostVaryings) -> @location(0) vec4f {
    // March from this pixel towards the sun, gathering the bright mask on the way: wherever geometry blocks the path
    // the sum drops, leaving shafts.
    let steps = 64;
    let delta = (post.extra.xy - input.uv) * (0.95 / f32(steps));
    var p = input.uv;
    var weight = 1.0;
    var sum = vec3f(0.0);
    for (var i = 0; i < steps; i++) {
        p += delta;
        sum += post_texel(p) * weight;
        weight *= 0.965;
    }
    return vec4f(sum / f32(steps) * post.values.z, 1);
}

fn flare_blob(distance: f32, radius: f32) -> f32 {
    let x = distance / radius;
    return exp(-x * x);
}

@fragment fn lens_flare(input: PostVaryings) -> @location(0) vec4f {
    let aspect = vec2f(post.extra.z, 1.0);
    let p = (input.uv - 0.5) * aspect;
    let sun = (post.extra.xy - 0.5) * aspect;
    // Visibility: how much of the sun is left in the mask, so the flare vanishes behind geometry.
    var visible = 0.0;
    for (var i = 0; i < 5; i++) {
        let a = f32(i) * 1.2566;
        let o = select(vec2f(cos(a), sin(a)) * 0.015, vec2f(0.0), i == 0);
        visible += luminance(post_texel(post.extra.xy + o));
    }
    visible = clamp(visible / 5.0 / 3.0, 0.0, 1.0);
    // Ghosts sit on the line from the sun through the screen centre.
    var color = vec3f(1.0, 0.7, 0.4) * flare_blob(length(p - sun * -0.45), 0.06) * 0.5;
    color += vec3f(0.4, 0.8, 1.0) * flare_blob(length(p - sun * -0.8), 0.11) * 0.25;
    color += vec3f(0.5, 1.0, 0.6) * flare_blob(length(p - sun * 0.35), 0.04) * 0.4;
    color += vec3f(1.0, 0.5, 0.8) * flare_blob(length(p - sun * -1.5), 0.2) * 0.12;
    // Halo: a thin ring around the sun. A square, not pow(x, 2.0), which is undefined for the negative x inside the ring.
    let r = (length(p - sun) - 0.3) / 0.025;
    let ring = exp(-r * r);
    color += vec3f(0.9, 0.85, 1.0) * ring * 0.2;
    return vec4f(color * visible * post.values.z, 1);
}

// Screen-space ambient occlusion and reflections (ScreenSpacePasses.cs, screen_*.frag): half-resolution GTAO and a Hi-Z
// reflection trace over the screen prepass, each filtered against its reprojected history and upsampled bilaterally.
// The matrices are the camera's Vulkan projection, whose NDC Y runs down like texture rows, so uv math matches desktop.
struct ScreenSpace {
    projection: mat4x4f,
    inverse_projection: mat4x4f,
    previous_clip_from_view: mat4x4f,
    parameters: vec4f,      // AO radius, SSR distance, SSR thickness, AO strength
    temporal: vec4f,        // valid AO history, valid SSR history, frame sequence, near plane
    reflection_fade: vec4f, // edge width, roughness fade start and end
};
@group(0) @binding(90) var<uniform> screen: ScreenSpace;
@group(0) @binding(91) var depth_image: texture_depth_2d;
@group(0) @binding(92) var previous_depth: texture_depth_2d;
@group(0) @binding(93) var roughness_image: texture_2d<f32>;
@group(0) @binding(94) var depth_bounds: texture_2d<f32>;
@group(0) @binding(95) var previous_hdr: texture_2d<f32>;
@group(0) @binding(96) var raw_effect: texture_2d<f32>;
@group(0) @binding(97) var previous_effect: texture_2d<f32>;
@group(0) @binding(98) var screen_linear: sampler;
@group(0) @binding(100) var reduce_depth: texture_depth_2d;
@group(0) @binding(101) var reduce_source: texture_2d<f32>;
// 0 for ambient occlusion, 1 for premultiplied reflections (the effect constant of screen_filter.frag and
// screen_upsample.frag).
override screen_effect: u32 = 0u;

fn on_screen(uv: vec2f) -> bool { return all(uv >= vec2f(0)) && all(uv < vec2f(1)); }

fn full_pixel(uv: vec2f) -> vec2i {
    let size = vec2i(textureDimensions(depth_image));
    return clamp(vec2i(uv * vec2f(size)), vec2i(0), size - 1);
}

fn full_uv(pixel: vec2i) -> vec2f { return (vec2f(pixel) + 0.5) / vec2f(textureDimensions(depth_image)); }
fn depth_at(pixel: vec2i) -> f32 { return textureLoad(depth_image, pixel, 0); }

fn view_position(uv: vec2f, depth: f32) -> vec3f {
    let point = screen.inverse_projection * vec4f(uv * 2.0 - 1.0, depth, 1.0);
    return point.xyz / point.w;
}

fn view_depth(depth: f32) -> f32 { return screen.projection[3][2] / (depth + screen.projection[2][2]); }

fn view_normal(pixel: vec2i, depth: f32, point: vec3f) -> vec3f {
    let size = vec2i(textureDimensions(depth_image));
    let left = max(pixel - vec2i(1, 0), vec2i(0));
    let right = min(pixel + vec2i(1, 0), size - 1);
    let top = max(pixel - vec2i(0, 1), vec2i(0));
    let bottom = min(pixel + vec2i(0, 1), size - 1);
    let zl = depth_at(left);
    let zr = depth_at(right);
    let zt = depth_at(top);
    let zb = depth_at(bottom);
    // Choose the neighbour most likely to lie on the same surface, including at the screen boundary.
    var dx = view_position(full_uv(right), zr) - point;
    if pixel.x == right.x || (pixel.x > 0 && abs(zl - depth) < abs(zr - depth)) { dx = point - view_position(full_uv(left), zl); }
    var dy = view_position(full_uv(bottom), zb) - point;
    if pixel.y == bottom.y || (pixel.y > 0 && abs(zt - depth) < abs(zb - depth)) { dy = point - view_position(full_uv(top), zt); }
    let n = cross(dy, dx);
    if dot(n, n) < 1e-20 { return normalize(-point); }
    return normalize(select(n, -n, dot(n, point) > 0.0));
}

// The previous frame's uv of a view-space point, where the previous depth agrees that the same surface was there.
fn previous_surface(point: vec3f, previous_uv: ptr<function, vec2f>) -> bool {
    let clip = screen.previous_clip_from_view * vec4f(point, 1.0);
    if clip.w <= 0.0 || clip.z < 0.0 || clip.z > clip.w { return false; }
    *previous_uv = clip.xy / clip.w * 0.5 + 0.5;
    if !on_screen(*previous_uv) { return false; }
    let size = vec2i(textureDimensions(previous_depth));
    let depth = textureLoad(previous_depth, clamp(vec2i(*previous_uv * vec2f(size)), vec2i(0), size - 1), 0);
    return depth < 1.0 && abs(view_depth(depth) - clip.w) < max(0.035, 0.015 * clip.w);
}

fn surface_weight(center: vec3f, normal: vec3f, sample_point: vec3f) -> f32 {
    let delta = sample_point - center;
    // The local tangent plane lets a sloping surface interpolate while rejecting silhouette crossings.
    let plane_error = abs(dot(delta, normal)) / max(0.015, 0.006 * -center.z);
    let depth_error = abs(delta.z) / max(0.1, 0.05 * -center.z);
    return exp2(-4.0 * plane_error - depth_error);
}

fn horizon_integral(h: f32, n: f32) -> f32 {
    return 0.25 * (cos(n) + 2.0 * h * sin(n) - cos(2.0 * h - n));
}

// screen_gtao.frag: three slices of four steps per side, with the analytic cosine-weighted integral.
@fragment fn screen_gtao(input: PostVaryings) -> @location(0) vec4f {
    let pixel = full_pixel(input.uv);
    let depth = depth_at(pixel);
    if depth >= 1.0 { return vec4f(1); }
    let center_uv = full_uv(pixel);
    let point = view_position(center_uv, depth);
    let normal = view_normal(pixel, depth, point);
    let to_eye = normalize(-point);
    let pixel_size = 1.0 / vec2f(textureDimensions(depth_image));
    let radius = screen.parameters.x;
    let pixel_radius = min(96.0, radius * abs(screen.projection[1][1]) / (-2.0 * point.z * pixel_size.y));
    if pixel_radius < 1.0 { return vec4f(1); }

    // The spatial pattern and rotation depend only on integer pixel and frame indices.
    let noise = fract(dot(vec2f(pixel & vec2i(3)), vec2f(0.5, 0.25)));
    let rotation = PI * fract(noise + screen.temporal.z * 0.61803398875);
    var result = 0.0;
    let slices = 3;
    let steps = 4;
    for (var slice = 0; slice < slices; slice++) {
        let angle = rotation + f32(slice) * PI / f32(slices);
        let direction = vec2f(cos(angle), sin(angle)) * pixel_size;
        var tangent = view_position(center_uv + direction, depth) - point;
        tangent = normalize(tangent - dot(tangent, to_eye) * to_eye);
        let projected_normal = vec2f(dot(normal, to_eye), dot(normal, tangent));
        let projected_length = length(projected_normal);
        if projected_length < 1e-4 { continue; }
        let n = atan2(projected_normal.y, max(projected_normal.x, 0.0));
        var horizon = vec2f(-1.0);
        for (var side = 0; side < 2; side++) {
            for (var tap_step = 0; tap_step < steps; tap_step++) {
                let f = (f32(tap_step) + 0.5 + 0.4 * (noise - 0.5)) / f32(steps);
                let offset = max(1.0, pixel_radius * f * f);
                let sample_uv = center_uv + direction * offset * select(1.0, -1.0, side == 0);
                if !on_screen(sample_uv) { continue; }
                let tap = full_pixel(sample_uv);
                let tap_depth = depth_at(tap);
                if tap_depth >= 1.0 { continue; }
                let delta = view_position(full_uv(tap), tap_depth) - point;
                let distance = length(delta);
                if distance < 1e-4 || distance >= radius { continue; }
                // Thin foreground surfaces stop occluding as they approach the radius.
                let falloff = 1.0 - smoothstep(0.35 * radius, radius, distance);
                horizon[side] = max(horizon[side], mix(-1.0, dot(delta / distance, to_eye), falloff));
            }
        }
        let h0 = max(-acos(clamp(horizon.x, -1.0, 1.0)), n - 0.5 * PI);
        let h1 = min(acos(clamp(horizon.y, -1.0, 1.0)), n + 0.5 * PI);
        result += projected_length * (horizon_integral(h0, n) + horizon_integral(h1, n));
    }
    return vec4f(clamp(result / f32(slices), 0.0, 1.0));
}

fn project_view(p: vec3f) -> vec3f {
    let clip = screen.projection * vec4f(p, 1.0);
    return vec3f(clip.xy / clip.w * 0.5 + 0.5, clip.z / clip.w);
}

fn edge_fade(p: vec2f) -> f32 {
    let edge = min(p, 1.0 - p);
    return smoothstep(0.0, screen.reflection_fade.x, min(edge.x, edge.y));
}

struct TraceHit {
    found: bool,
    uv: vec2f,
    travel: f32,
};

// The Hi-Z trace of screen_reflections.frag. NDC depth is affine along the projected line: traverse cell boundaries in
// that space and use view depth for the thickness test. Level -1 is the full-resolution prepass depth.
fn trace_reflection(origin: vec3f, to: vec3f, ray: vec3f) -> TraceHit {
    var result = TraceHit(false, vec2f(0), 0.0);
    let start = project_view(origin);
    let delta = project_view(to) - start;
    let pixels = length(delta.xy * vec2f(textureDimensions(depth_image)));
    if pixels <= 2.0 { return result; }
    let epsilon = 0.001 / pixels;
    var t = 1.5 / pixels;
    let max_level = min(5, i32(textureNumLevels(depth_bounds)) - 1);
    var level = min(1, max_level);
    let inverse_direction = vec2f(select(1e20, 1.0 / delta.x, abs(delta.x) > 1e-8), select(1e20, 1.0 / delta.y, abs(delta.y) > 1e-8));
    for (var i = 0; i < 96 && t < 1.0; i++) {
        let current = start + delta * t;
        if !on_screen(current.xy) || current.z < 0.0 || current.z >= 1.0 { break; }
        var size = vec2i(textureDimensions(depth_image));
        if level >= 0 { size = vec2i(textureDimensions(depth_bounds, level)); }
        let cell = min(vec2i(current.xy * vec2f(size)), size - 1);
        let boundary = (vec2f(cell) + step(vec2f(0.0), delta.xy)) / vec2f(size);
        var cell_exit = (boundary - start.xy) * inverse_direction;
        if abs(delta.x) <= 1e-8 { cell_exit.x = 1.0; }
        if abs(delta.y) <= 1e-8 { cell_exit.y = 1.0; }
        let exit_t = min(max(min(cell_exit.x, cell_exit.y), t + epsilon), 1.0);
        let exit_z = min(start.z + delta.z * exit_t, 1.0);
        let min_ray_depth = view_depth(min(current.z, exit_z));
        let max_ray_depth = view_depth(max(current.z, exit_z));
        let thickness = screen.parameters.z + 0.003 * min_ray_depth;
        var scene = vec2f(depth_at(cell));
        if level >= 0 { scene = textureLoad(depth_bounds, cell, level).rg; }
        let intersects = scene.x < 1.0 && view_depth(scene.x) <= max_ray_depth && view_depth(scene.y) + thickness >= min_ray_depth;
        if intersects && level >= 0 {
            level--;
            continue;
        }
        if intersects {
            var candidate_t = t;
            if abs(delta.z) > 1e-7 { candidate_t = clamp((scene.x - start.z) / delta.z, t, exit_t); }
            let candidate = start + delta * candidate_t;
            let penetration = view_depth(candidate.z) - view_depth(scene.x);
            let hit_target = view_position(full_uv(cell), scene.x);
            let normal = view_normal(cell, scene.x, hit_target);
            if penetration >= -0.001 && penetration < thickness && dot(normal, ray) < -0.05 {
                return TraceHit(true, full_uv(cell), candidate_t * pixels);
            }
        }
        t = exit_t + epsilon;
        level = min(level + 1, max_level);
    }
    return result;
}

// screen_reflections.frag: the reflected ray traced through the Hi-Z depth, then the previous frame's HDR image where
// it lands, blurred by a cone that widens with roughness and distance. Premultiplied by the confidence.
@fragment fn screen_reflections(input: PostVaryings) -> @location(0) vec4f {
    if screen.temporal.y == 0.0 { return vec4f(0); }
    let pixel = full_pixel(input.uv);
    let depth = depth_at(pixel);
    if depth >= 1.0 { return vec4f(0); }
    let roughness = textureLoad(roughness_image, pixel, 0).r;
    var confidence = 1.0 - smoothstep(screen.reflection_fade.y, screen.reflection_fade.z, roughness);
    if confidence <= 0.0 { return vec4f(0); }

    let p = view_position(full_uv(pixel), depth);
    let n = view_normal(pixel, depth, p);
    let ray = reflect(normalize(p), n);
    let origin = p + n * max(0.015, -p.z * 0.001);
    var distance = screen.parameters.y;
    if ray.z > 0.0 { distance = min(distance, (-screen.temporal.w * 1.01 - origin.z) / ray.z); }
    if distance <= 0.0 { return vec4f(0); }
    let hit = trace_reflection(origin, origin + ray * distance, ray);
    if !hit.found { return vec4f(0); }

    let hit_point = view_position(hit.uv, depth_at(full_pixel(hit.uv)));
    var source_uv: vec2f;
    if !previous_surface(hit_point, &source_uv) { return vec4f(0); }
    confidence *= edge_fade(input.uv) * edge_fade(hit.uv) * edge_fade(source_uv);
    confidence *= 1.0 - smoothstep(0.75, 1.0, length(hit_point - origin) / screen.parameters.y);
    let cone_radius = 0.5 * roughness * roughness * hit.travel;
    let lod = log2(max(1.0, cone_radius));
    return vec4f(textureSampleLevel(previous_hdr, screen_linear, source_uv, lod).rgb * confidence, confidence);
}

// screen_filter.frag: a 3 x 3 surface-aware blur of the raw half-resolution effect, blended with its reprojected history
// clamped to the neighbourhood.
@fragment fn screen_filter(input: PostVaryings) -> @location(0) vec4f {
    let empty = select(vec4f(0.0), vec4f(1.0), screen_effect == 0u);
    let pixel = full_pixel(input.uv);
    let depth = depth_at(pixel);
    if depth >= 1.0 { return empty; }
    let point = view_position(full_uv(pixel), depth);
    let normal = view_normal(pixel, depth, point);
    let size = vec2i(textureDimensions(raw_effect));
    let center = vec2i(input.clip.xy);
    let current = textureLoad(raw_effect, center, 0);
    var low = current;
    var high = current;
    var sum = current;
    var total = 1.0;
    for (var y = -1; y <= 1; y++) {
        for (var x = -1; x <= 1; x++) {
            if x == 0 && y == 0 { continue; }
            let tap = clamp(center + vec2i(x, y), vec2i(0), size - 1);
            let tap_pixel = full_pixel((vec2f(tap) + 0.5) / vec2f(size));
            let tap_depth = depth_at(tap_pixel);
            if tap_depth >= 1.0 { continue; }
            var weight = surface_weight(point, normal, view_position(full_uv(tap_pixel), tap_depth));
            let value = textureLoad(raw_effect, tap, 0);
            weight *= select(0.25, 0.65, screen_effect == 0u);
            sum += value * weight;
            total += weight;
            if weight > 0.04 {
                low = min(low, value);
                high = max(high, value);
            }
        }
    }

    let filtered = sum / total;
    var old_uv: vec2f;
    let valid = select(screen.temporal.y, screen.temporal.x, screen_effect == 0u);
    if valid > 0.0 && previous_surface(point, &old_uv) {
        let old_tap = vec2i(old_uv * vec2f(size));
        // Validate the actual full-depth texel represented by the half-resolution history.
        let previous_size = vec2i(textureDimensions(previous_depth));
        let old_pixel = clamp(vec2i((vec2f(old_tap) + 0.5) / vec2f(size) * vec2f(previous_size)), vec2i(0), previous_size - 1);
        let old_depth = textureLoad(previous_depth, old_pixel, 0);
        let old_clip = screen.previous_clip_from_view * vec4f(point, 1.0);
        if old_depth >= 1.0 || abs(view_depth(old_depth) - old_clip.w) > max(0.035, 0.02 * old_clip.w) { return filtered; }
        let history = textureLoad(previous_effect, old_tap, 0);
        let margin = select(max((high - low) * 0.1, vec4f(0.003)), vec4f(0.025), screen_effect == 0u);
        if screen_effect == 1u && high.a <= 0.001 { return filtered; }
        return mix(filtered, clamp(history, low - margin, high + margin), select(0.65, 0.85, screen_effect == 0u));
    }
    return filtered;
}

// screen_upsample.frag: the half-resolution result weighted bilinearly and by the surface it came origin.
@fragment fn screen_upsample(input: PostVaryings) -> @location(0) vec4f {
    let empty = select(vec4f(0.0), vec4f(1.0), screen_effect == 0u);
    let pixel = vec2i(input.clip.xy);
    let depth = depth_at(pixel);
    if depth >= 1.0 { return empty; }
    let center = view_position(input.uv, depth);
    let normal = view_normal(pixel, depth, center);
    let size = vec2i(textureDimensions(raw_effect));
    let half_pixel = input.uv * vec2f(size) - 0.5;
    let origin = vec2i(floor(half_pixel));
    var sum = vec4f(0.0);
    var total = 0.0;
    for (var y = 0; y <= 1; y++) {
        for (var x = 0; x <= 1; x++) {
            let sample_pixel = origin + vec2i(x, y);
            let tap = clamp(sample_pixel, vec2i(0), size - 1);
            let tap_pixel = full_pixel((vec2f(tap) + 0.5) / vec2f(size));
            let tap_depth = depth_at(tap_pixel);
            if tap_depth >= 1.0 { continue; }
            let bilinear = 1.0 - abs(vec2f(sample_pixel) - half_pixel);
            let weight = bilinear.x * bilinear.y * surface_weight(center, normal, view_position(full_uv(tap_pixel), tap_depth));
            sum += textureLoad(raw_effect, tap, 0) * weight;
            total += weight;
        }
    }
    if total > 0.01 { return sum / total; }
    return empty;
}

// screen_reduce.frag: depth bounds (nearest, farthest) per cell for the Hi-Z trace, origin the prepass depth or the level
// above, and an area-weighted mip of the HDR history for blurred reflections.
fn reduce_footprint(pixel: vec2i, size: vec2i) -> vec4i {
    let cells = max(size / 2, vec2i(1));
    return vec4i(pixel * size / cells, ((pixel + 1) * size + cells - 1) / cells);
}

@fragment fn hiz_base(input: PostVaryings) -> @location(0) vec4f {
    let span = reduce_footprint(vec2i(input.clip.xy), vec2i(textureDimensions(reduce_depth)));
    var bounds = vec2f(1.0, 0.0);
    for (var y = span.y; y < span.w; y++) {
        for (var x = span.x; x < span.z; x++) {
            let value = textureLoad(reduce_depth, vec2i(x, y), 0);
            bounds = vec2f(min(bounds.x, value), max(bounds.y, value));
        }
    }
    return vec4f(bounds, 0, 0);
}

@fragment fn hiz_reduce(input: PostVaryings) -> @location(0) vec4f {
    let span = reduce_footprint(vec2i(input.clip.xy), vec2i(textureDimensions(reduce_source)));
    var bounds = vec2f(1.0, 0.0);
    for (var y = span.y; y < span.w; y++) {
        for (var x = span.x; x < span.z; x++) {
            let value = textureLoad(reduce_source, vec2i(x, y), 0).rg;
            bounds = vec2f(min(bounds.x, value.x), max(bounds.y, value.y));
        }
    }
    return vec4f(bounds, 0, 0);
}

// screen_reduce.frag's HDR copy: reflections light the next frame's HDR from this base level, so it stays in the finite
// half-float range and one overflowing pixel cannot feed back through every surface that reflects it.
@fragment fn hdr_copy(input: PostVaryings) -> @location(0) vec4f {
    return clamp(textureLoad(reduce_source, vec2i(input.clip.xy), 0), vec4f(0.0), vec4f(65504.0));
}

@fragment fn hdr_reduce(input: PostVaryings) -> @location(0) vec4f {
    let pixel = vec2i(input.clip.xy);
    let size = vec2i(textureDimensions(reduce_source));
    let cells = max(size / 2, vec2i(1));
    let span = reduce_footprint(pixel, size);
    // Area weighting for odd dimensions, where a source texel can straddle two cells.
    let begin = vec2f(pixel * size) / vec2f(cells);
    let end = vec2f((pixel + 1) * size) / vec2f(cells);
    var color = vec4f(0.0);
    var total = 0.0;
    for (var y = span.y; y < span.w; y++) {
        for (var x = span.x; x < span.z; x++) {
            let overlap = min(end, vec2f(f32(x + 1), f32(y + 1))) - max(begin, vec2f(f32(x), f32(y)));
            let weight = overlap.x * overlap.y;
            total += weight;
            color += textureLoad(reduce_source, vec2i(x, y), 0) * weight;
        }
    }
    return color / total;
}

// World text (world_text.vert/.frag): instanced SDF glyph quads in the HDR scene, with exponential fog toward the horizon.
struct WorldTextStyle {
    fog_and_spread: vec4f, // x = fog density in inverse metres (toward the sky horizon), y = distance range in texels
};
@group(1) @binding(110) var<uniform> world_text: WorldTextStyle;
@group(1) @binding(111) var world_text_atlas: texture_2d<f32>;
@group(1) @binding(112) var world_text_sampler: sampler;

struct GlyphInstance {
    @location(0) origin: vec4f,
    @location(1) across: vec4f,
    @location(2) down: vec4f,
    @location(3) rect: vec4f,
    @location(4) color: vec4f,
    @location(5) outline: vec4f,
    @location(6) shadow: vec4f,
    @location(7) style: vec4f,
};
struct GlyphVaryings {
    @builtin(position) clip: vec4f,
    @location(0) uv: vec2f,
    @location(1) position: vec3f,
    @location(2) @interpolate(flat) rect: vec4f,
    @location(3) @interpolate(flat) color: vec4f,
    @location(4) @interpolate(flat) outline: vec4f,
    @location(5) @interpolate(flat) shadow: vec4f,
    @location(6) @interpolate(flat) style: vec3f,
};

@vertex fn world_text_vertex(@builtin(vertex_index) vertex: u32, glyph: GlyphInstance) -> GlyphVaryings {
    var corners = array<vec2f, 6>(vec2f(0, 0), vec2f(0, 1), vec2f(1, 0), vec2f(1, 0), vec2f(0, 1), vec2f(1, 1));
    let corner = corners[vertex];
    var out: GlyphVaryings;
    out.position = glyph.origin.xyz + corner.x * glyph.across.xyz + corner.y * glyph.down.xyz;
    out.clip = frame.view_projection * vec4f(out.position, 1.0);
    out.uv = mix(glyph.rect.xy, glyph.rect.zw, corner);
    out.rect = glyph.rect;
    out.color = glyph.color;
    out.outline = glyph.outline;
    out.shadow = glyph.shadow;
    out.style = glyph.style.xyz;
    return out;
}

fn glyph_distance(uv: vec2f, rect: vec4f, texel: vec2f) -> f32 {
    let clamped = clamp(uv, rect.xy + 0.5 * texel, rect.zw - 0.5 * texel);
    return (textureSampleLevel(world_text_atlas, world_text_sampler, clamped, 0.0).r - 0.5) * (2.0 * world_text.fog_and_spread.y);
}

fn glyph_layer(rgba: vec4f, coverage: f32) -> vec4f {
    let alpha = rgba.a * coverage;
    return vec4f(rgba.rgb * alpha, alpha);
}

@fragment fn world_text_fragment(input: GlyphVaryings) -> @location(0) vec4f {
    if shows_data() && debug_view() != DEBUG_UNLIT { discard; }
    let texel = 1.0 / vec2f(textureDimensions(world_text_atlas));
    let distance = glyph_distance(input.uv, input.rect, texel);
    let edge = clamp(0.5 * fwidth(distance), 0.02, 2.0);
    // Sampled in uniform control flow: the shadow's weight, not a branch, drops it when its colour is clear.
    let shadow_distance = glyph_distance(input.uv - input.style.yz * texel, input.rect, texel);
    let softness = max(edge, 0.75);
    var result = select(vec4f(0.0), glyph_layer(input.shadow, smoothstep(-softness, softness, shadow_distance)),
        input.shadow.a > 0.0);

    let fill_coverage = smoothstep(-edge, edge, distance);
    // The outline occupies the band outside the fill contour. Combine their disjoint coverages, then composite the
    // result over the shadow.
    let outline_coverage = smoothstep(-edge, edge, distance + input.style.x) - fill_coverage;
    let face = glyph_layer(input.color, fill_coverage) + glyph_layer(input.outline, outline_coverage);
    result = face + result * (1.0 - face.a);

    let fog = 1.0 - exp(-world_text.fog_and_spread.x * length(input.position - frame.eye_count.xyz));
    let rgb = result.rgb / max(result.a, 1e-6);
    return vec4f(mix(rgb, frame.horizon.rgb, fog), result.a);
}
