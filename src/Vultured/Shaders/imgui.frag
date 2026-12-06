#version 450

layout(location = 0) in vec2 texCoord;
layout(location = 1) in vec4 color;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D fontTexture;

void main() {
    outColor = color * texture(fontTexture, texCoord);
}
