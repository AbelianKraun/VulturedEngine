#version 450
#define FRAME_ONLY
#include "common.glsl"
#include "soft_particles.glsl"
#include "fog_grid.glsl"
#include "fog_surface.glsl"
#include "sprite_surface.glsl"

layout(location = 0) out vec4 outColor;

void main() {
    vec4 texel = sampleSprite(spriteTexture) * color;
    if (texel.a <= 0.0) discard;
    outColor = vec4(applyFog(texel.rgb, fragmentViewDepth()), texel.a);
}
