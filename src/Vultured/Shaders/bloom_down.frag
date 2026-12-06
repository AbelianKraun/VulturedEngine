#version 450

layout(location = 0) in vec2 uv;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D source;
layout(push_constant) uniform Params {
    vec4 values; // xy = size of one source texel
} params;

void main() {
    // Four bilinear taps average a 4x4 block of the source into one output pixel.
    vec2 t = params.values.xy;
    vec3 color = texture(source, uv + vec2(-t.x, -t.y)).rgb
        + texture(source, uv + vec2(t.x, -t.y)).rgb
        + texture(source, uv + vec2(-t.x, t.y)).rgb
        + texture(source, uv + vec2(t.x, t.y)).rgb;
    // The cap stops a single very bright pixel from flickering across the whole bloom.
    outColor = vec4(min(color * 0.25, vec3(64.0)), 1.0);
}
