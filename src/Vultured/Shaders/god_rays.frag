#version 450

layout(location = 0) in vec2 uv;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D mask;
layout(push_constant) uniform Params {
    vec4 values; // z = strength
    vec4 extra;  // xy = sun position in uv space
} params;

const int Steps = 64;

void main() {
    // March from this pixel towards the sun, gathering the bright mask on the way: wherever
    // geometry blocks the path the sum drops, leaving shafts.
    vec2 delta = (params.extra.xy - uv) * (0.95 / float(Steps));
    vec2 p = uv;
    float weight = 1.0;
    vec3 sum = vec3(0.0);
    for (int i = 0; i < Steps; i++) {
        p += delta;
        sum += texture(mask, p).rgb * weight;
        weight *= 0.965;
    }
    outColor = vec4(sum / float(Steps) * params.values.z, 1.0);
}
