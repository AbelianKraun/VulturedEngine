// The ground, as terrain_surface.glsl on desktop, in place of a custom shader's functions in mesh.wgsl.
const CUSTOM_SURFACE = true;
const CUSTOM_UNLIT = false;

struct TerrainLayer {
    surface: vec4f, // tiling, roughness, normal scale, slice of terrain_details or -1
    tint: vec4f,    // rgb, flags
};
struct TerrainLayers {
    settings: vec4f, // height sharpness, layer count
    layers: array<TerrainLayer, 16>,
};
@group(1) @binding(160) var<uniform> terrain: TerrainLayers;
@group(1) @binding(161) var terrain_weights: texture_2d_array<f32>; // four layers to a slice
@group(1) @binding(162) var terrain_patches: texture_2d<u32>;       // one bit for each layer present in a patch of texels
@group(1) @binding(163) var terrain_colors: texture_2d_array<f32>;  // rgb = albedo, a = height
@group(1) @binding(164) var terrain_details: texture_2d_array<f32>; // rg = normal, b = roughness, a = occlusion
@group(1) @binding(165) var terrain_weight_sampler: sampler;
@group(1) @binding(166) var terrain_sampler: sampler;

const LAYER_NORMAL = 1u;
const LAYER_OCCLUSION = 2u;
const LAYER_TRIPLANAR = 4u;
const LAYER_ALPINE_ROCK = 8u;
const SPLAT_PATCH = 8;  // SplatMap.PatchSize
const MIXED_LAYERS = 4; // SplatMap.MaxPerTexel

struct TerrainPoint {
    p: vec3f,
    dx: vec3f,
    dy: vec3f,
    axes: vec3f,     // the share of each projection: x and z from the sides, y from above
    camera: f32,
};
struct TerrainDetail {
    roughness_occlusion: vec2f,
    tilt: vec3f,     // how far the normal map tilts the normal, in world space
};

fn custom_offset(i: VertexInput) -> vec3f { return vec3f(0); }
fn custom_uv(i: VertexInput, uv: vec2f) -> vec2f { return uv; }

fn terrain_color(uv: vec2f, dx: vec2f, dy: vec2f, layer: i32) -> vec4f {
    return textureSampleGrad(terrain_colors, terrain_sampler, uv, layer, dx, dy);
}

fn terrain_alpine_rock(layer: i32, tiling: f32, at: TerrainPoint, detail: vec4f) -> vec4f {
    // Offset each projection so the broad rock pattern does not line up across adjacent faces.
    let scale = tiling * 0.19;
    let broad = at.p * scale;
    let dx = at.dx * scale;
    let dy = at.dy * scale;
    let macro_color = terrain_color(broad.zy + vec2f(0.13, 0.51), dx.zy, dy.zy, layer) * at.axes.x
        + terrain_color(broad.xz + vec2f(0.71, 0.29), dx.xz, dy.xz, layer) * at.axes.y
        + terrain_color(broad.xy + vec2f(0.43, 0.91), dx.xy, dy.xy, layer) * at.axes.z;
    let far = smoothstep(45.0, 1000.0, at.camera);
    let shaded = detail.rgb * mix(0.64, 1.24, macro_color.a);
    return vec4f(mix(shaded, macro_color.rgb, far * 0.62), mix(detail.a, macro_color.a, far));
}

// Colour and height.
fn terrain_layer(layer: i32, tiling: f32, flags: u32, at: TerrainPoint) -> vec4f {
    let p = at.p * tiling;
    let dx = at.dx * tiling;
    let dy = at.dy * tiling;
    let top = terrain_color(p.xz, dx.xz, dy.xz, layer);
    // A second, much larger sample breaks up the visible repetition of the tiling image.
    let variation = 0.75 + 0.5 * terrain_color(p.xz * 0.093 + vec2f(0.37, 0.71), dx.xz * 0.093, dy.xz * 0.093, layer).g;
    var color = vec4f(top.rgb * variation, top.a);
    if (flags & LAYER_TRIPLANAR) != 0u {
        color *= at.axes.y;
        if at.axes.x > 0.0 { color += terrain_color(p.zy, dx.zy, dy.zy, layer) * at.axes.x; }
        if at.axes.z > 0.0 { color += terrain_color(p.xy, dx.xy, dy.xy, layer) * at.axes.z; }
    }
    if (flags & LAYER_ALPINE_ROCK) != 0u { color = terrain_alpine_rock(layer, tiling, at, color); }
    return color;
}

// 128 is the byte that means no tilt.
fn terrain_tilt(detail: vec4f) -> vec2f { return (detail.rg - 128.0 / 255.0) * (255.0 / 127.0); }

// An image's green points up, which is against its v coordinate.
fn terrain_detail(slice: i32, tiling: f32, flags: u32, at: TerrainPoint) -> TerrainDetail {
    let p = at.p * tiling;
    let dx = at.dx * tiling;
    let dy = at.dy * tiling;
    let top = textureSampleGrad(terrain_details, terrain_sampler, p.xz, slice, dx.xz, dy.xz);
    let n = terrain_tilt(top);
    let tilt = vec3f(n.x, 0.0, -n.y);
    if (flags & LAYER_TRIPLANAR) == 0u { return TerrainDetail(top.ba, tilt); }
    let wall_x = textureSampleGrad(terrain_details, terrain_sampler, p.zy, slice, dx.zy, dy.zy);
    let wall_z = textureSampleGrad(terrain_details, terrain_sampler, p.xy, slice, dx.xy, dy.xy);
    let nx = terrain_tilt(wall_x);
    let nz = terrain_tilt(wall_z);
    return TerrainDetail(wall_x.ba * at.axes.x + top.ba * at.axes.y + wall_z.ba * at.axes.z,
        tilt * at.axes.y + vec3f(0.0, -nx.y, nx.x) * at.axes.x + vec3f(nz.x, -nz.y, 0.0) * at.axes.z);
}

struct TerrainMix {
    layers: array<i32, MIXED_LAYERS + 1>,
    weights: array<f32, MIXED_LAYERS + 1>,
};

// The layers to mix: the strongest among those the patch lists.
fn terrain_mix(present: u32, uv: vec2f) -> TerrainMix {
    var mixed: TerrainMix;
    let first = i32(countTrailingZeros(present | 0x8000u)) / 4;
    if (present >> u32(4 * first)) < 16u {
        // All in one slice, as in every terrain of up to four layers: nothing to choose.
        let four = textureSampleLevel(terrain_weights, terrain_weight_sampler, uv, first, 0.0);
        for (var channel = 0; channel < 4; channel++) {
            mixed.layers[channel] = 4 * first + channel;
            mixed.weights[channel] = four[channel];
        }
        return mixed;
    }
    for (var slice = 0; slice < 4; slice++) {
        let in_slice = (present >> u32(4 * slice)) & 15u;
        if in_slice == 0u { continue; }
        let four = textureSampleLevel(terrain_weights, terrain_weight_sampler, uv, slice, 0.0);
        for (var channel = 0; channel < 4; channel++) {
            let weight = four[channel];
            if (in_slice & (1u << u32(channel))) == 0u || weight <= mixed.weights[MIXED_LAYERS] { continue; }
            var place = MIXED_LAYERS;
            for (; place > 0; place--) {
                if mixed.weights[place - 1] >= weight { break; }
                mixed.weights[place] = mixed.weights[place - 1];
                mixed.layers[place] = mixed.layers[place - 1];
            }
            mixed.weights[place] = weight;
            mixed.layers[place] = slice * 4 + channel;
        }
    }
    // The weight of the first one left out comes off the others, so a layer fades in and out of the list instead of popping.
    for (var k = 0; k < MIXED_LAYERS; k++) { mixed.weights[k] = max(mixed.weights[k] - mixed.weights[MIXED_LAYERS], 0.0); }
    return mixed;
}

fn custom_surface(i: ptr<function, SurfaceInput>, o: ptr<function, SurfaceOutput>) {
    let geometric = direction((*i).worldNormal);
    let axis = abs(geometric);
    var axes = axis * axis;
    axes *= axes;
    axes /= max(dot(axes, vec3f(1.0)), 1e-5);
    // A share too small to change a colour is not worth its samples: flat ground needs no sides.
    axes *= step(vec3f(1.0 / 512.0), axes);
    axes /= axes.x + axes.y + axes.z;
    let position = (*i).worldPosition;
    let at = TerrainPoint(position, dpdx(position), dpdy(position), axes, distance(frame.eye_count.xyz, position));
    let uv = (*i).uv;

    let texel = vec2i(uv * vec2f(textureDimensions(terrain_weights)));
    let present = textureLoad(terrain_patches, clamp(texel / SPLAT_PATCH, vec2i(0), vec2i(textureDimensions(terrain_patches)) - 1), 0).r;
    let mixed = terrain_mix(present, uv);

    // Height-based blending: where two layers mix, the one whose texture is higher there wins.
    var colors: array<vec4f, MIXED_LAYERS>;
    var claims: array<f32, MIXED_LAYERS>;
    // A claim is at least 0.3 and at most 1.3 times the weight.
    var strongest = 0.3 * max(max(mixed.weights[0], mixed.weights[1]), max(mixed.weights[2], mixed.weights[3]));
    for (var k = 0; k < MIXED_LAYERS; k++) {
        if 1.3 * mixed.weights[k] <= strongest * terrain.settings.x { continue; } // It would blend to nothing.
        let layer = terrain.layers[mixed.layers[k]];
        colors[k] = terrain_layer(mixed.layers[k], layer.surface.x, u32(layer.tint.w), at);
        claims[k] = mixed.weights[k] * (0.3 + colors[k].a);
        strongest = max(strongest, claims[k]);
    }
    var total = 0.0;
    for (var k = 0; k < MIXED_LAYERS; k++) {
        claims[k] = max(claims[k] - strongest * terrain.settings.x, 0.0);
        total += claims[k];
    }

    var albedo = vec3f(0);
    var tilt = vec3f(0);
    var roughness = 0.0;
    var occlusion = 0.0;
    var height = 0.0;
    var alpine_rock = 0.0;
    var alpine_height = 0.0;
    for (var k = 0; k < MIXED_LAYERS; k++) {
        let blend = claims[k] / max(total, 1e-4);
        if blend <= 0.0 { continue; }
        let layer = terrain.layers[mixed.layers[k]];
        let flags = u32(layer.tint.w);
        let color = colors[k];
        var layer_roughness = layer.surface.y;
        var layer_occlusion = mix(0.7, 1.0, color.a);
        if layer.surface.w >= 0.0 {
            let detail = terrain_detail(i32(layer.surface.w), layer.surface.x, flags, at);
            layer_roughness *= detail.roughness_occlusion.x;
            if (flags & LAYER_OCCLUSION) != 0u { layer_occlusion = detail.roughness_occlusion.y; }
            if (flags & LAYER_NORMAL) != 0u { tilt += blend * layer.surface.z * detail.tilt; }
        }
        albedo += blend * color.rgb * layer.tint.rgb;
        roughness += blend * layer_roughness;
        occlusion += blend * layer_occlusion;
        // A normal map already holds the bumps of its layer.
        height += blend * select(color.a, 0.5, (flags & LAYER_NORMAL) != 0u);
        if (flags & LAYER_ALPINE_ROCK) != 0u {
            alpine_rock += blend;
            alpine_height += blend * color.a;
        }
    }
    if alpine_rock > 0.0 { roughness = clamp(roughness + 0.17 * alpine_height - 0.07 * alpine_rock, 0.04, 1.0); }

    // Bump from the blended height, using screen-space derivatives; faded out with distance.
    let slope_x = dpdx(height);
    let slope_y = dpdy(height);
    let r1 = cross(at.dy, geometric);
    let r2 = cross(geometric, at.dx);
    let det = dot(at.dx, r1);
    let gradient = sign(det) * (slope_x * r1 + slope_y * r2);
    let depth = 0.018 * (1.0 - smoothstep(25.0, 90.0, at.camera))
        + alpine_rock * smoothstep(35.0, 140.0, at.camera) * (1.0 - smoothstep(1000.0, 2500.0, at.camera)) * 0.9;
    let n = direction(direction(abs(det) * geometric - depth * gradient) + tilt);

    // custom_normal builds this basis again from the vertices' tangent, which is X all over the terrain.
    let t = direction(vec3f(1, 0, 0) - geometric * geometric.x);
    (*o).normal = vec3f(dot(n, t), dot(n, cross(geometric, t)), dot(n, geometric));
    (*o).albedo = albedo;
    (*o).metallic = 0.0;
    (*o).roughness = roughness;
    (*o).occlusion = occlusion;
    (*o).emissive = vec3f(0);
    (*o).alpha = 1.0;
}
