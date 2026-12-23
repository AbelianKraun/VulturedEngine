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
    texel.rgb += emission();
    vec4 fog = sampleFog(fragmentViewDepth());
    outColor = spriteAdds() ? vec4(texel.rgb * (texel.a * fog.a), 0.0) : vec4(texel.rgb * fog.a + fog.rgb, texel.a);
}
