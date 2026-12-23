#version 450

// The shadow map of the 2D lights: one row per light, one column per direction around it. An edge covers the columns of
// the directions it blocks. See ShadowEdge2D in Light2DPacker.cs.
layout(location = 0) in vec4 inEdge; // both ends, relative to the light
layout(location = 1) in vec4 inRow; // x = row, y = distance that depth 1 stands for

layout(location = 0) flat out vec4 edge;
layout(location = 1) flat out float range;

const float PI = 3.14159265;
const float ROWS = 256.0;
const vec2 corners[6] = vec2[](vec2(0, 0), vec2(1, 0), vec2(1, 1), vec2(0, 0), vec2(1, 1), vec2(0, 1));

void main() {
    vec2 corner = corners[gl_VertexIndex % 6];
    vec2 a = inEdge.xy, b = inEdge.zw;
    float angle = atan(a.y, a.x);
    float turn = atan(a.x * b.y - a.y * b.x, dot(a, b));
    // The second copy is a full turn away: the part of an edge across the seam at half a turn.
    float seam = gl_VertexIndex < 6 ? 0.0 : (angle + turn * 0.5 > 0.0 ? -2.0 : 2.0);
    gl_Position = vec4((angle + turn * corner.x) / PI + seam, (inRow.x + corner.y) / ROWS * 2.0 - 1.0, 0.5, 1.0);
    edge = inEdge;
    range = inRow.y;
}
