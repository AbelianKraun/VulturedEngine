#version 450
#include "common.glsl"

layout(location = 0) in vec3 root;
layout(location = 1) in uint shape;
layout(location = 2) in uint bend;
layout(location = 3) in uint tint;

layout(location = 0) out vec3 worldPosition;
layout(location = 1) flat out vec3 normal;
layout(location = 2) out vec2 bladeUv;
layout(location = 3) flat out vec4 colorAndSpecies;

void main() {
    int lod = int(object.baseColor.z);
    int pairs = lod == 0 ? 3 : 2;
    bool tip = lod != 2 && gl_VertexIndex == pairs * 2;
    float t = lod == 2 ? float(gl_VertexIndex / 2) : float(gl_VertexIndex / 2) / float(pairs);
    float side = tip ? 0.0 : ((gl_VertexIndex & 1) == 0 ? -1.0 : 1.0);
    float height = unpackHalf2x16(shape & 65535u).x;
    vec2 forward = unpackSnorm4x8(shape >> 16u).xy;
    vec2 right = vec2(forward.y, -forward.x);
    float width = object.baseColor.x;
    uint species = tint >> 24u;
    float taper = 1.0 - 0.8 * t;
    if (species == 1u) width *= 0.76;
    if (species == 2u) taper = t > 0.64 ? 1.8 : 0.48;
    if (lod == 2) {
        vec2 towardEye = frame.cameraPosition.xz - root.xz;
        if (dot(towardEye, towardEye) > 1e-6) forward = normalize(towardEye);
        right = vec2(forward.y, -forward.x);
        width = max(width * 5.0, height * 0.52);
        taper = 1.0;
    }

    // Cubic Bezier. The first control point is vertical, C2 starts the lean, and C3 carries the gust.
    vec2 lean = forward * 0.25 + 4.0 * unpackSnorm2x16(bend);
    vec2 displacement = height * (lean * (t * t * (0.66 + 0.34 * t)) + forward * (0.05 * t * t * (1.0 - t)));
    displacement += right * (0.5 * side * width * taper);
    worldPosition = root + vec3(displacement.x, height * t, displacement.y);
    normal = vec3(forward.x, 0, forward.y);
    bladeUv = vec2(0.5 + 0.5 * side, t);
    colorAndSpecies = vec4(unpackUnorm4x8(tint).rgb, float(species));
    gl_Position = frame.viewProjection * vec4(worldPosition, 1.0);
}
