#version 450
#include "trail_push.glsl"
#define FRAME_ONLY
#include "common.glsl"
#include "soft_particles.glsl"
#include "fog_grid.glsl"
#include "fog_surface.glsl"

layout(set = 1, binding = 0) uniform sampler2D ribbon;
layout(location = 0) in vec4 color;
layout(location = 1) in vec2 uv;
layout(location = 0) out vec4 outColor;

void main() {
    if (debugView != 0) {
        outColor = OVERDRAW_LAYER;
        return;
    }
    vec4 texel = texture(ribbon, uv) * color;
    float fragmentDepth = viewDepthAt(gl_FragCoord.z, trail.params.xy);
    if (trail.params.w > 0.0) {
        float opaque = sceneDeviceDepth();
        if (opaque < 1.0)
            texel.a *= softFade(viewDepthAt(opaque, trail.params.xy), fragmentDepth, trail.params.w);
    }

    vec4 fog = sampleFog(fragmentDepth);
    outColor = trail.additive != 0
        ? vec4(texel.rgb * (texel.a * fog.a), texel.a)
        : vec4(texel.rgb * fog.a + fog.rgb, texel.a);
}
