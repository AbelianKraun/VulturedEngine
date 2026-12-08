struct Light {
    position_range: vec4f,
    color_offset: vec4f,
    direction_scale: vec4f,
};
struct Frame {
    view_projection: mat4x4f,
    inverse_projection: mat4x4f,
    sun_projection: mat4x4f,
    eye_count: vec4f,
    sun_direction: vec4f,
    sun_color_exposure: vec4f,
    horizon: vec4f,
    zenith: vec4f,
    ground: vec4f,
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
@group(0) @binding(0) var<uniform> frame: Frame;
@group(0) @binding(1) var shadow_map: texture_depth_2d;
@group(0) @binding(2) var shadow_sampler: sampler_comparison;
@group(1) @binding(0) var<uniform> instance: DrawData;
@group(1) @binding(1) var albedo_map: texture_2d<f32>;
@group(1) @binding(2) var normal_map: texture_2d<f32>;
@group(1) @binding(3) var metallic_roughness_map: texture_2d<f32>;
@group(1) @binding(4) var occlusion_map: texture_2d<f32>;
@group(1) @binding(5) var emissive_map: texture_2d<f32>;
@group(1) @binding(6) var surface_sampler: sampler;
@group(1) @binding(7) var<storage, read> palette: array<mat4x4f>;
@group(0) @binding(3) var hdr_image: texture_2d<f32>;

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

@fragment fn shadow_fragment(input: ShadowVaryings) {
    let alpha = textureSample(albedo_map, surface_sampler, input.uv).a * instance.base_color.a;
    if alpha < instance.surface.z { discard; }
}

fn direction(value: vec3f) -> vec3f {
    return value * inverseSqrt(max(dot(value, value), 0.000001));
}

// Cook-Torrance GGX, Smith-Schlick and Fresnel, as in surface_lighting.glsl.
fn shade(n: vec3f, v: vec3f, l: vec3f, color: vec3f, roughness: f32, metallic: f32) -> vec3f {
    let h = direction(v + l);
    let nl = max(dot(n, l), 0.0);
    let nv = max(dot(n, v), 0.001);
    let nh = max(dot(n, h), 0.0);
    let f0 = mix(vec3f(0.04), color, metallic);
    let fresnel = f0 + (1.0 - f0) * pow(1.0 - clamp(dot(v, h), 0.0, 1.0), 5.0);
    let a2 = roughness * roughness * roughness * roughness;
    let denominator = nh * nh * (a2 - 1.0) + 1.0;
    let distribution = a2 / (3.141593 * denominator * denominator);
    let k = (roughness + 1.0) * (roughness + 1.0) / 8.0;
    let geometry = nv / mix(nv, 1.0, k) * nl / mix(nl, 1.0, k);
    let specular = fresnel * distribution * geometry / max(4.0 * nv * nl, 0.001);
    let diffuse = color * (1.0 - metallic) * (1.0 - fresnel) / 3.141593;
    return (diffuse + specular) * nl;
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

@fragment fn fragment_main(input: Varyings) -> @location(0) vec4f {
    let albedo = textureSample(albedo_map, surface_sampler, input.uv) * instance.base_color;
    let mr = textureSample(metallic_roughness_map, surface_sampler, input.uv).gb;
    let ao = textureSample(occlusion_map, surface_sampler, input.uv).r;
    let emissive = textureSample(emissive_map, surface_sampler, input.uv).rgb * instance.emissive_occlusion.rgb;
    // Z comes from X and Y, so two-channel BC5 maps and RGB maps read alike, as on desktop.
    let mapped_xy = textureSample(normal_map, surface_sampler, input.uv).xy * 2.0 - 1.0;
    let mapped_normal = vec3f(mapped_xy, sqrt(max(0.0, 1.0 - dot(mapped_xy, mapped_xy))));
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
    let roughness = clamp(instance.surface.y * mr.x, 0.045, 1.0);
    let metallic = clamp(instance.surface.x * mr.y, 0.0, 1.0);
    let sun = direction(-frame.sun_direction.xyz);
    var result = albedo.rgb * sky_color(n.y) * mix(1.0, ao, instance.emissive_occlusion.w) * (1.0 - 0.7 * metallic);
    result += frame.sun_color_exposure.rgb * shadow(input.position, geometric_normal, sun) *
        shade(n, v, sun, albedo.rgb, roughness, metallic);
    for (var i = 0u; i < u32(frame.eye_count.w); i++) {
        let light = frame.lights[i];
        let offset = light.position_range.xyz - input.position;
        let d2 = dot(offset, offset);
        let l = direction(offset);
        let ratio = d2 / max(light.position_range.w * light.position_range.w, 0.0001);
        let fade = max(0.0, 1.0 - ratio * ratio);
        let cone = clamp(dot(-l, light.direction_scale.xyz) * light.direction_scale.w + light.color_offset.w, 0.0, 1.0);
        result += light.color_offset.rgb * fade * fade * cone * cone / max(d2, 0.01) *
            shade(n, v, l, albedo.rgb, roughness, metallic);
    }
    return vec4f(result + emissive, albedo.a);
}

@vertex fn screen_vertex(@builtin(vertex_index) index: u32) -> Screen {
    let ndc = array<vec2f, 3>(vec2f(-1, -1), vec2f(3, -1), vec2f(-1, 3))[index];
    return Screen(vec4f(ndc, 0, 1), ndc);
}

@fragment fn sky_fragment(input: Screen) -> @location(0) vec4f {
    let near = frame.inverse_projection * vec4f(input.ndc, 0, 1);
    let far = frame.inverse_projection * vec4f(input.ndc, 1, 1);
    return vec4f(sky_color(direction(far.xyz / far.w - near.xyz / near.w).y), 1);
}

@fragment fn tone_fragment(input: Screen) -> @location(0) vec4f {
    let x = max(vec3f(0), textureLoad(hdr_image, vec2i(input.clip.xy), 0).rgb * frame.sun_color_exposure.w);
    let mapped = clamp(x * (2.51 * x + 0.03) / (x * (2.43 * x + 0.59) + 0.14), vec3f(0), vec3f(1));
    let srgb = select(12.92 * mapped, 1.055 * pow(mapped, vec3f(1.0 / 2.4)) - 0.055, mapped > vec3f(0.0031308));
    return vec4f(srgb, 1);
}
