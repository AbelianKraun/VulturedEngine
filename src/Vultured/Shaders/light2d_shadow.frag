#version 450

layout(location = 0) flat in vec4 edge;
layout(location = 1) flat in float range;

const float PI = 3.14159265;
const float DIRECTIONS = 2048.0;

void main() {
    float angle = (gl_FragCoord.x / DIRECTIONS * 2.0 - 1.0) * PI;
    vec2 direction = vec2(cos(angle), sin(angle));
    vec2 along = edge.zw - edge.xy;
    float across = direction.x * along.y - direction.y * along.x;
    float ends = min(length(edge.xy), length(edge.zw));
    float distance = abs(across) < 1e-9 ? ends : (edge.x * along.y - edge.y * along.x) / across;
    // Rounding at the ends of an edge seen from its side cannot take it past them.
    gl_FragDepth = clamp(distance, 0.0, max(length(edge.xy), length(edge.zw))) / range;
}
