#version 450
#define FRAME_ONLY
#include "common.glsl"
#include "fluid.glsl"
#include "fluid_trace.glsl"

layout(location = 0) out vec2 outThickness; // x = metres of liquid, y = metres times speed in m/s

// Spheres packed at rest spacing fill about half the space, so the summed chords are doubled (FluidRenderer.PackingScale).
const float packing = 1.9;

void main() {
    vec3 origin, direction;
    vec2 hits;
    if (!traceSphere(origin, direction, hits)) discard;
    float chord = min(hits.y, opaqueDistance(origin, direction)) - hits.x;
    if (chord <= 0.0) discard;
    outThickness = vec2(chord, chord * speed) * packing;
}
