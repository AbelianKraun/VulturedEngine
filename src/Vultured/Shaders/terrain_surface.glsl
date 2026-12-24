layout(location = 0) in vec3 worldPosition;
layout(location = 1) in vec3 worldNormal;
layout(location = 2) in vec2 splatUv;
layout(location = 3) in float groundSoft;

layout(location = 0) out vec4 outColor;
#ifdef SCREEN_PREPASS
layout(location = 1) out vec2 outVelocity;
#endif

layout(set = 1, binding = 0) uniform sampler2DArray splatMap;     // weights, four layers to a slice
layout(set = 1, binding = 1) uniform sampler2DArray layerColors;  // rgb = albedo, a = height
layout(set = 1, binding = 2) uniform sampler2DArray layerDetails; // rg = normal, b = roughness, a = occlusion
layout(set = 1, binding = 3) uniform usampler2D layerPatches;     // one bit for each layer present in a patch of texels

struct TerrainLayer {
    vec4 surface; // tiling, roughness, normal scale, slice of layerDetails or -1
    vec4 tint;    // rgb, flags
};
layout(set = 1, binding = 29, std430) readonly buffer TerrainLayers {
    vec4 terrainSettings; // height sharpness, layer count
    TerrainLayer terrainLayers[16];
};

const uint LAYER_NORMAL = 1u, LAYER_OCCLUSION = 2u, LAYER_TRIPLANAR = 4u, LAYER_ALPINE_ROCK = 8u;
const int SPLAT_PATCH = 8;    // SplatMap.PatchSize
const int MIXED_LAYERS = 4;   // SplatMap.MaxPerTexel

// Taken once in main: the loops below run a different number of times in neighbouring pixels.
vec3 positionDx, positionDy;

vec4 sampleColor(vec2 uv, vec2 dx, vec2 dy, int layer) { return textureGrad(layerColors, vec3(uv, layer), dx, dy); }

vec4 sampleAlpineRock(int layer, float tiling, vec3 axes, float distanceToCamera, vec4 detail) {
    // Offset each projection so the broad rock pattern does not line up across adjacent faces.
    float scale = tiling * 0.19;
    vec3 broad = worldPosition * scale, dx = positionDx * scale, dy = positionDy * scale;
    vec4 macro = sampleColor(broad.zy + vec2(0.13, 0.51), dx.zy, dy.zy, layer) * axes.x
        + sampleColor(broad.xz + vec2(0.71, 0.29), dx.xz, dy.xz, layer) * axes.y
        + sampleColor(broad.xy + vec2(0.43, 0.91), dx.xy, dy.xy, layer) * axes.z;
    float distanceBlend = smoothstep(45.0, 1000.0, distanceToCamera);
    vec3 shaded = detail.rgb * mix(0.64, 1.24, macro.a);
    return vec4(mix(shaded, macro.rgb, distanceBlend * 0.62), mix(detail.a, macro.a, distanceBlend));
}

// Colour and height. axes holds the share of each projection: x and z from the sides, y from above.
vec4 sampleLayer(int layer, float tiling, uint flags, vec3 axes, float distanceToCamera) {
    vec3 p = worldPosition * tiling, dx = positionDx * tiling, dy = positionDy * tiling;
    vec4 color = sampleColor(p.xz, dx.xz, dy.xz, layer);
    // A second, much larger sample breaks up the visible repetition of the tiling image.
    color.rgb *= 0.75 + 0.5 * sampleColor(p.xz * 0.093 + vec2(0.37, 0.71), dx.xz * 0.093, dy.xz * 0.093, layer).g;
    if ((flags & LAYER_TRIPLANAR) != 0u) {
        color *= axes.y;
        if (axes.x > 0.0) color += sampleColor(p.zy, dx.zy, dy.zy, layer) * axes.x;
        if (axes.z > 0.0) color += sampleColor(p.xy, dx.xy, dy.xy, layer) * axes.z;
    }
    if ((flags & LAYER_ALPINE_ROCK) != 0u) color = sampleAlpineRock(layer, tiling, axes, distanceToCamera, color);
    return color;
}

// 128 is the byte that means no tilt.
vec2 tiltOf(vec4 detail) { return (detail.rg - 128.0 / 255.0) * (255.0 / 127.0); }

// Roughness and occlusion, and how far the normal map tilts the normal, in world space. An image's green points up, which
// is against its v coordinate.
vec2 sampleDetail(int slice, float tiling, uint flags, vec3 axes, out vec3 tilt) {
    vec3 p = worldPosition * tiling, dx = positionDx * tiling, dy = positionDy * tiling;
    vec4 top = textureGrad(layerDetails, vec3(p.xz, slice), dx.xz, dy.xz);
    vec2 n = tiltOf(top);
    tilt = vec3(n.x, 0.0, -n.y);
    if ((flags & LAYER_TRIPLANAR) == 0u) return top.ba;
    vec4 wallX = textureGrad(layerDetails, vec3(p.zy, slice), dx.zy, dy.zy);
    vec4 wallZ = textureGrad(layerDetails, vec3(p.xy, slice), dx.xy, dy.xy);
    vec2 nx = tiltOf(wallX), nz = tiltOf(wallZ);
    tilt = tilt * axes.y + vec3(0.0, -nx.y, nx.x) * axes.x + vec3(nz.x, -nz.y, 0.0) * axes.z;
    return wallX.ba * axes.x + top.ba * axes.y + wallZ.ba * axes.z;
}

// The strongest layers here, among those the patch lists, strongest first.
void selectLayers(uint present, out int layers[MIXED_LAYERS + 1], out float weights[MIXED_LAYERS + 1]) {
    layers = int[](0, 0, 0, 0, 0);
    weights = float[](0.0, 0.0, 0.0, 0.0, 0.0);
    for (int slice = 0; slice < 4; slice++) {
        uint inSlice = (present >> (4 * slice)) & 15u;
        if (inSlice == 0u) continue;
        vec4 four = textureLod(splatMap, vec3(splatUv, slice), 0.0);
        for (int channel = 0; channel < 4; channel++) {
            float weight = four[channel];
            if ((inSlice & (1u << channel)) == 0u || weight <= weights[MIXED_LAYERS]) continue;
            int place = MIXED_LAYERS;
            for (; place > 0 && weights[place - 1] < weight; place--) {
                weights[place] = weights[place - 1];
                layers[place] = layers[place - 1];
            }
            weights[place] = weight;
            layers[place] = slice * 4 + channel;
        }
    }
    // The weight of the first one left out comes off the others, so a layer fades in and out of the list instead of popping.
    for (int i = 0; i < MIXED_LAYERS; i++) weights[i] = max(weights[i] - weights[MIXED_LAYERS], 0.0);
}

void main() {
    float distanceToCamera = length(frame.cameraPosition.xyz - worldPosition);
    positionDx = dFdx(worldPosition);
    positionDy = dFdy(worldPosition);

    ivec2 texel = ivec2(splatUv * vec2(textureSize(splatMap, 0).xy));
    uint present = texelFetch(layerPatches, clamp(texel / SPLAT_PATCH, ivec2(0), textureSize(layerPatches, 0) - 1), 0).r;
    int first = max(findLSB(present), 0) / 4;
    int layers[MIXED_LAYERS + 1];
    float weights[MIXED_LAYERS + 1];
    if ((present >> (4 * first)) < 16u) {
        // All in one slice, as in every terrain of up to four layers: nothing to choose.
        vec4 four = textureLod(splatMap, vec3(splatUv, first), 0.0);
        layers = int[](4 * first, 4 * first + 1, 4 * first + 2, 4 * first + 3, 0);
        weights = float[](four.x, four.y, four.z, four.w, 0.0);
    } else {
        selectLayers(present, layers, weights);
    }

    // Project layers onto steep faces with the unperturbed normal, so that bumps cannot change the projections.
    vec3 axis = abs(normalize(worldNormal));
    vec3 axes = axis * axis;
    axes *= axes;
    axes /= max(dot(axes, vec3(1.0)), 1e-5);
    // A share too small to change a colour is not worth its samples: flat ground needs no sides.
    axes *= step(vec3(1.0 / 512.0), axes);
    axes /= axes.x + axes.y + axes.z;

    // Height-based blending: where two layers mix, the one whose texture is higher there wins, so
    // grass pokes through dirt and rock shows between stones instead of a plain cross-fade.
    vec4 colors[MIXED_LAYERS];
    float claims[MIXED_LAYERS];
    // A claim is at least 0.3 and at most 1.3 times the weight.
    float strongest = 0.3 * max(max(weights[0], weights[1]), max(weights[2], weights[3]));
    for (int i = 0; i < MIXED_LAYERS; i++) {
        claims[i] = 0.0;
        if (1.3 * weights[i] <= strongest * terrainSettings.x) continue; // It would blend to nothing.
        TerrainLayer layer = terrainLayers[layers[i]];
        colors[i] = sampleLayer(layers[i], layer.surface.x, uint(layer.tint.w), axes, distanceToCamera);
        claims[i] = weights[i] * (0.3 + colors[i].a);
        strongest = max(strongest, claims[i]);
    }
    float total = 0.0;
    for (int i = 0; i < MIXED_LAYERS; i++) {
        claims[i] = max(claims[i] - strongest * terrainSettings.x, 0.0);
        total += claims[i];
    }

    vec3 albedo = vec3(0.0), tilt = vec3(0.0);
    float roughness = 0.0, occlusion = 0.0, height = 0.0, alpineRock = 0.0, alpineHeight = 0.0;
    for (int i = 0; i < MIXED_LAYERS; i++) {
        float blend = claims[i] / max(total, 1e-4);
        if (blend <= 0.0) continue;
        TerrainLayer layer = terrainLayers[layers[i]];
        uint flags = uint(layer.tint.w);
        vec4 color = colors[i];
        float layerRoughness = layer.surface.y, layerOcclusion = mix(0.7, 1.0, color.a);
        if (layer.surface.w >= 0.0) {
            vec3 layerTilt;
            vec2 detail = sampleDetail(int(layer.surface.w), layer.surface.x, flags, axes, layerTilt);
            layerRoughness *= detail.x;
            if ((flags & LAYER_OCCLUSION) != 0u) layerOcclusion = detail.y;
            if ((flags & LAYER_NORMAL) != 0u) tilt += blend * layer.surface.z * layerTilt;
        }
        albedo += blend * color.rgb * layer.tint.rgb;
        roughness += blend * layerRoughness;
        occlusion += blend * layerOcclusion;
        // A normal map already holds the bumps of its layer.
        height += blend * ((flags & LAYER_NORMAL) != 0u ? 0.5 : color.a);
        if ((flags & LAYER_ALPINE_ROCK) != 0u) {
            alpineRock += blend;
            alpineHeight += blend * color.a;
        }
    }
    if (alpineRock > 0.0) roughness = clamp(roughness + 0.17 * alpineHeight - 0.07 * alpineRock, 0.04, 1.0);

    // Bump from the blended height, using screen-space derivatives; faded out with distance.
    vec3 N = normalize(worldNormal);
    float bump = 0.9 * (1.0 - smoothstep(25.0, 90.0, distanceToCamera));
    float dhdx = dFdx(height);
    float dhdy = dFdy(height);
    vec3 r1 = cross(positionDy, N);
    vec3 r2 = cross(N, positionDx);
    float det = dot(positionDx, r1);
    vec3 gradient = sign(det) * (dhdx * r1 + dhdy * r2);
    float bumpDepth = bump * 0.02;
    bumpDepth += alpineRock * smoothstep(35.0, 140.0, distanceToCamera)
        * (1.0 - smoothstep(1000.0, 2500.0, distanceToCamera)) * 0.9;
    N = normalize(normalize(abs(det) * N - bumpDepth * gradient) + tilt);

    float metallic = 0.0;
    vec3 geometric = normalize(worldNormal);
    applyDecals(worldPosition, geometric, floatBitsToUint(frame.decalView.y), N, albedo, metallic, roughness);
    weatherSurface(worldPosition, geometric, N, albedo, metallic, roughness);
    groundMarkSurface(worldPosition, positionDx, positionDy, groundSoft, frame.groundMarks.w > 1.0, N, albedo, occlusion);
#ifdef SCREEN_PREPASS
    if (surfacePass == 1) {
        outColor = packScreenSurface(roughness, worldNormal);
        vec4 world = vec4(worldPosition, 1.0);
        outVelocity = screenVelocity(frame.viewProjection * world, frame.previousViewProjection * world);
        return;
    }
#endif

    float tiling = terrainLayers[layers[0]].surface.x;
    debugTextureSize(vec2(textureSize(layerColors, 0).xy), textureQueryLevels(layerColors), positionDx.xz * tiling, positionDy.xz * tiling, worldPosition);
    vec3 color = lightSurface(worldPosition, N, geometric, albedo, metallic, roughness, occlusion);
    outColor = vec4(applySurfaceAtmosphere(color, worldPosition), 1.0);
}
