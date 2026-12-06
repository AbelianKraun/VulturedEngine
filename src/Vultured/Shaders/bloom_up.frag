#version 450

layout(location = 0) in vec2 uv;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D source;
layout(push_constant) uniform Params {
    vec4 values; // xy = size of one source texel, z = strength
} params;

void main() {
    // 3x3 tent filter; the pipeline adds the result to what the target already holds.
    vec2 t = params.values.xy;
    vec3 color = texture(source, uv).rgb * 4.0;
    color += (texture(source, uv + vec2(t.x, 0.0)).rgb + texture(source, uv - vec2(t.x, 0.0)).rgb
        + texture(source, uv + vec2(0.0, t.y)).rgb + texture(source, uv - vec2(0.0, t.y)).rgb) * 2.0;
    color += texture(source, uv + t).rgb + texture(source, uv - t).rgb
        + texture(source, uv + vec2(t.x, -t.y)).rgb + texture(source, uv + vec2(-t.x, t.y)).rgb;
    outColor = vec4(color / 16.0 * params.values.z, 1.0);
}
