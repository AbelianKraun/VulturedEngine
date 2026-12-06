#version 450

layout(location = 0) in vec2 inPosition;
layout(location = 1) in vec2 inTexCoord;
layout(location = 2) in vec4 inColor;

layout(location = 0) out vec2 texCoord;
layout(location = 1) out vec4 color;

layout(push_constant) uniform Params {
    vec2 scale;
    vec2 translate;
} params;

// The canvas takes sRGB colours; the swapchain is sRGB and encodes linear values itself.
vec3 srgbToLinear(vec3 c) {
    return mix(c / 12.92, pow((c + 0.055) / 1.055, vec3(2.4)), step(vec3(0.04045), c));
}

void main() {
    texCoord = inTexCoord;
    color = vec4(srgbToLinear(inColor.rgb), inColor.a);
    gl_Position = vec4(inPosition * params.scale + params.translate, 0.0, 1.0);
}
