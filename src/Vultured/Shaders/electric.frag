#version 450
#define FRAME_ONLY
#include "common.glsl"
#include "soft_particles.glsl"
#include "fog_grid.glsl"
#include "fog_surface.glsl"

layout(location = 0) in vec2 uv;
layout(location = 1) flat in vec3 radiance;
layout(location = 0) out vec4 outColor;

void main() {
    if (debugView != 0) {
        outColor = OVERDRAW_LAYER;
        return;
    }
    float x = abs(uv.x);
    float core = 1.0 - smoothstep(0.05, 0.25, x);
    float halo = 0.20 * pow(max(1.0 - x, 0.0), 2.0);
    float fog = sampleFog(fragmentViewDepth()).a;
    outColor = vec4((mix(radiance, vec3(max(max(radiance.r, radiance.g), radiance.b)), 0.55) * core
        + radiance * halo) * fog, 1.0);
}
