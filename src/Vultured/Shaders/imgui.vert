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

void main() {
    texCoord = inTexCoord;
    // ImGui's colours are sRGB values; the target expects linear ones and applies gamma itself.
    color = vec4(pow(inColor.rgb, vec3(2.2)), inColor.a);
    gl_Position = vec4(inPosition * params.scale + params.translate, 0.0, 1.0);
}
