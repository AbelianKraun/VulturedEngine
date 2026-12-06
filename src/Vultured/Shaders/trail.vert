#version 450
#include "trail_push.glsl"

layout(location = 0) in vec3 position;
layout(location = 1) in vec4 inColor;
layout(location = 2) in vec2 inUv;

layout(location = 0) out vec4 color;
layout(location = 1) out vec2 uv;

void main() {
    gl_Position = trail.viewProjection * vec4(position, 1.0);
    color = inColor;
    uv = inUv;
}
