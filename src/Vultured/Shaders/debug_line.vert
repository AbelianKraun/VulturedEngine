#version 450
// Debug lines: world-space position and an sRGB colour per vertex. Standalone like particle.vert, so it needs
// only the view-projection, which arrives in push constants.

layout(push_constant) uniform Lines {
    mat4 viewProjection;
} lines;

layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec4 inColor;

layout(location = 0) out vec4 color;

void main() {
    gl_Position = lines.viewProjection * vec4(inPosition, 1.0);
    // The scene target is linear and tone mapped, so the colour the caller picked is decoded first.
    color = vec4(pow(inColor.rgb, vec3(2.2)), inColor.a);
}
