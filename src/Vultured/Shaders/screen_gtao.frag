#version 450
#include "screen_space.glsl"

layout(location = 0) in vec2 uv;
layout(location = 0) out float visibility;

float horizonIntegral(float h, float n) {
    return 0.25 * (cos(n) + 2.0 * h * sin(n) - cos(2.0 * h - n));
}

void main() {
    visibility = 1.0;
    ivec2 pixel = fullPixel(uv);
    float depth = depthAt(pixel);
    if (depth >= 1.0) return;

    vec2 centerUv = fullUv(pixel);
    vec3 point = viewPosition(centerUv, depth);
    vec3 normal = viewNormal(pixel, depth, point);
    vec3 toEye = normalize(-point);
    vec2 pixelSize = 1.0 / vec2(textureSize(depthImage, 0));
    float radius = screen.parameters.x;
    float pixelRadius = min(96.0, radius * abs(screen.projection[1][1]) / (-2.0 * point.z * pixelSize.y));
    if (pixelRadius < 1.0) return;

    // The spatial pattern and rotation depend only on integer pixel/frame indices.
    float noise = fract(dot(vec2(pixel & ivec2(3)), vec2(0.5, 0.25)));
    float rotation = screenPi * fract(noise + screen.temporal.z * 0.61803398875);
    float result = 0.0;
    const int slices = 3;
    const int steps = 4;
    for (int slice = 0; slice < slices; ++slice) {
        float angle = rotation + float(slice) * screenPi / float(slices);
        vec2 direction = vec2(cos(angle), sin(angle)) * pixelSize;
        vec3 tangent = viewPosition(centerUv + direction, depth) - point;
        tangent = normalize(tangent - dot(tangent, toEye) * toEye);
        vec2 projectedNormal = vec2(dot(normal, toEye), dot(normal, tangent));
        float projectedLength = length(projectedNormal);
        if (projectedLength < 1e-4) continue;
        float n = atan(projectedNormal.y, max(projectedNormal.x, 0.0));
        vec2 horizon = vec2(-1.0);
        for (int side = 0; side < 2; ++side) {
            for (int step = 0; step < steps; ++step) {
                float f = (float(step) + 0.5 + 0.4 * (noise - 0.5)) / float(steps);
                float offset = max(1.0, pixelRadius * f * f);
                vec2 sampleUv = centerUv + direction * offset * (side == 0 ? -1.0 : 1.0);
                if (!onScreen(sampleUv)) continue;
                ivec2 tap = fullPixel(sampleUv);
                float tapDepth = depthAt(tap);
                if (tapDepth >= 1.0) continue;
                vec3 delta = viewPosition(fullUv(tap), tapDepth) - point;
                float distance = length(delta);
                if (distance < 1e-4 || distance >= radius) continue;
                // Thin foreground surfaces stop occluding as they approach the radius.
                float falloff = 1.0 - smoothstep(0.35 * radius, radius, distance);
                horizon[side] = max(horizon[side], mix(-1.0, dot(delta / distance, toEye), falloff));
            }
        }
        float h0 = max(-acos(clamp(horizon.x, -1.0, 1.0)), n - 0.5 * screenPi);
        float h1 = min( acos(clamp(horizon.y, -1.0, 1.0)), n + 0.5 * screenPi);
        result += projectedLength * (horizonIntegral(h0, n) + horizonIntegral(h1, n));
    }
    visibility = clamp(result / float(slices), 0.0, 1.0);
}
