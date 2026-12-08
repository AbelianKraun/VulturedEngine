// The layout of GpuLight (LightPacking.cs), as surface_lighting.glsl reads it on desktop.
struct Light {
    position_range: vec4f,  // xyz = position, w = range
    color_offset: vec4f,    // rgb = colour, w = spot angle offset
    direction_scale: vec4f, // xyz = direction the light travels (rect: its normal), w = spot angle scale (0 for point lights)
    extra: vec4f,           // x = kind (0 point or spot, 1 rectangle), y = image layer or -1, z = cube layer or -1, w = rect two-sided
    axis_a: vec4f,          // spot: cookie x axis / tan(outer angle); rect: right half-extent
    axis_b: vec4f,          // spot: cookie y axis / tan(outer angle); rect: up half-extent
};
struct Frame {
    view_projection: mat4x4f,
    inverse_view_projection: mat4x4f,
    sun_projection: mat4x4f,
    eye_count: vec4f,
    sun_direction: vec4f,
    sun_color: vec4f,
    horizon: vec4f,
    zenith: vec4f,
    ground: vec4f,
    view: vec4f,     // viewport width and height in pixels, near plane
    fog_grid: vec4f, // fog slices (0 without fog), log(far / near)
    weather_projection: mat4x4f, // the precipitation occlusion map, looking straight down
    weather: vec4f,         // rain, snow, wetness, snow cover
    weather_volume: vec4f,  // map top Y and depth range
    weather_drift: vec4f,   // xy = integrated wind, z = cloud noise scale (0 without weather), w = cloud darkness
    lightning: vec4f,       // strike position, flash intensity
    cloud_shape: vec4f,     // coverage, density, slab bottom altitude, slab thickness
    cloud_wind: vec4f,      // xy = wind velocity in m/s, z = seconds
    lights: array<Light, 16>,
};
struct DrawData {
    world: mat4x4f,
    normals: mat4x4f,
    base_color: vec4f,
    surface: vec4f,
    emissive_occlusion: vec4f,
};
struct VertexData {
    @location(0) position: vec3f,
    @location(1) normal: vec3f,
    @location(2) uv: vec2f,
    @location(3) tangent: vec4f,
    @location(4) joints: vec4u,
    @location(5) weights: vec4f,
};
struct Varyings {
    @builtin(position) clip: vec4f,
    @location(0) position: vec3f,
    @location(1) normal: vec3f,
    @location(2) uv: vec2f,
    @location(3) tangent: vec4f,
};
struct ShadowVaryings {
    @builtin(position) clip: vec4f,
    @location(0) uv: vec2f,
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
    wind_time: vec4f,     // noise velocity in xyz, simulation seconds in w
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
@group(0) @binding(8) var ltc_table: texture_2d_array<f32>;
@group(0) @binding(9) var ltc_sampler: sampler;
@group(0) @binding(16) var weather_depth: texture_depth_2d;
// CloudNoise: the tiling Perlin-Worley shape volume and the Worley detail volume, baked once by cloud_noise.
@group(0) @binding(3) var cloud_noise_sampler: sampler;
@group(0) @binding(18) var cloud_shape_noise: texture_3d<f32>;
@group(0) @binding(19) var cloud_detail_noise: texture_3d<f32>;
@group(1) @binding(0) var<uniform> instance: DrawData;
@group(1) @binding(1) var albedo_map: texture_2d<f32>;
@group(1) @binding(2) var normal_map: texture_2d<f32>;
@group(1) @binding(3) var metallic_roughness_map: texture_2d<f32>;
@group(1) @binding(4) var occlusion_map: texture_2d<f32>;
@group(1) @binding(5) var emissive_map: texture_2d<f32>;
@group(1) @binding(6) var surface_sampler: sampler;
@group(1) @binding(7) var<storage, read> palette: array<mat4x4f>;
@group(1) @binding(10) var scattering_out: texture_storage_3d<rgba16float, write>;
@group(1) @binding(11) var scattering_history: texture_3d<f32>;
@group(1) @binding(12) var<uniform> fog: Fog;
@group(1) @binding(13) var history_sampler: sampler;
@group(1) @binding(14) var scattering_in: texture_3d<f32>;
@group(1) @binding(15) var integrated_out: texture_storage_3d<rgba16float, write>;

const PI = 3.14159265;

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

@vertex fn vertex_main(input: VertexData) -> Varyings {
    let skin = skinning(input);
    let world = instance.world * skin * vec4f(input.position, 1);
    let basis = mat3x3f(skin[0].xyz, skin[1].xyz, skin[2].xyz);
    let cofactors = mat3x3f(cross(basis[1], basis[2]), cross(basis[2], basis[0]), cross(basis[0], basis[1]));
    let orientation = select(-1.0, 1.0, determinant(basis) >= 0);
    let n = (instance.normals * vec4f(cofactors * input.normal * orientation, 0)).xyz;
    let t = (instance.world * skin * vec4f(input.tangent.xyz, 0)).xyz;
    let sign = select(-1.0, 1.0, determinant(instance.world) >= 0);
    return Varyings(frame.view_projection * world, world.xyz, n, input.uv, vec4f(t, input.tangent.w * sign * orientation));
}

@vertex fn shadow_vertex(input: VertexData) -> ShadowVaryings {
    let world = instance.world * skinning(input) * vec4f(input.position, 1);
    return ShadowVaryings(frame.sun_projection * world, input.uv);
}

// The precipitation occlusion map: opaque geometry seen from above the camera (RecordWeatherDepth in Renderer.Weather.cs).
@vertex fn weather_vertex(input: VertexData) -> ShadowVaryings {
    let world = instance.world * skinning(input) * vec4f(input.position, 1);
    return ShadowVaryings(frame.weather_projection * world, input.uv);
}

@fragment fn shadow_fragment(input: ShadowVaryings) {
    let alpha = textureSample(albedo_map, surface_sampler, input.uv).a * instance.base_color.a;
    if alpha < instance.surface.z { discard; }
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

// Inverse-square falloff windowed to reach exactly zero at the range, times the spot cone's smooth edge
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
    return window * window * cone * cone / max(distance_squared, 1e-4);
}

// The cookie projected through the cone as by a camera with a field of view of twice the outer angle. Row 0 is the top.
fn spot_cookie_uv(light: Light, position: vec3f) -> vec2f {
    let from_light = position - light.position_range.xyz;
    let depth = max(dot(from_light, light.direction_scale.xyz), 1e-4);
    let p = vec2f(dot(from_light, light.axis_a.xyz), dot(from_light, light.axis_b.xyz)) / depth;
    return vec2f(0.5 + 0.5 * p.x, 0.5 - 0.5 * p.y);
}

// The cookie's colour at a surface point. The derivatives of the world position pick the mip.
fn light_cookie(light: Light, position: vec3f, dpdx_world: vec3f, dpdy_world: vec3f) -> vec3f {
    if light.extra.y < 0.0 { return vec3f(1); }
    let uv = spot_cookie_uv(light, position);
    let ddx = spot_cookie_uv(light, position + dpdx_world) - uv;
    let ddy = spot_cookie_uv(light, position + dpdy_world) - uv;
    return textureSampleGrad(light_images, light_sampler, uv, i32(light.extra.y), ddx, ddy).rgb;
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

fn rect_light(light: Light, p: vec3f, n: vec3f, v: vec3f, albedo: vec3f, metallic: f32, roughness: f32) -> vec3f {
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
    let f0 = mix(vec3f(0.04), albedo, metallic);
    let specular = (f0 * magnitude.x + (1.0 - f0) * magnitude.y) * specular_form.form * specular_tint;
    let fresnel = f0 + (1.0 - f0) * pow(1.0 - nv, 5.0);
    let diffuse = (1.0 - fresnel) * (1.0 - metallic) * albedo * diffuse_form.form * diffuse_tint;
    return light.color_offset.rgb * window * (specular + diffuse);
}

fn shadow(position: vec3f, normal: vec3f, light: vec3f) -> f32 {
    if frame.sun_direction.w == 0 { return 1; }
    let clip = frame.sun_projection * vec4f(position, 1);
    let uv = clip.xy * vec2f(0.5, -0.5) + 0.5;
    if any(uv <= vec2f(0)) || any(uv >= vec2f(1)) || clip.z < 0 || clip.z > 1 { return 1; }
    let texel = 1.0 / vec2f(textureDimensions(shadow_map));
    let bias = max(0.00025, 0.001 * (1.0 - dot(normal, light)));
    var visibility = 0.0;
    for (var y = -1; y <= 1; y++) {
        for (var x = -1; x <= 1; x++) {
            visibility += textureSampleCompareLevel(shadow_map, shadow_sampler, uv + vec2f(f32(x), f32(y)) * texel, clip.z - bias);
        }
    }
    let edge = min(min(uv.x, uv.y), min(1.0 - uv.x, 1.0 - uv.y));
    return mix(1.0, visibility / 9.0, smoothstep(0.0, 0.045, edge));
}

// The froxel grid (fog_grid.glsl): exponential slices between the near and far planes.
fn fog_slice_depth(slice: f32) -> f32 {
    return frame.view.z * exp(frame.fog_grid.y * slice / max(frame.fog_grid.x, 1.0));
}

fn fog_slice_coordinate(depth: f32, near: f32, log_depth_range: f32) -> f32 {
    return log(max(depth, near) / near) * (frame.fog_grid.x / log_depth_range);
}

// Froxel and screen coordinates start at the top left, as fragment positions do; WebGPU NDC has Y up.
fn fog_ray(uv: vec2f) -> vec3f {
    let p = frame.inverse_view_projection * vec4f(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, 0.0, 1.0);
    return (p.xyz / p.w - frame.eye_count.xyz) / frame.view.z;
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

fn weather_sky_exposure(world: vec3f, tolerance: f32) -> f32 {
    let uvz = weather_coordinates(world);
    if any(uvz < vec3f(0)) || any(uvz > vec3f(1)) { return 1.0; }
    let blocker = weather_depth_at(uvz.xy);
    return 1.0 - smoothstep(tolerance, tolerance + 0.10, (uvz.z - blocker) * frame.weather_volume.y);
}

fn weather_noise_hash(p: vec2f) -> f32 {
    return fract(sin(dot(p, vec2f(127.1, 311.7))) * 43758.5453);
}

fn weather_noise(p: vec2f) -> f32 {
    let cell = floor(p);
    var f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(weather_noise_hash(cell), weather_noise_hash(cell + vec2f(1, 0)), f.x),
        mix(weather_noise_hash(cell + vec2f(0, 1)), weather_noise_hash(cell + 1.0), f.x), f.y);
}

struct WeatheredSurface {
    n: vec3f,
    albedo: vec3f,
    metallic: f32,
    roughness: f32,
};

// Wet, puddled and snowy surfaces where the sky reaches them (weatherSurface in surface_lighting.glsl).
fn weather_surface(position: vec3f, geometric_normal: vec3f, input: WeatheredSurface) -> WeatheredSurface {
    var s = input;
    if frame.weather.z <= 0.0 && frame.weather.w <= 0.0 { return s; }
    let tolerance = 0.08 + 0.18 * (1.0 - abs(geometric_normal.y));
    let exposed = weather_sky_exposure(position, tolerance);
    if exposed <= 0.0 { return s; }
    let p = position.xz;
    let grain = weather_noise(p * 1.43) * 0.74 + weather_noise(p * 5.2) * 0.26;
    let wet = frame.weather.z * exposed * smoothstep(-0.15, 0.58, geometric_normal.y);
    let puddle = wet * smoothstep(0.982, 0.999, geometric_normal.y) * smoothstep(0.52, 0.73, grain);
    s.albedo *= 1.0 - 0.36 * wet - 0.24 * puddle;
    s.roughness = mix(s.roughness, max(0.09, s.roughness * 0.42), wet);
    s.roughness = mix(s.roughness, 0.055, puddle);
    if puddle > 0.0 && frame.weather.x > 0.0 {
        let tile = floor(p * 2.5);
        let seed = weather_noise_hash(tile);
        let local = fract(p * 2.5) - 0.5 - vec2f(seed - 0.5, weather_noise_hash(tile + 2.0) - 0.5) * 0.36;
        let radius = length(local);
        let age = fract(frame.cloud_wind.z * (0.8 + seed) + seed * 13.0);
        let ring = sin((radius - age * 0.57) * 44.0) * (1.0 - smoothstep(0.0, 0.16, abs(radius - age * 0.57)));
        let ripple = ring * (1.0 - age) * (1.0 - smoothstep(0.25, 0.5, length(fract(p * 2.5) - 0.5)));
        s.n = normalize(mix(s.n, geometric_normal, puddle * 0.8) +
            vec3f(local.x, 0, local.y) / max(radius, 0.01) * (0.09 * ripple * puddle * frame.weather.x));
    }
    let snow = frame.weather.w * exposed * smoothstep(0.48, 0.87, geometric_normal.y)
        * smoothstep(0.10, 0.67, grain + frame.weather.w * 0.24);
    s.albedo = mix(s.albedo, vec3f(0.78, 0.86, 0.95), snow);
    s.metallic = mix(s.metallic, 0.0, snow);
    s.roughness = mix(s.roughness, 0.82, snow);
    s.n = normalize(mix(s.n, geometric_normal, snow * 0.75));
    return s;
}

// The wet masks around water (WaterSettings.WetShore): the DecalMask branch of applyDecals in decal_surface.glsl.
struct WetMask {
    world_to_box: mat4x4f,
    tint: vec4f,
    surface: vec4f, // blend, height below which the ground is soaked (-0.5 bottom to 0.5 top), roughness, metallic
    fade: vec4f,    // grazing cosines, distance fade range
    maps: vec4f,    // w = 1 rectangle, 2 ellipse
};
struct WetShores {
    count: vec4u,
    masks: array<WetMask, 32>,
};
@group(0) @binding(17) var<uniform> wet_shores: WetShores;

fn wet_shore(position: vec3f, geometric: vec3f, input: WeatheredSurface) -> WeatheredSurface {
    var s = input;
    for (var i = 0u; i < wet_shores.count.x; i++) {
        let mask = wet_shores.masks[i];
        let box = mask.world_to_box;
        let local = (box * vec4f(position, 1.0)).xyz;
        if any(abs(local) > vec3f(0.5)) { continue; }
        let axis = normalize(vec3f(box[0].z, box[1].z, box[2].z));
        var weight = smoothstep(mask.fade.x, mask.fade.y, dot(geometric, axis));
        if mask.fade.w > 0.0 {
            weight *= 1.0 - smoothstep(mask.fade.z, mask.fade.w, distance(position, frame.eye_count.xyz));
        }
        if weight <= 0.0 { continue; }
        // Soaked below the box height surface.y, drying out towards the top and the outline.
        let across = abs(local.xy) * 2.0;
        let outline = select(max(across.x, across.y), length(across), mask.maps.w > 1.5);
        let soak = weight * clamp(mask.surface.x, 0.0, 1.0) * (1.0 - smoothstep(mask.surface.y, 0.5, local.z))
            * (1.0 - smoothstep(0.7, 1.0, outline));
        s.albedo *= mix(vec3f(1.0), mask.tint.rgb, soak);
        if mask.surface.z >= 0.0 { s.roughness = mix(s.roughness, clamp(mask.surface.z, 0.045, 1.0), soak); }
        s.n = normalize(mix(s.n, geometric, 0.6 * soak));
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
    for (var i = 0u; i < samples; i++) {
        let h = importance_sample_ggx(hammersley(i, samples), vec3f(0, 0, 1), a);
        let l = normalize(2.0 * dot(v, h) * h - v);
        if l.z <= 0.0 { continue; }
        let vh = max(dot(v, h), 0.0);
        let g = (nv / (nv * (1.0 - k) + k)) * (l.z / (l.z * (1.0 - k) + k));
        let visibility = g * vh / (h.z * nv);
        let fresnel = pow(1.0 - vh, 5.0);
        scale += (1.0 - fresnel) * visibility;
        bias += fresnel * visibility;
    }
    return vec4f(vec2f(scale, bias) / f32(samples), 0, 0);
}

// The split-sum ambient of environment() in surface_lighting.glsl: irradiance for the diffuse lobe, the prefiltered
// cube for the specular one.
fn environment(albedo: vec3f, metallic: f32, roughness: f32, n: vec3f, v: vec3f) -> vec3f {
    let nv = max(dot(n, v), 1e-4);
    let f0 = mix(vec3f(0.04), albedo, metallic);
    let f = f0 + (max(vec3f(1.0 - roughness), f0) - f0) * pow(1.0 - nv, 5.0);
    let diffuse = (1.0 - f) * (1.0 - metallic) * albedo * textureSampleLevel(irradiance_map, light_sampler, n, 0.0).rgb;
    let max_mip = f32(textureNumLevels(prefiltered_map) - 1);
    let prefiltered = textureSampleLevel(prefiltered_map, light_sampler, reflect(-v, n), roughness * max_mip).rgb;
    let brdf = textureSampleLevel(brdf_lut, light_sampler, vec2f(nv, roughness), 0.0).rg;
    return diffuse + prefiltered * (f * brdf.x + brdf.y);
}

@fragment fn fragment_main(input: Varyings) -> @location(0) vec4f {
    let albedo = textureSample(albedo_map, surface_sampler, input.uv) * instance.base_color;
    let mr = textureSample(metallic_roughness_map, surface_sampler, input.uv).gb;
    let ao = textureSample(occlusion_map, surface_sampler, input.uv).r;
    let emissive = textureSample(emissive_map, surface_sampler, input.uv).rgb * instance.emissive_occlusion.rgb;
    // Z comes from X and Y, so two-channel BC5 maps and RGB maps read alike, as on desktop.
    let mapped_xy = textureSample(normal_map, surface_sampler, input.uv).xy * 2.0 - 1.0;
    let mapped_normal = vec3f(mapped_xy, sqrt(max(0.0, 1.0 - dot(mapped_xy, mapped_xy))));
    // Cookies pick their mip from these; derivatives need uniform control flow, so they come before the light loop.
    let dpdx_world = dpdx(input.position);
    let dpdy_world = dpdy(input.position);
    if instance.surface.z == -2.0 { return albedo; }
    if albedo.a < instance.surface.z { discard; }

    let geometric_normal = direction(input.normal);
    var n = geometric_normal;
    if instance.surface.w != 0 && dot(input.tangent.xyz, input.tangent.xyz) > 0.000001 {
        let t = direction(input.tangent.xyz - n * dot(input.tangent.xyz, n));
        let b = cross(n, t) * input.tangent.w;
        n = direction(t * mapped_normal.x * instance.surface.w + b * mapped_normal.y * instance.surface.w + n * mapped_normal.z);
    }
    let v = direction(frame.eye_count.xyz - input.position);
    let soaked = wet_shore(input.position, geometric_normal, WeatheredSurface(n,
        albedo.rgb, clamp(instance.surface.x * mr.y, 0.0, 1.0), clamp(instance.surface.y * mr.x, 0.045, 1.0)));
    let weathered = weather_surface(input.position, geometric_normal, soaked);
    n = weathered.n;
    let color = weathered.albedo;
    let roughness = weathered.roughness;
    let metallic = weathered.metallic;
    let sun = direction(-frame.sun_direction.xyz);
    // Occlusion is baked ambient shadowing, so it dims the environment only, as on desktop.
    var result = environment(color, metallic, roughness, n, v) * mix(1.0, ao, instance.emissive_occlusion.w);
    result += frame.sun_color.rgb * shadow(input.position, geometric_normal, sun) *
        shade(n, v, sun, color, roughness, metallic);
    for (var i = 0u; i < u32(frame.eye_count.w); i++) {
        let light = frame.lights[i];
        if light.extra.x > 0.5 {
            result += rect_light(light, input.position, n, v, color, metallic, roughness);
            continue;
        }
        var l: vec3f;
        let attenuation = light_attenuation(light, input.position, &l);
        if attenuation <= 0.0 { continue; }
        result += light.color_offset.rgb * attenuation * light_cookie(light, input.position, dpdx_world, dpdy_world) *
            shade(n, v, l, color, roughness, metallic);
    }
    let view_depth = (frame.view_projection * vec4f(input.position, 1)).w;
    return vec4f(apply_fog(result + emissive, input.clip.xy, view_depth), albedo.a);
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
    let near = frame.inverse_view_projection * vec4f(input.ndc, 0, 1);
    let far = frame.inverse_view_projection * vec4f(input.ndc, 1, 1);
    let view_direction = direction(far.xyz / far.w - near.xyz / near.w);
    let clouds = upsample_cloud(input.clip.xy / frame.view.xy);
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

fn precipitation_hash(value: u32) -> u32 {
    var x = value;
    x ^= x >> 16u;
    x *= 0x7feb352du;
    x ^= x >> 15u;
    x *= 0x846ca68bu;
    return x ^ (x >> 16u);
}

fn random01(x: u32) -> f32 { return f32(precipitation_hash(x) >> 8u) * (1.0 / 16777216.0); }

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

    let clip = frame.view_projection * vec4f(world_position, 1.0);
    return PrecipitationVaryings(select(vec4f(0, 0, -1, 1), clip, effect.x > 0.0), uv, world_position, effect, clip.w);
}

@fragment fn precipitation_fragment(input: PrecipitationVaryings) -> @location(0) vec4f {
    let kind = weather_draw.kind.x;
    var alpha: f32;
    var color: vec3f;
    let radius = length(input.uv);
    if kind >= 2u {
        alpha = select((1.0 - smoothstep(0.16, 1.0, radius)) * 0.82,
            (1.0 - smoothstep(0.09, 0.26, abs(radius - 0.65))) * 0.58, kind == 2u);
        color = vec3f(0.66, 0.82, 1.0);
    } else {
        let exposed = weather_sky_exposure(input.world_position, 0.0);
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
    screen: vec4f,      // x = scene SSR on, y = SSR distance, z = SSR thickness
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
        if light.extra.x != 0.0 || light.direction_scale.w != 0.0 { continue; }
        var l: vec3f;
        let attenuation = light_attenuation(light, position, &l);
        if attenuation <= 0.0 || dot(normal, l) <= 0.0 { continue; }
        let highlight = select(water_specular(normal, view, l, roughness),
            0.35 * step(0.97, dot(normal, normalize(l + view))), stylized);
        color += light.color_offset.rgb * attenuation * light_cookie(light, position, dpdx_world, dpdy_world) * highlight;
    }
    return color;
}

// The scene mirrored in the water: a ray from the surface marched through the copy of the opaque depth, then the
// colour of the opaque copy where it lands, faded as the desktop SSR fades (ScreenSpaceMath edge width, distance and
// roughness). Premultiplied by the confidence, which the sky reflection fills up to one.
fn water_screen_reflection(position: vec3f, ray: vec3f, roughness: f32, pixel_uv: vec2f, jitter: f32) -> vec4f {
    let reach = water.screen.y;
    let confidence = 1.0 - smoothstep(0.35, 0.65, roughness);
    if water.screen.x == 0.0 || reach <= 0.0 || confidence <= 0.0 { return vec4f(0); }
    let steps = 48;
    var previous = 0.0;
    var hit = -1.0;
    for (var i = 1; i <= steps; i++) {
        let fraction = (f32(i) - 1.0 + jitter) / f32(steps);
        let t = reach * fraction * fraction;
        let screen = world_to_screen(position + ray * t);
        if any(screen.xy < vec2f(0)) || any(screen.xy >= vec2f(1)) || screen.z < 0.0 || screen.z >= 1.0 { break; }
        let ray_depth = (frame.view_projection * vec4f(position + ray * t, 1)).w;
        let scene_depth = opaque_depth_at(screen.xy);
        if scene_depth < 1.0 {
            let surface_depth = (frame.view_projection * vec4f(screen_to_world(screen.xy, scene_depth), 1)).w;
            let gap = ray_depth - surface_depth;
            if gap >= -0.001 && gap < water.screen.z + 0.003 * surface_depth {
                hit = t;
                break;
            }
        }
        previous = t;
    }
    if hit < 0.0 { return vec4f(0); }
    // Bisect between the last sample in front of the scene and the first behind it.
    var near = previous;
    var far = hit;
    for (var i = 0; i < 6; i++) {
        let middle = 0.5 * (near + far);
        let screen = world_to_screen(position + ray * middle);
        let surface = screen_to_world(screen.xy, opaque_depth_at(screen.xy));
        let behind = (frame.view_projection * vec4f(position + ray * middle, 1)).w >=
            (frame.view_projection * vec4f(surface, 1)).w;
        far = select(far, middle, behind);
        near = select(middle, near, behind);
    }
    let uv = world_to_screen(position + ray * far).xy;
    let edge = min(min(uv, 1.0 - uv), min(pixel_uv, 1.0 - pixel_uv));
    var weight = confidence * smoothstep(0.0, 0.08, min(edge.x, edge.y));
    weight *= 1.0 - smoothstep(0.75, 1.0, far / reach);
    return vec4f(textureSampleLevel(opaque_color, opaque_sampler, uv, 0.0).rgb * weight, weight);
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
    if water.ripple_grid.w == 1.0 && water.shore.z > 0.0 && frame.weather.x > 0.0 {
        slope += rain_ring_slope(p, water.origin_time.w) * frame.weather.x * weather_sky_exposure(position, 0.08);
    }
    normal = normalize(normal - vec3f(slope.x, 0, slope.y) * max(normal.y, 0.0));

    let view = normalize(frame.eye_count.xyz - position);
    if dot(normal, view) < 0.0 { normal = -normal; }
    let light = normalize(-frame.sun_direction.xyz);
    let pixel_uv = input.clip.xy / frame.view.xy;
    var uv = pixel_uv;
    let depth = opaque_depth_at(uv);
    if stylized {
        let highlights = water_point_highlights(position, normal, view, 0.2, true, dpdx_world, dpdy_world);
        return vec4f(toon_water(position, uv, depth, normal, view, light) + highlights, 1);
    }
    let shaped = water.ripple_grid.w == 1.0;
    let roughness = select(mix(0.16, 0.42, foam), water.shore.w, shaped);
    let fresnel = 0.0204 + 0.9796 * pow(1.0 - clamp(dot(normal, view), 0.0, 1.0), 5.0);
    let mirrored = reflect(-view, normal);
    let last_mip = f32(textureNumLevels(prefiltered_map) - 1);
    var reflected = textureSampleLevel(prefiltered_map, light_sampler, mirrored, roughness * last_mip).rgb;
    var sun = 1.0;
    if shaped {
        sun = shadow(position, normal, light);
        if water.shore.y > 0.0 {
            let scene = water_screen_reflection(position, normalize(vec3f(mirrored.x, max(mirrored.y, 0.02), mirrored.z)),
                roughness, pixel_uv, cloud_jitter(input.clip.xy, frame.cloud_wind.z * 60.0));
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
    color += frame.sun_color.rgb * sun * water_specular(normal, view, light, roughness);
    color += water_point_highlights(position, normal, view, roughness, false, dpdx_world, dpdy_world);
    let backlight = pow(max(dot(light, -view), 0.0), 3.0) * max(light.y, 0.0);
    color += (1.0 - fresnel) * smoothstep(0.25, 1.5, crest) * backlight * water.deep_color.rgb * (0.55 + 0.2 * frame.sun_color.rgb);
    let foam_light = 0.52 * frame.horizon.rgb + 0.25 + 0.17 * frame.sun_color.rgb * max(dot(normal, light), 0.0);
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

// values: contrast, saturation, temperature, exposure. extra: vignette, film grain, frame number.
@fragment fn tone_map(input: PostVaryings) -> @location(0) vec4f {
    let grade = post.values;
    let finish = post.extra;
    var color = post_texel(input.uv) * grade.w;
    // White balance tilts red against blue, saturation blends with the pixel's grey, contrast pivots on middle grey.
    color *= vec3f(1.0 + 0.25 * grade.z, 1.0, 1.0 - 0.25 * grade.z);
    color = max(mix(vec3f(luminance(color)), color, grade.y), vec3f(0));
    color = 0.18 * pow(color / 0.18, vec3f(grade.x));
    // Narkowicz's fit of the ACES filmic curve.
    var mapped = clamp((color * (2.51 * color + 0.03)) / (color * (2.43 * color + 0.59) + 0.14), vec3f(0), vec3f(1));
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
        let advected = (p - fog.wind_time.xyz * fog.wind_time.w) * 0.25;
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
    if light.extra.y < 0.0 { return vec3f(1); }
    return textureSampleLevel(light_images, light_sampler, spot_cookie_uv(light, position), i32(light.extra.y), 0.0).rgb;
}

fn local_light(light: Light, p: vec3f, ray_direction: vec3f) -> vec3f {
    var to_light: vec3f;
    let attenuation = light_attenuation(light, p, &to_light);
    if attenuation <= 0.0 { return vec3f(0); }
    return light.color_offset.rgb * fog_cookie(light, p) * (attenuation * phase(dot(ray_direction, to_light)));
}

// The sun's shadow map with one comparison per froxel, as the desktop fog reads its cascades.
fn sun_visibility(position: vec3f) -> f32 {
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
    return ambient + frame.sun_color.rgb * phase(dot(ray_direction, to_sun)) * sun_visibility(p);
}

// Spot lights use fixed quadrature points on the froxel's centre ray, so a narrow cone never slips between samples.
fn spot_scattering(light: Light, center_ray: vec3f, slice: f32) -> vec3f {
    let start = fog_slice_depth(slice);
    let end = fog_slice_depth(slice + 1.0);
    let gauss_offset = 0.28867513459; // 1 / (2 * sqrt(3))
    let eye = frame.eye_count.xyz;
    let ray_direction = normalize(center_ray);
    let near_position = eye + center_ray * mix(start, end, 0.5 - gauss_offset);
    let far_position = eye + center_ray * mix(start, end, 0.5 + gauss_offset);
    let near_extinction = extinction_at(near_position);
    let far_extinction = extinction_at(far_position);
    var scatter = vec3f(0);
    if near_extinction > 0.0 { scatter += local_light(light, near_position, ray_direction) * near_extinction; }
    if far_extinction > 0.0 { scatter += local_light(light, far_position, ray_direction) * far_extinction; }
    return 0.5 * scatter;
}

fn scattering_at(p: vec3f, ray_direction: vec3f, extinction: f32, center_ray: vec3f, slice: f32) -> vec3f {
    var incident = vec3f(0);
    if extinction > 0.0 { incident = incident_sky(p, ray_direction); }
    var spots = vec3f(0);
    // The web frame has no light clusters: every light of the frame is tested against the froxel.
    for (var i = 0u; i < u32(frame.eye_count.w); i++) {
        let light = frame.lights[i];
        if light.extra.x > 0.5 { continue; }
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
    let z = fog_slice_coordinate(clip.w, fog.previous_grid.x, fog.previous_grid.y) / frame.fog_grid.x;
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
    let p = frame.eye_count.xyz + ray * depth;
    let extinction = extinction_at(p);
    let center_ray = fog_ray((vec2f(cell.xy) + 0.5) / vec2f(size.xy));
    let scattering = scattering_at(p, normalize(ray), extinction, center_ray, f32(cell.z));
    let center = frame.eye_count.xyz + center_ray * fog_slice_depth(f32(cell.z) + 0.5);
    textureStore(scattering_out, cell, reproject(vec4f(clamp(scattering, vec3f(0), vec3f(65504)), extinction), center));
}

@compute @workgroup_size(8, 8, 1) fn fog_integrate(@builtin(global_invocation_id) cell: vec3u) {
    let size = textureDimensions(scattering_in);
    if any(cell.xy >= size.xy) { return; }
    let metres_per_depth = length(fog_ray((vec2f(cell.xy) + 0.5) / vec2f(size.xy)));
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
