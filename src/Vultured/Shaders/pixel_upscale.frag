#version 450

// Enlarges the picture of a pixel-perfect 2D camera: every texel covers a whole square of screen pixels.

layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D source;
layout(push_constant) uniform Params {
    vec4 values; // xy = screen pixel where the picture starts, z = screen pixels per texel
} params;

void main() {
    ivec2 texel = (ivec2(gl_FragCoord.xy) - ivec2(params.values.xy)) / int(params.values.z);
    outColor = texelFetch(source, clamp(texel, ivec2(0), textureSize(source, 0) - 1), 0);
}
