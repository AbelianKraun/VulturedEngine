#version 450
#define VULTURED_TOON_CONSTANTS
#include "common.glsl"
#include "fog_grid.glsl"
#include "fog_surface.glsl"
#include "surface_lighting.glsl"

layout(set = 1, binding = 0) uniform sampler2D albedoTexture;
layout(location = 0) in vec3 worldPosition;
layout(location = 1) in vec2 texCoord;
layout(location = 0) out vec4 outColor;

void main() {
    if (object.surface.w > 0.0 && texture(albedoTexture, texCoord).a * object.baseColor.a < object.surface.w)
        discard;
    outColor = vec4(applySurfaceAtmosphere(object.outline.rgb, worldPosition), 1.0);
}
