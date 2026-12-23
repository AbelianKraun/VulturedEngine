#version 450
#include "common.glsl"
#include "surface_mapping.glsl"

layout(location = 0) in vec3 worldPosition;
layout(location = 1) in vec3 worldNormal;
layout(location = 2) in vec2 texCoord;

layout(set = 1, binding = 0) uniform sampler2D albedoTexture;

// Alpha-tested casters: the same cutoff test as mesh.frag, so the shadow has the surface's holes.
void main() {
    mapSurface(worldPosition, worldNormal, texCoord);
    if (sampleSurface(albedoTexture).a * objects.data[instanceIndex].baseColor.a < objects.data[instanceIndex].surface.w) discard;
}
