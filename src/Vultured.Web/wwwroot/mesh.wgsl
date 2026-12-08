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

fn sky_color(y: f32) -> vec3f {
    return mix(frame.horizon.rgb, select(frame.ground.rgb, frame.zenith.rgb, y >= 0), abs(y));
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
    let weathered = weather_surface(input.position, geometric_normal, WeatheredSurface(n,
        albedo.rgb, clamp(instance.surface.x * mr.y, 0.0, 1.0), clamp(instance.surface.y * mr.x, 0.045, 1.0)));
    n = weathered.n;
    let color = weathered.albedo;
    let roughness = weathered.roughness;
    let metallic = weathered.metallic;
    let sun = direction(-frame.sun_direction.xyz);
    var result = color * sky_color(n.y) * mix(1.0, ao, instance.emissive_occlusion.w) * (1.0 - 0.7 * metallic);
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

@vertex fn screen_vertex(@builtin(vertex_index) index: u32) -> Screen {
    let ndc = array<vec2f, 3>(vec2f(-1, -1), vec2f(3, -1), vec2f(-1, 3))[index];
    return Screen(vec4f(ndc, 0, 1), ndc);
}

@fragment fn sky_fragment(input: Screen) -> @location(0) vec4f {
    let near = frame.inverse_view_projection * vec4f(input.ndc, 0, 1);
    let far = frame.inverse_view_projection * vec4f(input.ndc, 1, 1);
    let color = sky_color(direction(far.xyz / far.w - near.xyz / near.w).y);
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
    let ambient = 0.5 * (sky_color(1.0) + sky_color(-1.0));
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
