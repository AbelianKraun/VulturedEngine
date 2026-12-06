#version 450
#include "common.glsl"
#include "fog_grid.glsl"
#include "fog_surface.glsl"
#include "ibl_common.glsl"

// Sky drawn from an equirectangular HDR image instead of the procedural sky.

layout(set = 1, binding = 0) uniform sampler2D equirect;
layout(location = 0) in vec3 viewRay;
layout(location = 0) out vec4 outColor;

void main() {
    outColor = vec4(applyFog(sampleEquirect(equirect, viewRay), fogSliceDepth(frame.fogGrid.x)), 1.0);
}
