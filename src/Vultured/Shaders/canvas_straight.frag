#version 450

layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D tex;

// Blending leaves the colour multiplied by the alpha, and materials take it without.
void main() {
    vec4 color = texelFetch(tex, ivec2(gl_FragCoord.xy), 0);
    outColor = vec4(color.a > 0.0 ? min(color.rgb / color.a, vec3(1.0)) : vec3(0.0), color.a);
}
