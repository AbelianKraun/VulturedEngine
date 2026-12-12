#version 450
#define FRAME_ONLY
#include "common.glsl"
#include "fluid.glsl"
#include "fluid_trace.glsl"

layout(location = 0) out vec2 outSurface; // x = view depth (0 where there is no liquid), y = volume index

void main() {
    vec3 origin, direction;
    vec2 hits;
    if (!traceSphere(origin, direction, hits) || hits.x > opaqueDistance(origin, direction)) discard;
    vec3 position = origin + direction * hits.x;
    vec4 clip = frame.viewProjection * vec4(position, 1.0);
    gl_FragDepth = clamp(clip.z / clip.w, 0.0, 1.0);
    outSurface = vec2(max(viewDepthOf(position), 1e-4), fluid.up.w);
}
