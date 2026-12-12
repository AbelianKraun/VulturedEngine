// Shared by the liquid passes (FluidRenderer). The push block matches FluidRenderer.Constants and Volume matches VolumeLook.

layout(push_constant) uniform Fluid {
    vec4 camera; // xyz = position, w = 1 for an orthographic camera
    vec4 right; // xyz = camera right, w = pixels per metre at view depth 1 (at any depth when orthographic)
    vec4 up; // xyz = camera up, w = volume index of the draw
    vec4 target; // xy = pass target size in pixels; particle passes: z = sphere radius scale; smoothing: zw = step in texels
} fluid;

struct Volume {
    vec4 colorAbsorption; // rgb = tint, a = absorption per metre
    vec4 surface; // x = particle radius, y = refraction index, z = roughness, w = foam
    vec4 smoothing; // x = smoothing radius in metres
};

layout(std430, set = 2, binding = 0) readonly buffer Particles { vec4 particles[]; }; // xyz = centre, w = speed in m/s
layout(std430, set = 2, binding = 1) readonly buffer Volumes { Volume volumes[]; };

layout(set = 1, binding = 0) uniform sampler2D opaqueColor;
layout(set = 1, binding = 1) uniform sampler2D opaqueDepth;

vec3 fluidForward() {
    return cross(fluid.up.xyz, fluid.right.xyz);
}

bool fluidOrthographic() {
    return fluid.camera.w > 0.5;
}

// View depth: distance in front of the camera along its forward axis.
float viewDepthOf(vec3 position) {
    return dot(position - fluid.camera.xyz, fluidForward());
}

// Offset from the camera of the point at view depth 'depth' under the pixel coordinate 'pixel', from the camera basis
// rather than the inverse projection, so neighbouring pixels differ exactly.
vec3 offsetAt(vec2 pixel, float depth) {
    vec2 metres = (pixel - 0.5 * fluid.target.xy) / fluid.right.w;
    if (!fluidOrthographic()) metres *= depth;
    return fluidForward() * depth + fluid.right.xyz * metres.x - fluid.up.xyz * metres.y;
}

// View depth of the opaque scene at 'uv'; a huge value where only sky lies behind.
float opaqueViewDepth(vec2 uv) {
    float depth = textureLod(opaqueDepth, uv, 0.0).r;
    if (depth >= 1.0) return 1e30;
    vec4 hit = frame.inverseViewProjection * vec4(uv * 2.0 - 1.0, depth, 1.0);
    return viewDepthOf(hit.xyz / hit.w);
}
