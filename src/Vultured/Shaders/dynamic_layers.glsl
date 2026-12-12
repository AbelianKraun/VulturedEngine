// The Dynamic layers component (DynamicLayerSurface): up to five material layers over the surface in their own UV set,
// which the vertex shader reads from the same buffer (mesh_vertex.glsl). Each layer texture holds the coverage in alpha
// and a tint in RGB. layerParameters matches DynamicLayerSurface.ShaderParameters: [0].x = layer count, then per layer
// (linear colour, opacity) and (roughness, metallic, tiling, has texture).
#ifndef DYNAMIC_LAYERS_GLSL
#define DYNAMIC_LAYERS_GLSL
#ifdef MESH_DYNAMIC_LAYERS
layout(location = 7) in vec3 layerUv; // z = 1 on draws with layers
layout(set = 1, binding = 19) uniform sampler2D dynamicLayer0;
layout(set = 1, binding = 20) uniform sampler2D dynamicLayer1;
layout(set = 1, binding = 21) uniform sampler2D dynamicLayer2;
layout(set = 1, binding = 22) uniform sampler2D dynamicLayer3;
layout(set = 1, binding = 23) uniform sampler2D dynamicLayer4;
layout(set = 1, binding = 24) uniform sampler2D layerPattern0;
layout(set = 1, binding = 25) uniform sampler2D layerPattern1;
layout(set = 1, binding = 26) uniform sampler2D layerPattern2;
layout(set = 1, binding = 27) uniform sampler2D layerPattern3;
layout(set = 1, binding = 28) uniform sampler2D layerPattern4;
layout(std430, set = 1, binding = 29) readonly buffer DynamicLayerData { vec4 layerParameters[11]; vec2 layerUvs[]; };

vec4 dynamicLayerTexel(int layer, vec2 uv) {
    if (layer == 0) return texture(dynamicLayer0, uv);
    if (layer == 1) return texture(dynamicLayer1, uv);
    if (layer == 2) return texture(dynamicLayer2, uv);
    if (layer == 3) return texture(dynamicLayer3, uv);
    return texture(dynamicLayer4, uv);
}

vec3 dynamicLayerPattern(int layer, vec2 uv) {
    if (layer == 0) return texture(layerPattern0, uv).rgb;
    if (layer == 1) return texture(layerPattern1, uv).rgb;
    if (layer == 2) return texture(layerPattern2, uv).rgb;
    if (layer == 3) return texture(layerPattern3, uv).rgb;
    return texture(layerPattern4, uv).rgb;
}

// Blends each layer over albedo, metallic and roughness by its coverage times its opacity, in order. Returns how much
// the layers cover together, which hides a clear coat beneath them.
float applyDynamicLayers(inout vec3 albedo, inout float metallic, inout float roughness) {
    if (layerUv.z < 0.5) return 0.0;
    float clear = 1.0;
    int count = int(layerParameters[0].x);
    for (int i = 0; i < 5; i++) {
        if (i >= count) break;
        vec4 tint = layerParameters[1 + 2 * i];
        vec4 surface = layerParameters[2 + 2 * i];
        vec4 texel = dynamicLayerTexel(i, layerUv.xy);
        vec3 color = tint.rgb * texel.rgb;
        if (surface.w > 0.5) color *= dynamicLayerPattern(i, layerUv.xy * surface.z);
        float weight = clamp(texel.a * tint.a, 0.0, 1.0);
        albedo = mix(albedo, color, weight);
        roughness = mix(roughness, surface.x, weight);
        metallic = mix(metallic, surface.y, weight);
        clear *= 1.0 - weight;
    }
    roughness = max(roughness, 0.045);
    return 1.0 - clear;
}
#endif
#endif
