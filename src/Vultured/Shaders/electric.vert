#version 450
#define FRAME_ONLY
#include "common.glsl"

layout(location = 0) in vec4 startWidth;
layout(location = 1) in vec4 end;
layout(location = 2) in vec4 color;
layout(location = 0) out vec2 uv;
layout(location = 1) flat out vec3 radiance;

const vec2 corners[6] = vec2[](vec2(-1, 0), vec2(1, 0), vec2(1, 1), vec2(-1, 0), vec2(1, 1), vec2(-1, 1));

void main() {
    uv = corners[gl_VertexIndex];
    vec3 a = startWidth.xyz;
    vec3 b = end.xyz;
    vec3 axis = normalize(b - a);
    vec3 center = mix(a, b, uv.y);
    vec3 side = cross(axis, frame.cameraPosition.xyz - (a + b) * 0.5);
    float sideLength = dot(side, side);
    if (sideLength < 1e-8)
        side = cross(axis, abs(axis.y) < 0.9 ? vec3(0, 1, 0) : vec3(1, 0, 0));
    float width = max(startWidth.w, 0.001);
    vec3 world = center + normalize(side) * (uv.x * width * 2.7) + axis * ((uv.y * 2.0 - 1.0) * width * 0.67);
    gl_Position = frame.viewProjection * vec4(world, 1);
    radiance = color.rgb;
}
