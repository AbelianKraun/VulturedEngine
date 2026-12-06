#version 450
#include "common.glsl"
#include "ibl_common.glsl"

// Renders an equirectangular HDR image (bound like an albedo texture) into one cube face.

layout(set = 1, binding = 0) uniform sampler2D equirect;
layout(location = 0) in vec2 uv;
layout(location = 0) out vec4 outColor;

void main() {
    outColor = vec4(sampleEquirect(equirect, cubeDirection(object.shadowCascade, uv)), 1.0);
}
