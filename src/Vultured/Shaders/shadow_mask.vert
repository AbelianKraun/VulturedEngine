#version 450
#include "common.glsl"

layout(location = 0) in vec3 inPosition;
layout(location = 2) in vec2 inTexCoord;

layout(location = 0) out vec2 texCoord;

void main() {
    texCoord = inTexCoord;
    gl_Position = depthPassProjection() * objects.data[gl_InstanceIndex].model * vec4(inPosition, 1.0);
}
