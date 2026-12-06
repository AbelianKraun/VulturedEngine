#version 450
#include "screen_space.glsl"

layout(location = 0) in vec2 uv;
layout(location = 0) out vec4 result;
layout(set = 0, binding = 2) uniform sampler2D halfEffect;
layout(constant_id = 0) const int effect = 0;

void main() {
    result = effect == 0 ? vec4(1.0) : vec4(0.0);
    ivec2 pixel = ivec2(gl_FragCoord.xy);
    float depth = depthAt(pixel);
    if (depth >= 1.0) return;
    vec3 center = viewPosition(uv, depth);
    vec3 normal = viewNormal(pixel, depth, center);
    ivec2 size = textureSize(halfEffect, 0);
    vec2 halfPixel = uv * vec2(size) - 0.5;
    ivec2 origin = ivec2(floor(halfPixel));
    vec4 sum = vec4(0.0);
    float total = 0.0;
    for (int y = 0; y <= 1; ++y) {
        for (int x = 0; x <= 1; ++x) {
            ivec2 samplePixel = origin + ivec2(x, y);
            ivec2 tap = clamp(samplePixel, ivec2(0), size - 1);
            ivec2 tapPixel = fullPixel((vec2(tap) + 0.5) / vec2(size));
            float tapDepth = depthAt(tapPixel);
            if (tapDepth >= 1.0) continue;
            vec2 bilinear = 1.0 - abs(vec2(samplePixel) - halfPixel);
            float weight = bilinear.x * bilinear.y
                * surfaceWeight(center, normal, viewPosition(fullUv(tapPixel), tapDepth));
            sum += texelFetch(halfEffect, tap, 0) * weight;
            total += weight;
        }
    }
    if (total > 0.01) result = sum / total;
}
