#version 450
#include "common.glsl"

layout(location = 0) out vec3 viewRay;

void main() {
    // One triangle that covers the screen, placed on the far plane.
    vec2 position = vec2(gl_VertexIndex == 1 ? 3.0 : -1.0, gl_VertexIndex == 2 ? 3.0 : -1.0);
    gl_Position = vec4(position, 1.0, 1.0);

    vec4 far = frame.inverseViewProjection * vec4(position, 1.0, 1.0);
    viewRay = far.xyz / far.w - frame.cameraPosition.xyz;
}
