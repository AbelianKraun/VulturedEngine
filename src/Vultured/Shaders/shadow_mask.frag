#version 450
#include "common.glsl"

layout(location = 0) in vec2 texCoord;

layout(set = 1, binding = 0) uniform sampler2D albedoTexture;

// Alpha-tested casters: the same cutoff test as mesh.frag, so the shadow has the surface's holes.
void main() {
    if (texture(albedoTexture, texCoord).a * object.baseColor.a < object.surface.w) discard;
}
