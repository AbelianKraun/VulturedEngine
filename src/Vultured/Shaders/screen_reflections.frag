#version 450
#include "screen_space.glsl"

layout(location = 0) in vec2 uv;
layout(location = 0) out vec4 reflection;
layout(set = 0, binding = 2) uniform sampler2D previousDepth;
layout(set = 0, binding = 3) uniform sampler2D roughnessImage;
layout(set = 0, binding = 4) uniform sampler2D depthBounds;
layout(set = 0, binding = 5) uniform sampler2D previousHdr;

vec3 project(vec3 p) {
    vec4 clip = screen.projection * vec4(p, 1.0);
    return vec3(clip.xy / clip.w * 0.5 + 0.5, clip.z / clip.w);
}

float edgeFade(vec2 p) {
    vec2 edge = min(p, 1.0 - p);
    return smoothstep(0.0, screen.reflectionFade.x, min(edge.x, edge.y));
}

// NDC depth is affine along the projected line. Traverse cell boundaries in that space and use view
// depth for the thickness test. Level -1 is the full-resolution prepass depth.
bool trace(vec3 from, vec3 to, vec3 ray, out vec2 hitUv, out float travel) {
    vec3 start = project(from);
    vec3 delta = project(to) - start;
    float pixels = length(delta.xy * vec2(textureSize(depthImage, 0)));
    if (pixels <= 2.0) return false;
    float epsilon = 0.001 / pixels;
    float t = 1.5 / pixels;
    int maxLevel = min(5, textureQueryLevels(depthBounds) - 1);
    int level = min(1, maxLevel);
    vec2 inverseDirection = vec2(
        abs(delta.x) > 1e-8 ? 1.0 / delta.x : 1e20,
        abs(delta.y) > 1e-8 ? 1.0 / delta.y : 1e20);

    for (int i = 0; i < 96 && t < 1.0; ++i) {
        vec3 current = start + delta * t;
        if (!onScreen(current.xy) || current.z < 0.0 || current.z >= 1.0) break;

        ivec2 size = level >= 0 ? textureSize(depthBounds, level) : textureSize(depthImage, 0);
        ivec2 cell = min(ivec2(current.xy * vec2(size)), size - 1);
        vec2 boundary = (vec2(cell) + step(vec2(0.0), delta.xy)) / vec2(size);
        vec2 cellExit = (boundary - start.xy) * inverseDirection;
        if (abs(delta.x) <= 1e-8) cellExit.x = 1.0;
        if (abs(delta.y) <= 1e-8) cellExit.y = 1.0;
        float exitT = min(max(min(cellExit.x, cellExit.y), t + epsilon), 1.0);
        float exitZ = min(start.z + delta.z * exitT, 1.0);
        float minRayDepth = viewDepth(min(current.z, exitZ));
        float maxRayDepth = viewDepth(max(current.z, exitZ));
        float thickness = screen.parameters.z + 0.003 * minRayDepth;
        vec2 scene = level >= 0 ? texelFetch(depthBounds, cell, level).rg : vec2(depthAt(cell));
        bool intersects = scene.x < 1.0 && viewDepth(scene.x) <= maxRayDepth
            && viewDepth(scene.y) + thickness >= minRayDepth;

        if (intersects && level >= 0) {
            --level;
            continue;
        }
        if (intersects) {
            float candidateT = abs(delta.z) > 1e-7 ? clamp((scene.x - start.z) / delta.z, t, exitT) : t;
            vec3 candidate = start + delta * candidateT;
            float penetration = viewDepth(candidate.z) - viewDepth(scene.x);
            vec3 target = viewPosition(fullUv(cell), scene.x);
            vec3 normal = viewNormal(cell, scene.x, target);
            if (penetration >= -0.001 && penetration < thickness && dot(normal, ray) < -0.05) {
                hitUv = fullUv(cell);
                travel = candidateT * pixels;
                return true;
            }
        }
        t = exitT + epsilon;
        level = min(level + 1, maxLevel);
    }
    return false;
}

void main() {
    reflection = vec4(0.0);
    if (screen.temporal.y == 0.0) return;
    ivec2 pixel = fullPixel(uv);
    float depth = depthAt(pixel);
    if (depth >= 1.0) return;
    float roughness = texelFetch(roughnessImage, pixel, 0).r;
    float confidence = 1.0 - smoothstep(screen.reflectionFade.y, screen.reflectionFade.z, roughness);
    if (confidence <= 0.0) return;

    vec3 p = viewPosition(fullUv(pixel), depth);
    vec3 n = viewNormal(pixel, depth, p);
    vec3 ray = reflect(normalize(p), n);
    vec3 from = p + n * max(0.015, -p.z * 0.001);
    float distance = screen.parameters.y;
    if (ray.z > 0.0) distance = min(distance, (-screen.temporal.w * 1.01 - from.z) / ray.z);
    if (distance <= 0.0) return;
    vec2 hit;
    float travel;
    if (!trace(from, from + ray * distance, ray, hit, travel)) return;

    vec3 hitPoint = viewPosition(hit, depthAt(fullPixel(hit)));
    vec2 sourceUv;
    if (!previousSurface(previousDepth, hitPoint, sourceUv)) return;
    confidence *= edgeFade(uv) * edgeFade(hit) * edgeFade(sourceUv);
    confidence *= 1.0 - smoothstep(0.75, 1.0, length(hitPoint - from) / screen.parameters.y);
    float coneRadius = 0.5 * roughness * roughness * travel;
    float lod = log2(max(1.0, coneRadius));
    reflection = vec4(textureLod(previousHdr, sourceUv, lod).rgb * confidence, confidence);
}
