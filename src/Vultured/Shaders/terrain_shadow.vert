#version 450
#include "common.glsl"
#include "terrain_morph.glsl"

// Terrain vertices are already in world space, so unlike shadow.vert there is no per-object model matrix.
layout(location = 0) in vec3 inPosition;
layout(location = 3) in vec4 inMorphTarget;

void main() {
    vec3 position = vec3(inPosition.x, mix(inPosition.y, inMorphTarget.w, terrainMorphFactor()), inPosition.z);
    gl_Position = depthPassProjection() * vec4(position, 1.0);
}
