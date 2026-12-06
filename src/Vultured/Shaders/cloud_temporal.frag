#version 450
#define CLOUD_PASS_CONSTANTS
#include "common.glsl"
#include "cloud_history.glsl"

layout(set = 1, binding = 0) uniform sampler2D currentCloud;
layout(set = 1, binding = 1) uniform sampler2D currentDistance;
layout(set = 1, binding = 2) uniform sampler2D previousCloud;
layout(set = 1, binding = 3) uniform sampler2D previousDistance;

layout(location = 0) in vec2 uv;
layout(location = 0) out vec4 resolvedCloud;

void main() {
    ivec2 pixel = ivec2(gl_FragCoord.xy);
    float distanceNow = texelFetch(currentDistance, pixel, 0).r;
    vec4 now = texelFetch(currentCloud, pixel, 0);
    resolvedCloud = now;
    if (history.previousCamera.w == 0.0 || distanceNow < 0.0) return;

    vec4 farPoint = frame.inverseViewProjection * vec4(uv * 2.0 - 1.0, 1.0, 1.0);
    vec3 direction = normalize(farPoint.xyz / farPoint.w - frame.cameraPosition.xyz);
    vec3 world = frame.cameraPosition.xyz + direction * (distanceNow > 0.0 ? distanceNow : 20000.0);
    world += history.windDeltaAndJitter.xyz;
    vec4 clip = history.previousViewProjection * vec4(world, 1.0);
    if (clip.w <= 0.0) return;
    vec2 oldUv = clip.xy / clip.w * 0.5 + 0.5;
    if (any(lessThan(oldUv, vec2(0))) || any(greaterThanEqual(oldUv, vec2(1)))) return;

    float expectedDistance = distance(world, history.previousCamera.xyz);
    vec4 oldDistances = textureGather(previousDistance, oldUv);
    if (any(lessThan(oldDistances, vec4(0.0)))) return; // Foreground in the previous footprint.
    if (distanceNow > 0.0 && any(greaterThan(abs(oldDistances - expectedDistance),
        vec4(max(500.0, expectedDistance * 0.20))))) return;
    vec4 old = textureLod(previousCloud, oldUv, 0.0);
    vec4 difference = abs(old - now);
    float radiance = max(max(now.r, now.g), now.b);
    if (difference.a > 0.38 || max(max(difference.r, difference.g), difference.b) > 0.16 + radiance * 0.4) return;

    // A cross footprint clips stale lighting while avoiding taps through the foreground silhouette.
    ivec2 limit = textureSize(currentCloud, 0) - 1;
    const ivec2 offsets[4] = ivec2[4](ivec2(-1, 0), ivec2(1, 0), ivec2(0, -1), ivec2(0, 1));
    vec4 lo = now, hi = now;
    for (int i = 0; i < 4; i++) {
        ivec2 p = clamp(pixel + offsets[i], ivec2(0), limit);
        if (texelFetch(currentDistance, p, 0).r < 0.0) continue;
        vec4 sampleCloud = texelFetch(currentCloud, p, 0);
        lo = min(lo, sampleCloud);
        hi = max(hi, sampleCloud);
    }
    resolvedCloud = mix(now, clamp(old, lo, hi), 0.85);
}
