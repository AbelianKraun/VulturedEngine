#version 450
#define FRAME_ONLY
#include "common.glsl"
#include "fluid.glsl"

layout(location = 0) in vec2 uv;
layout(location = 0) out vec2 outSurface;

layout(set = 3, binding = 0) uniform sampler2D surfaceDepth;

// One direction of a separable, depth-range-limited Gaussian. As in the narrow-range filter (Truong and Yuksel 2018),
// samples more than a range away in depth from the centre are left out (the background, or liquid behind a silhouette),
// so the surface smooths without bleeding over its edges. Instead of clamping the rest, it fits a line through them.
// The kernel spans a fixed width in metres, so the result holds steady with distance.
void main() {
    ivec2 pixel = ivec2(gl_FragCoord.xy);
    vec2 centre = texelFetch(surfaceDepth, pixel, 0).rg;
    outSurface = centre;
    if (centre.x <= 0.0) return;
    Volume volume = volumes[int(centre.y + 0.5)];
    float scale = fluidOrthographic() ? fluid.right.w : fluid.right.w / centre.x;
    float radius = min(volume.smoothing.x * scale, 16.0);
    if (radius < 1.0) return;
    float range = volume.smoothing.x * 2.0;
    int taps = int(ceil(radius));
    float sigma = radius * 0.5;
    // Weighted sums for a straight-line fit z = a + b * i through the taps: the fitted a keeps slopes (a floor seen at a
    // grazing angle) and one-sided edges in place, where a plain average would pull them towards the camera.
    vec3 moments = vec3(1.0, 0.0, 0.0); // sum of w, w * i, w * i * i
    vec2 depths = vec2(centre.x, 0.0); // sum of w * z, w * z * i
    ivec2 limit = ivec2(fluid.target.xy) - 1;
    for (int i = -taps; i <= taps; i++) {
        if (i == 0) continue;
        float tap = texelFetch(surfaceDepth, clamp(pixel + ivec2(fluid.target.zw) * i, ivec2(0), limit), 0).r;
        if (tap <= 0.0 || abs(tap - centre.x) > range) continue;
        float x = float(i);
        float weight = exp(-x * x / (2.0 * sigma * sigma));
        moments += weight * vec3(1.0, x, x * x);
        depths += weight * tap * vec2(1.0, x);
    }
    float determinant = moments.x * moments.z - moments.y * moments.y;
    float slope = determinant > 1e-3 * moments.x * moments.z ? (moments.x * depths.y - moments.y * depths.x) / determinant : 0.0;
    outSurface = vec2((depths.x - slope * moments.y) / moments.x, centre.y);
}
