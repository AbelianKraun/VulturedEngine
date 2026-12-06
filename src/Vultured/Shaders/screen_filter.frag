#version 450
#include "screen_space.glsl"

layout(location = 0) in vec2 uv;
layout(location = 0) out vec4 filtered;
layout(set = 0, binding = 2) uniform sampler2D previousDepth;
layout(set = 0, binding = 3) uniform sampler2D rawEffect;
layout(set = 0, binding = 4) uniform sampler2D previousEffect;
layout(constant_id = 0) const int effect = 0; // AO or premultiplied SSR

void main() {
    filtered = effect == 0 ? vec4(1.0) : vec4(0.0);
    ivec2 pixel = fullPixel(uv);
    float depth = depthAt(pixel);
    if (depth >= 1.0) return;

    vec3 point = viewPosition(fullUv(pixel), depth);
    vec3 normal = viewNormal(pixel, depth, point);
    ivec2 size = textureSize(rawEffect, 0);
    ivec2 center = ivec2(gl_FragCoord.xy);
    vec4 current = texelFetch(rawEffect, center, 0);
    vec4 low = current;
    vec4 high = current;
    vec4 sum = current;
    float total = 1.0;
    for (int y = -1; y <= 1; ++y) {
        for (int x = -1; x <= 1; ++x) {
            if (x == 0 && y == 0) continue;
            ivec2 tap = clamp(center + ivec2(x, y), ivec2(0), size - 1);
            ivec2 tapPixel = fullPixel((vec2(tap) + 0.5) / vec2(size));
            float tapDepth = depthAt(tapPixel);
            if (tapDepth >= 1.0) continue;
            float weight = surfaceWeight(point, normal, viewPosition(fullUv(tapPixel), tapDepth));
            vec4 value = texelFetch(rawEffect, tap, 0);
            weight *= effect == 0 ? 0.65 : 0.25;
            sum += value * weight;
            total += weight;
            if (weight > 0.04) {
                low = min(low, value);
                high = max(high, value);
            }
        }
    }

    filtered = sum / total;
    vec2 oldUv;
    float valid = effect == 0 ? screen.temporal.x : screen.temporal.y;
    if (valid > 0.0 && previousSurface(previousDepth, point, oldUv)) {
        ivec2 oldTap = ivec2(oldUv * vec2(size));
        // Validate the actual full-depth texel represented by the half-resolution history.
        ivec2 oldPixel = fullPixel((vec2(oldTap) + 0.5) / vec2(size));
        float oldDepth = texelFetch(previousDepth, oldPixel, 0).r;
        vec4 oldClip = screen.previousClipFromView * vec4(point, 1.0);
        if (oldDepth >= 1.0 || abs(viewDepth(oldDepth) - oldClip.w) > max(0.035, 0.02 * oldClip.w)) return;
        vec4 history = texelFetch(previousEffect, oldTap, 0);
        vec4 margin = effect == 0 ? vec4(0.025) : max((high - low) * 0.1, vec4(0.003));
        if (effect == 1 && high.a <= 0.001) return;
        filtered = mix(filtered, clamp(history, low - margin, high + margin), effect == 0 ? 0.85 : 0.65);
    }
}
