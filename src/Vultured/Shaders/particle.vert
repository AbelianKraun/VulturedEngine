#version 450
// Camera-facing quad per instance. Deliberately standalone: it needs only the view-projection and
// camera axes, which arrive in push constants, so it does not depend on the shared frame block.

layout(push_constant) uniform Particles {
    mat4 viewProjection;
    vec4 right;
    vec4 up;
    vec4 params; // x = additive, y/z = camera near/far
} particles;

layout(location = 0) in vec4 inPositionSize; // xyz = centre, w = size
layout(location = 1) in vec4 inColor;
layout(location = 2) in vec2 inRotationSoftness;

layout(location = 0) out vec2 uv;
layout(location = 1) out vec4 color;
layout(location = 2) flat out float softnessDistance;

const vec2 corners[6] = vec2[](
    vec2(-0.5, -0.5), vec2(0.5, -0.5), vec2(0.5, 0.5),
    vec2(-0.5, -0.5), vec2(0.5, 0.5), vec2(-0.5, 0.5));

void main() {
    vec2 corner = corners[gl_VertexIndex];
    float s = sin(inRotationSoftness.x);
    float c = cos(inRotationSoftness.x);
    vec2 rotated = vec2(corner.x * c - corner.y * s, corner.x * s + corner.y * c);
    vec3 world = inPositionSize.xyz
        + (particles.right.xyz * rotated.x + particles.up.xyz * rotated.y) * inPositionSize.w;
    gl_Position = particles.viewProjection * vec4(world, 1.0);
    uv = vec2(corner.x + 0.5, 0.5 - corner.y);
    color = inColor;
    softnessDistance = inRotationSoftness.y;
}
