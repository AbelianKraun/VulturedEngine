#version 450
#include "common.glsl"
#include "ibl_common.glsl"

// Cosine-weighted average radiance around each direction (irradiance divided by pi), so a surface
// multiplies it by its albedo directly. Reads a coarse mip because the result is very smooth.

layout(set = 1, binding = 0) uniform samplerCube environmentMap;
layout(location = 0) in vec2 uv;
layout(location = 0) out vec4 outColor;

const int PHI_STEPS = 96;
const int THETA_STEPS = 24;
const float SOURCE_LOD = 4.0;

void main() {
    vec3 N = normalize(cubeDirection(object.shadowCascade, uv));
    vec3 right = normalize(cross(abs(N.y) < 0.999 ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0), N));
    vec3 up = cross(N, right);

    float dPhi = 2.0 * IBL_PI / float(PHI_STEPS);
    float dTheta = 0.5 * IBL_PI / float(THETA_STEPS);
    vec3 sum = vec3(0.0);
    for (int i = 0; i < PHI_STEPS; i++) {
        float phi = (float(i) + 0.5) * dPhi;
        for (int j = 0; j < THETA_STEPS; j++) {
            float theta = (float(j) + 0.5) * dTheta;
            vec3 tangent = vec3(sin(theta) * cos(phi), sin(theta) * sin(phi), cos(theta));
            vec3 L = tangent.x * right + tangent.y * up + tangent.z * N;
            sum += textureLod(environmentMap, L, SOURCE_LOD).rgb * cos(theta) * sin(theta);
        }
    }
    outColor = vec4(sum * dPhi * dTheta / IBL_PI, 1.0);
}
