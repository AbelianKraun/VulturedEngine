#version 450
#include "common.glsl"
#include "vegetation.glsl"

layout(location = 0) in vec3 inPosition;

void main() {
    gl_Position = frame.lightViewProjection[object.shadowCascade] * vec4(plantWorldPosition(inPosition), 1.0);
}
