#version 450
#define TESSELLATION_STAGE
#include "common.glsl"
#include "ground_marks.glsl"

// Splits the triangles of the terrain where marks lie, down to a few centimetres near the camera.
layout(vertices = 3) out;
layout(location = 0) in vec3 controlPosition[];
layout(location = 1) in vec3 controlNormal[];
layout(location = 2) in vec2 controlUv[];
layout(location = 3) in float controlSoft[];
layout(location = 0) out vec3 patchPosition[];
layout(location = 1) out vec3 patchNormal[];
layout(location = 2) out vec2 patchUv[];
layout(location = 3) out float patchSoft[];

// Depends on the two ends alone, and the same way round, so that neighbours agree about the edge they share.
float edgeFactor(vec3 a, vec3 b) {
    vec3 middle = 0.5 * (a + b);
    float size = distance(a.xz, b.xz);
    float nearest = max(distance(middle.xz, frame.groundSnow.yz) - 0.5 * size, 0.0);
    if (nearest > frame.groundMarks.z) return 1.0;
    float level = clamp(log2(size / frame.groundMarks.y), 0.0, log2(GROUND_MARK_TEXELS));
    float marked = textureLod(groundMarkMap, middle.xz * frame.groundMarks.x, level).g
        + textureLod(groundMarkMap, a.xz * frame.groundMarks.x, level).g + textureLod(groundMarkMap, b.xz * frame.groundMarks.x, level).g;
    if (marked <= 0.0) return 1.0;
    return clamp(size / max(1.25 * frame.groundMarks.y, 0.011 * distance(middle, frame.cameraPosition.xyz)), 1.0, 64.0);
}

bool outsideFrustum(vec3 a, vec3 b, vec3 c) {
    mat4 rows = transpose(frame.viewProjection);
    vec4 planes[5] = vec4[](rows[3] + rows[0], rows[3] - rows[0], rows[3] + rows[1], rows[3] - rows[1], rows[3] - rows[2]);
    for (int i = 0; i < 5; i++)
        if (max(dot(planes[i], vec4(a, 1)), max(dot(planes[i], vec4(b, 1)), dot(planes[i], vec4(c, 1)))) < -length(planes[i].xyz)) return true;
    return false;
}

void main() {
    patchPosition[gl_InvocationID] = controlPosition[gl_InvocationID];
    patchNormal[gl_InvocationID] = controlNormal[gl_InvocationID];
    patchUv[gl_InvocationID] = controlUv[gl_InvocationID];
    patchSoft[gl_InvocationID] = controlSoft[gl_InvocationID];
    if (gl_InvocationID != 0) return;
    vec3 a = controlPosition[0], b = controlPosition[1], c = controlPosition[2];
    if (outsideFrustum(a, b, c)) {
        gl_TessLevelOuter[0] = gl_TessLevelOuter[1] = gl_TessLevelOuter[2] = 0.0;
        gl_TessLevelInner[0] = 0.0;
        return;
    }
    gl_TessLevelOuter[0] = edgeFactor(b, c);
    gl_TessLevelOuter[1] = edgeFactor(c, a);
    gl_TessLevelOuter[2] = edgeFactor(a, b);
    gl_TessLevelInner[0] = max(gl_TessLevelOuter[0], max(gl_TessLevelOuter[1], gl_TessLevelOuter[2]));
}
