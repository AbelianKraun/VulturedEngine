#version 450
#include "common.glsl"

layout(location = 0) in vec3 inPosition;

void main() {
    gl_Position = depthPassProjection() * objects.data[gl_InstanceIndex].model * vec4(inPosition, 1.0);
}
