#version 450
#define TESSELLATION_STAGE
#include "common.glsl"
#include "ground_marks.glsl"

layout(triangles, fractional_even_spacing, cw) in;
layout(location = 0) in vec3 patchPosition[];
layout(location = 1) in vec3 patchNormal[];
layout(location = 2) in vec2 patchUv[];
layout(location = 3) in float patchSoft[];
layout(location = 0) out vec3 worldPosition;
layout(location = 1) out vec3 worldNormal;
layout(location = 2) out vec2 splatUv;
layout(location = 3) out float groundSoft;

#define interpolatePatch(value) (value[0] * gl_TessCoord.x + value[1] * gl_TessCoord.y + value[2] * gl_TessCoord.z)

void main() {
    worldPosition = interpolatePatch(patchPosition);
    worldNormal = interpolatePatch(patchNormal);
    splatUv = interpolatePatch(patchUv);
    groundSoft = interpolatePatch(patchSoft);
    float height = textureLod(groundMarkMap, worldPosition.xz * frame.groundMarks.x, 0.0).r;
    worldPosition.y += max(height, -groundSoft) * groundMarkFade(worldPosition.xz);
    gl_Position = frame.viewProjection * vec4(worldPosition, 1.0);
}
