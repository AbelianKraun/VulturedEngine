#version 450
// Camera-facing quad per instance, or a streak along the particle's velocity. Deliberately standalone: it needs only
// the view-projection, camera axes and eye, which arrive in push constants, so it does not depend on the shared frame block.

layout(push_constant) uniform Particles {
    mat4 viewProjection;
    vec4 right;
    vec4 up;
    vec4 params; // x = additive, y/z = camera near/far
    vec4 eye; // xyz = camera position, w = 1; or the direction towards an orthographic camera, w = 0
} particles;

layout(location = 0) in vec4 inPositionSize; // xyz = centre, w = size
layout(location = 1) in vec4 inColor;
layout(location = 2) in vec2 inRotationSoftness;
layout(location = 3) in vec3 inStretch; // tail to head along the velocity, zero for a round quad

layout(location = 0) out vec2 uv;
layout(location = 1) out vec4 color;
layout(location = 2) flat out float softnessDistance;

const vec2 corners[6] = vec2[](
    vec2(-0.5, -0.5), vec2(0.5, -0.5), vec2(0.5, 0.5),
    vec2(-0.5, -0.5), vec2(0.5, 0.5), vec2(-0.5, 0.5));

void main() {
    vec2 corner = corners[gl_VertexIndex];
    float size = inPositionSize.w;
    // The streak as seen from the eye: its part square to the view, so it shortens to a round quad when it points at the eye.
    vec3 toEye = normalize(particles.eye.xyz - inPositionSize.xyz * particles.eye.w);
    vec3 streak = inStretch - toEye * dot(inStretch, toEye);
    float len = length(streak);
    vec3 world;
    if (len > 1e-6) {
        vec3 along = streak / len;
        vec3 side = cross(along, toEye);
        // The head stays at the particle; the sprite's top leads and both ends are capped by half the size.
        world = inPositionSize.xyz - along * (0.5 * len) + side * (corner.x * size) + along * (corner.y * (size + len));
    } else {
        float s = sin(inRotationSoftness.x);
        float c = cos(inRotationSoftness.x);
        vec2 rotated = vec2(corner.x * c - corner.y * s, corner.x * s + corner.y * c);
        world = inPositionSize.xyz + (particles.right.xyz * rotated.x + particles.up.xyz * rotated.y) * size;
    }
    gl_Position = particles.viewProjection * vec4(world, 1.0);
    uv = vec2(corner.x + 0.5, 0.5 - corner.y);
    color = inColor;
    softnessDistance = inRotationSoftness.y;
}
