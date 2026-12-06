#version 450
#define FRAME_ONLY
#include "common.glsl"

layout(set = 0, binding = 27) uniform sampler2D probeState;
layout(location = 0) out vec4 color;

void main() {
    ivec3 count = ivec3(frame.probeCountsDistance.xyz);
    int index = gl_InstanceIndex;
    int x = index % count.x;
    int row = index / count.x;
    ivec3 cell = ivec3(x, row % count.y, row / count.y);
    vec4 state = texelFetch(probeState, ivec2(x, row), 0);
    vec3 axis = vec3(0);
    axis[gl_VertexIndex / 2] = (gl_VertexIndex & 1) == 0 ? -0.065 : 0.065;
    vec3 position = frame.probeOriginSpacing.xyz + (vec3(cell) + state.xyz + axis) * frame.probeOriginSpacing.w;
    gl_Position = frame.viewProjection * vec4(position, 1.0);
    vec3 activeColor = length(state.xyz) > 0.02 ? vec3(0.1, 0.75, 1.0) : vec3(1.0, 0.82, 0.16);
    color = vec4(state.w > 0.0 ? activeColor : vec3(1.0, 0.12, 0.1), 1.0);
}
