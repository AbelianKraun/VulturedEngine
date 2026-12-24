#ifndef DISPLACEMENT_FRAGMENT
layout(location = 0) in vec3 worldPosition;
layout(location = 1) in vec3 worldNormal;
layout(location = 2) in vec2 texCoord;
#endif
#ifndef DISPLACEMENT_FRAGMENT
#define surfacePosition worldPosition
#define surfaceGeometricNormal worldNormal
#define surfaceUv texCoord
#endif
layout(location = 3) in vec4 worldTangent;

#ifndef CUSTOM_SHADOW
layout(location = 0) out vec4 outColor;
#ifdef SCREEN_PREPASS
layout(location = 4) in vec4 previousClip;
layout(location = 1) out vec2 outVelocity;
#endif
#ifdef WEIGHTED_TRANSPARENCY
#include "weighted_transparency.glsl"
#endif
#endif

layout(set = 1, binding = 0) uniform sampler2D albedoTexture;
layout(set = 1, binding = 1) uniform sampler2D normalTexture;
layout(set = 1, binding = 2) uniform sampler2D metallicRoughnessTexture;
layout(set = 1, binding = 3) uniform sampler2D occlusionTexture;
layout(set = 1, binding = 4) uniform sampler2D emissiveTexture;

// CUSTOM_SURFACE_SOURCE

#ifndef CUSTOM_SURFACE
vec3 surfaceNormal() {
    vec3 N = normalize(surfaceGeometricNormal);
    float strength = objects.data[instanceIndex].surface.z;
    if (strength <= 0.0) return N;

    vec3 T = normalize(worldTangent.xyz - N * dot(N, worldTangent.xyz));
    vec3 B = cross(N, T) * worldTangent.w;
    return mappedNormal(normalTexture, mat3(T, B, N), strength, NORMAL_BC5, true);
}
#endif

#ifndef CUSTOM_SHADOW
// The marks on a mesh that takes them. Its triangles stay as they are, so the relief comes from looking into the marks.
void meshGroundMarks(vec3 position, vec3 geometricNormal, inout vec3 N, inout vec3 albedo, inout float occlusion) {
    vec3 dx = dFdx(position), dy = dFdy(position);
    if (objects.data[instanceIndex].triplanar.w < 2.0 || geometricNormal.y < 0.5) return;
    groundMarkSurface(position, dx, dy, 1.0, true, N, albedo, occlusion);
}
#endif

void main() {
#ifndef CUSTOM_SHADOW
    if (debugView != 0) debugLod = int(object.features >> MESH_LOD_SHIFT) - 1;
#endif
#ifdef CUSTOM_SURFACE
    SurfaceOutput result = evaluateSurface();
    result.alpha = clamp(result.alpha, 0.0, 1.0);
    if (result.alpha < object.surface.w) discard;
#ifndef CUSTOM_SHADOW
    float roughness = clamp(result.roughness, 0.045, 1.0);
    float metallic = clamp(result.metallic, 0.0, 1.0);
    vec3 geometric = normalize(worldNormal);
    vec3 N = geometric;
    if (surfacePass != 1) {
        vec3 T = worldTangent.xyz - N * dot(N, worldTangent.xyz);
        if (dot(T, T) < 1e-8) T = cross(abs(N.y) < 0.99 ? vec3(0, 1, 0) : vec3(1, 0, 0), N);
        T = normalize(T);
        vec3 B = cross(N, T) * (worldTangent.w < 0.0 ? -1.0 : 1.0);
        N = normalize(mat3(T, B, N) * result.normal);
    }
    if ((object.features & SKIP_DECALS) == 0u) applyDecals(worldPosition, geometric, object.receiverMask, N, result.albedo, metallic, roughness);
#ifdef SCREEN_PREPASS
    vec3 screenNormal = N;
#endif
    weatherSurface(worldPosition, geometric, N, result.albedo, metallic, roughness);
    meshGroundMarks(worldPosition, geometric, N, result.albedo, result.occlusion);
#ifdef SCREEN_PREPASS
    if (surfacePass == 1) {
        outColor = packScreenSurface(roughness, screenNormal);
        outVelocity = screenVelocity(frame.viewProjection * vec4(worldPosition, 1.0), previousClip);
        return;
    }
#endif

#ifdef CUSTOM_UNLIT
    vec3 color = result.albedo;
    if (debugView != 0)
#else
    vec3 color;
#endif
    color = lightSurface(worldPosition, N, geometric, result.albedo, metallic, roughness,
        clamp(result.occlusion, 0.0, 1.0), object.toon);
    outColor = vec4(applySurfaceAtmosphere(color + result.emissive, worldPosition), result.alpha);
#ifdef WEIGHTED_TRANSPARENCY
    weightTransparency(worldPosition);
#endif
#endif
#else
#ifdef DISPLACEMENT_FRAGMENT
    evaluateDisplacement();
#else
    mapSurface(worldPosition, worldNormal, texCoord);
#endif
    vec4 base = baseSurface(albedoTexture);
    if (base.a < objects.data[instanceIndex].surface.w) discard;
    vec3 albedo = base.rgb;
    vec3 mr = sampleSurface(metallicRoughnessTexture).rgb;
    float metallic = objects.data[instanceIndex].surface.x * mr.b;
    float roughness = max(objects.data[instanceIndex].surface.y * mr.g, 0.045); // Zero roughness makes the highlight vanish.
#if defined(MESH_DYNAMIC_LAYERS) && !defined(DISPLACEMENT_FRAGMENT)
    applyDynamicLayers(albedo, metallic, roughness);
#endif

    vec3 geometric = normalize(surfaceGeometricNormal);
    vec3 N = surfacePass == 1 ? geometric : surfaceNormal();
    if ((object.features & SKIP_DECALS) == 0u) applyDecals(surfacePosition, geometric, object.receiverMask, N, albedo, metallic, roughness);
#ifdef SCREEN_PREPASS
    vec3 screenNormal = N;
#endif
    weatherSurface(surfacePosition, geometric, N, albedo, metallic, roughness);
    float marked = 1.0;
    meshGroundMarks(surfacePosition, geometric, N, albedo, marked);
#ifdef SCREEN_PREPASS
    if (surfacePass == 1) {
        outColor = packScreenSurface(roughness, screenNormal);
        vec4 prior = previousClip;
#ifdef DISPLACEMENT_DEPTH
        prior += frame.previousViewProjection * vec4(reliefPreviousOffset, 0.0);
#endif
        outVelocity = screenVelocity(frame.viewProjection * vec4(surfacePosition, 1.0), prior);
        return;
    }
#endif

    // Occlusion is baked ambient shadowing, so it must not dim direct light.
    float occlusion = marked * mix(1.0, sampleSurface(occlusionTexture).r, objects.data[instanceIndex].emissive.a);
    if (debugView != 0) {
        vec2 dx, dy;
        mappedGradients(dx, dy);
        debugTexture(albedoTexture, dx, dy, surfacePosition);
    }
    vec3 color = lightSurface(surfacePosition, N, geometric, albedo, metallic, roughness, occlusion, object.toon);
    color += objects.data[instanceIndex].emissive.rgb * sampleSurface(emissiveTexture).rgb;
#ifdef PLANAR_MIRROR
    if (debugView == 0) color = planarMirror(color, worldPosition, N, sampleNormalMap(normalTexture).xy * 2.0 - 1.0);
#endif

    outColor = vec4(applySurfaceAtmosphere(color, surfacePosition), base.a);
#ifdef WEIGHTED_TRANSPARENCY
    weightTransparency(surfacePosition);
#endif
#endif
}
