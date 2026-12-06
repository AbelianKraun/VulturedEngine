#version 450
#include "common.glsl"
#include "ibl_common.glsl"

// Convolves the environment with the GGX lobe for one roughness (object.surface.y) and cube face
// (object.shadowCascade). Sampling a coarser mip where the lobe is wide keeps the result free of noise.

layout(set = 1, binding = 0) uniform samplerCube environmentMap;
layout(location = 0) in vec2 uv;
layout(location = 0) out vec4 outColor;

const uint SAMPLES = 128u;

void main() {
    vec3 N = normalize(cubeDirection(object.shadowCascade, uv));
    float roughness = object.surface.y;
    if (roughness < 0.001) {
        outColor = vec4(textureLod(environmentMap, N, 0.0).rgb, 1.0);
        return;
    }

    float a = roughness * roughness;
    float a2 = a * a;
    float size = float(textureSize(environmentMap, 0).x);
    float texelSolidAngle = 4.0 * IBL_PI / (6.0 * size * size);

    vec3 sum = vec3(0.0);
    float weight = 0.0;
    for (uint i = 0u; i < SAMPLES; i++) {
        vec3 H = importanceSampleGGX(hammersley(i, SAMPLES), N, a);
        vec3 L = normalize(2.0 * dot(N, H) * H - N);
        float NdotL = dot(N, L);
        if (NdotL <= 0.0) continue;

        float NdotH = max(dot(N, H), 0.0);
        float denom = NdotH * NdotH * (a2 - 1.0) + 1.0;
        float pdf = a2 / (IBL_PI * denom * denom) * 0.25; // With V = N, NdotH / (4 VdotH) is 1/4.
        float sampleSolidAngle = 1.0 / (float(SAMPLES) * pdf + 1e-4);
        float lod = max(0.5 * log2(sampleSolidAngle / texelSolidAngle), 0.0);
        sum += textureLod(environmentMap, L, lod).rgb * NdotL;
        weight += NdotL;
    }
    outColor = vec4(sum / max(weight, 1e-4), 1.0);
}
