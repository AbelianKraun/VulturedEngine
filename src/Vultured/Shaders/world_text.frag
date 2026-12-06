#version 450

layout(push_constant) uniform WorldText {
    mat4 viewProjection;
    vec4 cameraAndSpread; // xyz = camera position, w = distance range in texels
    vec4 fog;             // rgb = linear fog colour, w = density in inverse metres
} text;

layout(set = 1, binding = 0) uniform sampler2D atlas;

layout(location = 0) in vec2 uv;
layout(location = 1) in vec3 worldPosition;
layout(location = 2) flat in vec4 rect;
layout(location = 3) flat in vec4 color;
layout(location = 4) flat in vec4 outline;
layout(location = 5) flat in vec4 shadow;
layout(location = 6) flat in vec3 style;
layout(location = 0) out vec4 outColor;

float distanceAt(vec2 sampleUv, vec2 texel) {
    vec2 clampedUv = clamp(sampleUv, rect.xy + 0.5 * texel, rect.zw - 0.5 * texel);
    return (textureLod(atlas, clampedUv, 0).r - 0.5) * (2 * text.cameraAndSpread.w);
}

vec4 layer(vec4 rgba, float coverage) {
    float alpha = rgba.a * coverage;
    return vec4(rgba.rgb * alpha, alpha);
}

void main() {
    vec2 texel = 1.0 / vec2(textureSize(atlas, 0));
    float distance = distanceAt(uv, texel);
    float edge = clamp(0.5 * fwidth(distance), 0.02, 2.0);
    vec4 result = vec4(0);
    if (shadow.a > 0) {
        float shadowDistance = distanceAt(uv - style.yz * texel, texel);
        float softness = max(edge, 0.75);
        result = layer(shadow, smoothstep(-softness, softness, shadowDistance));
    }

    float fillCoverage = smoothstep(-edge, edge, distance);
    vec4 fill = layer(color, fillCoverage);
    // The outline occupies the band outside the fill contour. Combine their
    // disjoint coverages, then composite the result over the shadow.
    float outlineCoverage = smoothstep(-edge, edge, distance + style.x) - fillCoverage;
    vec4 face = fill + layer(outline, outlineCoverage);
    result = face + result * (1 - face.a);

    float fogAmount = 1 - exp(-text.fog.w * length(worldPosition - text.cameraAndSpread.xyz));
    vec3 rgb = result.rgb / max(result.a, 1e-6);
    outColor = vec4(mix(rgb, text.fog.rgb, fogAmount), result.a);
}
