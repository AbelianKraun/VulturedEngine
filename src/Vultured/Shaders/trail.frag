#version 450
#include "trail_push.glsl"
#include "soft_particles.glsl"
#define FRAME_ONLY
#include "common.glsl"
#include "fog_grid.glsl"
#include "fog_surface.glsl"

layout(set = 1, binding = 0) uniform sampler2D ribbon;
layout(location = 0) in vec4 color;
layout(location = 1) in vec2 uv;
layout(location = 0) out vec4 outColor;

float viewDepth(float depth) {
    return trail.params.z > 0.5
        ? mix(trail.params.x, trail.params.y, depth)
        : linearDepth(depth, trail.params.xy);
}

void main() {
    vec4 texel = texture(ribbon, uv) * color;
    float fragmentDepth = viewDepth(gl_FragCoord.z);
    if (trail.params.w > 0.0) {
        float opaque = sceneDeviceDepth();
        if (opaque < 1.0)
            texel.a *= softFade(viewDepth(opaque), fragmentDepth, trail.params.w);
    }

    vec4 fog = sampleFog(fragmentDepth);
    outColor = trail.additive != 0
        ? vec4(texel.rgb * (texel.a * fog.a), texel.a)
        : vec4(texel.rgb * fog.a + fog.rgb, texel.a);
}
