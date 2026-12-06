#version 450
#include "ibl_common.glsl"

// Split-sum BRDF integration: x = scale and y = bias applied to F0, indexed by (N.V, roughness).

layout(location = 0) in vec2 uv;
layout(location = 0) out vec4 outColor;

layout(constant_id = 0) const int integrateSheen = 0;
const uint SAMPLES = 256u;

void main() {
    float NdotV = max(uv.x, 1e-3);
    float roughness = uv.y;
    float a = roughness * roughness;
    float k = a * 0.5;

    vec3 V = vec3(sqrt(1.0 - NdotV * NdotV), 0.0, NdotV);
    vec3 N = vec3(0.0, 0.0, 1.0);

    float scale = 0.0;
    float bias = 0.0;
    float sheen = 0.0;
    for (uint i = 0u; i < SAMPLES; i++) {
        vec2 xi = hammersley(i, SAMPLES);
        if (integrateSheen != 0) {
            // Importance sample D_Charlie(H) * (N.H), then integrate the Neubelt visibility.
            float inverseAlpha = 1.0 / max(a, 0.0049);
            float sinTheta = pow(xi.x, 1.0 / (2.0 + inverseAlpha));
            float cosTheta = sqrt(max(1.0 - sinTheta * sinTheta, 0.0));
            vec3 sheenH = vec3(sinTheta * vec2(cos(2.0 * IBL_PI * xi.y), sin(2.0 * IBL_PI * xi.y)), cosTheta);
            float vh = dot(V, sheenH);
            float nl = 2.0 * vh * cosTheta - NdotV;
            if (nl > 0.0)
                sheen += (vh * nl) / max(cosTheta * (NdotV + nl - NdotV * nl), 1e-5);
        }

        vec3 H = importanceSampleGGX(xi, N, a);
        vec3 L = normalize(2.0 * dot(V, H) * H - V);
        float NdotL = L.z;
        float NdotH = H.z;
        float VdotH = max(dot(V, H), 0.0);
        if (NdotL <= 0.0) continue;

        float G = (NdotV / (NdotV * (1.0 - k) + k)) * (NdotL / (NdotL * (1.0 - k) + k));
        float visibility = G * VdotH / (NdotH * NdotV);
        float fresnel = pow(1.0 - VdotH, 5.0);
        scale += (1.0 - fresnel) * visibility;
        bias += fresnel * visibility;
    }
    outColor = vec4(vec2(scale, bias) / float(SAMPLES), clamp(sheen / float(SAMPLES), 0.0, 1.0), 0.0);
}
