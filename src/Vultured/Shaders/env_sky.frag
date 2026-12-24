#version 450
#include "common.glsl"
#include "clouds.glsl"
#include "ibl_common.glsl"
#include "atmosphere_coordinates.glsl"
#include "atmosphere_sky.glsl"

// Renders the procedural sky into one cube face. The face index travels in object.shadowCascade.
// The sun disc is left out on purpose: the sun is already lit analytically, so baking it in would count it twice.

layout(location = 0) in vec2 uv;
layout(location = 0) out vec4 outColor;

void main() {
    vec3 direction = normalize(cubeDirection(object.shadowCascade, uv));
    vec3 tint = frame.weatherDrift.z > 0.0 ? frame.weatherLook.rgb : vec3(1.0);
    vec3 color = frame.physicalSun.w > 0.0 ? atmosphereSky(direction).rgb * tint : skyRadiance(direction);
    float distance;
    float jitter = cloudJitter(gl_FragCoord.xy, 0.0);
    vec4 clouds = marchClouds(frame.cameraPosition.xyz, direction, jitter, 16, distance);
    outColor = vec4(color * clouds.a + clouds.rgb, 1.0);
}
