#version 450
#define TESSELLATION_STAGE
#include "common.glsl"
#include "displacement_projection.glsl"

layout(vertices = 3) out;
layout(location = 0) in vec3 controlPosition[];
layout(location = 1) in vec3 controlNormal[];
layout(location = 2) in vec2 controlUv[];
layout(location = 3) in vec4 controlTangent[];
layout(location = 4) in vec3 controlPrevious[];
layout(location = 5) flat in ivec2 controlInstancePass[];
layout(location = 6) in vec3 controlPreviousNormal[];
layout(location = 7) in vec4 controlColor[];
layout(location = 0) out vec3 patchPosition[];
layout(location = 1) out vec3 patchNormal[];
layout(location = 2) out vec2 patchUv[];
layout(location = 3) out vec4 patchTangent[];
layout(location = 4) out vec3 patchPrevious[];
layout(location = 5) patch out ivec2 patchInstancePass;
layout(location = 6) out vec3 patchPreviousNormal[];
layout(location = 7) out vec4 patchColor[];

float edgeFactor(vec3 a, vec3 b, float maximum) {
    vec4 clipA = frame.viewProjection * vec4(a, 1.0);
    vec4 clipB = frame.viewProjection * vec4(b, 1.0);
    if (min(clipA.w, clipB.w) <= 1e-4) return maximum;
    vec2 pixels = (clipA.xy / clipA.w - clipB.xy / clipB.w) * frame.lightView.xy * 0.5;
    float distanceToEdge = distance((a + b) * 0.5, frame.cameraPosition.xyz);
    return clamp(length(pixels) / (3.0 * max(1.0, distanceToEdge / 16.0)), 1.0, maximum);
}

bool outsidePlane(vec4 plane, vec3 a, vec3 b, vec3 c, float padding) {
    float limit = -padding * length(plane.xyz);
    return max(dot(plane, vec4(a, 1)), max(dot(plane, vec4(b, 1)), dot(plane, vec4(c, 1)))) < limit;
}

bool outsideFrustum(mat4 rows, vec3 a, vec3 b, vec3 c, float padding) {
    return outsidePlane(rows[3] + rows[0], a, b, c, padding)
        || outsidePlane(rows[3] - rows[0], a, b, c, padding)
        || outsidePlane(rows[3] + rows[1], a, b, c, padding)
        || outsidePlane(rows[3] - rows[1], a, b, c, padding)
        || outsidePlane(rows[2], a, b, c, padding)
        || outsidePlane(rows[3] - rows[2], a, b, c, padding);
}

bool backFacingOrthographic(mat4 rows, mat3 normalMatrix) {
    if (patchInstancePass.y == -2 || any(notEqual(rows[3].xyz, vec3(0)))) return false;
    vec3 reference = normalize(normalMatrix * controlNormal[0]);
    // Only reject a displaced patch if its vertex normals are parallel to the projection rays.
    // In this case displacement cannot flip the projected winding. Other backfaces are raster-culled.
    for (int i = 0; i < 3; ++i) {
        vec3 n = normalize(normalMatrix * controlNormal[i]);
        if (dot(n, reference) < 0.99 || abs(dot(normalize(rows[0].xyz), n)) > 1e-6 || abs(dot(normalize(rows[1].xyz), n)) > 1e-6)
            return false;
    }
    vec2 e0 = gl_in[1].gl_Position.xy - gl_in[0].gl_Position.xy;
    vec2 e1 = gl_in[2].gl_Position.xy - gl_in[0].gl_Position.xy;
    return e0.x * e1.y - e0.y * e1.x > 0;
}

void main() {
    patchPosition[gl_InvocationID] = controlPosition[gl_InvocationID];
    patchNormal[gl_InvocationID] = controlNormal[gl_InvocationID];
    patchUv[gl_InvocationID] = controlUv[gl_InvocationID];
    patchTangent[gl_InvocationID] = controlTangent[gl_InvocationID];
    patchColor[gl_InvocationID] = controlColor[gl_InvocationID];
    patchPrevious[gl_InvocationID] = controlPrevious[gl_InvocationID];
    patchPreviousNormal[gl_InvocationID] = controlPreviousNormal[gl_InvocationID];
    if (gl_InvocationID != 0) return;

    patchInstancePass = controlInstancePass[0];
    ObjectData instance = objects.data[patchInstancePass.x];
    vec3 a = (instance.model * vec4(controlPosition[0], 1)).xyz;
    vec3 b = (instance.model * vec4(controlPosition[1], 1)).xyz;
    vec3 c = (instance.model * vec4(controlPosition[2], 1)).xyz;
    mat4 rows = transpose(displacementProjection(patchInstancePass.y));
    float padding = instance.displacement.x * max(instance.displacement.y, 1.0 - instance.displacement.y);
    if (outsideFrustum(rows, a, b, c, padding) || backFacingOrthographic(rows, objectNormalMatrix(instance))) {
        gl_TessLevelOuter[0] = 0.0;
        gl_TessLevelOuter[1] = 0.0;
        gl_TessLevelOuter[2] = 0.0;
        return;
    }
    float maximum = instance.displacement.z;
    gl_TessLevelOuter[0] = edgeFactor(b, c, maximum);
    gl_TessLevelOuter[1] = edgeFactor(c, a, maximum);
    gl_TessLevelOuter[2] = edgeFactor(a, b, maximum);
    gl_TessLevelInner[0] = max(gl_TessLevelOuter[0], max(gl_TessLevelOuter[1], gl_TessLevelOuter[2]));
}
