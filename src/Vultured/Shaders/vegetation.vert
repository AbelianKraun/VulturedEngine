#version 450
#include "common.glsl"
#include "vegetation.glsl"

layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inUv; // x = 0 for trunk, 1 for leaves

layout(location = 0) out vec3 worldPosition;
layout(location = 1) out vec3 worldNormal;
layout(location = 2) out float part;
layout(location = 3) out float heightFraction;
layout(location = 4) out float tint;

void main() {
    worldPosition = plantWorldPosition(inPosition);
    worldNormal = plantNormal(inNormal);
    part = inUv.x;
    heightFraction = clamp(inPosition.y / max(plantHeight, 0.1), 0.0, 1.0);
    tint = inVariation.y;
    gl_Position = frame.viewProjection * vec4(worldPosition, 1.0);
}
