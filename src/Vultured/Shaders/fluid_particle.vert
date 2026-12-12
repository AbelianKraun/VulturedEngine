#version 450
#define FRAME_ONLY
#include "common.glsl"
#include "fluid.glsl"

layout(location = 0) out vec3 worldPosition;
layout(location = 1) flat out vec4 sphere; // xyz = centre, w = radius
layout(location = 2) flat out float speed;

// A quad facing the eye that just covers the sphere's silhouette, so the fragment shader can trace the sphere exactly.
// The pass scales the radius (target.z): the depth pass draws the spheres overlapping so they merge into one surface,
// the thickness pass at their true size, which leaves the overlap as a thin, fading rim.
void main() {
    vec4 particle = particles[gl_InstanceIndex];
    float radius = volumes[int(fluid.up.w)].surface.x * fluid.target.z;
    vec3 axis;
    float halfSize = radius;
    if (fluidOrthographic()) axis = -fluidForward();
    else {
        vec3 toEye = fluid.camera.xyz - particle.xyz;
        float distance = length(toEye);
        axis = toEye / max(distance, 1e-5);
        // A drop at the lens would fill the screen with one sphere: drop it before it gets that close.
        halfSize = distance > max(radius * 6.0, 0.3) ? radius * distance / sqrt(distance * distance - radius * radius) : 0.0;
    }
    vec3 side = normalize(cross(fluid.up.xyz, axis));
    vec3 lift = cross(axis, side);
    vec2 corner = vec2(gl_VertexIndex & 1, gl_VertexIndex >> 1) * 2.0 - 1.0;
    worldPosition = particle.xyz + (side * corner.x + lift * corner.y) * halfSize;
    sphere = vec4(particle.xyz, radius);
    speed = particle.w;
    gl_Position = frame.viewProjection * vec4(worldPosition, 1.0);
}
