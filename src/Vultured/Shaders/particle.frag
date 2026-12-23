#version 450
#define FRAME_ONLY
#include "common.glsl"
#include "soft_particles.glsl"
#include "fog_grid.glsl"
#include "fog_surface.glsl"

layout(push_constant) uniform Particles {
    mat4 viewProjection;
    vec4 right;
    vec4 up;
    vec4 params; // x = additive, y/z = camera near/far
    vec4 eye;
} particles;

layout(set = 1, binding = 0) uniform sampler2D sprite;

layout(location = 0) in vec2 uv;
layout(location = 1) in vec4 color;
layout(location = 2) flat in float softnessDistance;

layout(location = 0) out vec4 outColor;

void main() {
    if (debugView != 0) {
        outColor = OVERDRAW_LAYER;
        return;
    }
    vec4 texel = texture(sprite, uv) * color;
    if (softnessDistance > 0.0) {
        float sceneDepth = sceneDeviceDepth();
        if (sceneDepth < 1.0) {
            texel.a *= softFade(viewDepthAt(sceneDepth, particles.params.yz),
                viewDepthAt(gl_FragCoord.z, particles.params.yz), softnessDistance);
        }
    }
    // The additive blend factors are One/One, so coverage has to be folded into the colour here.
    vec4 fog = sampleFog(fragmentViewDepth());
    outColor = particles.params.x > 0.5
        ? vec4(texel.rgb * (texel.a * fog.a), texel.a)
        : vec4(texel.rgb * fog.a + fog.rgb, texel.a);
}
