#version 450
#define VULTURED_TOON_CONSTANTS
#include "common.glsl"
#include "surface_mapping.glsl"
#include "fog_grid.glsl"
#include "fog_surface.glsl"
#include "surface_lighting.glsl"

layout(set = 1, binding = 0) uniform sampler2D albedoTexture;
layout(location = 0) in vec3 worldPosition;
layout(location = 1) in vec2 texCoord;
layout(location = 2) in vec3 surfaceNormal;
layout(location = 0) out vec4 outColor;

void main() {
    mapSurface(worldPosition, surfaceNormal, texCoord);
    if (objects.data[instanceIndex].surface.w > 0.0 && sampleSurface(albedoTexture).a * objects.data[instanceIndex].baseColor.a < objects.data[instanceIndex].surface.w)
        discard;
    outColor = vec4(applySurfaceAtmosphere(object.outline.rgb, worldPosition), 1.0);
}
