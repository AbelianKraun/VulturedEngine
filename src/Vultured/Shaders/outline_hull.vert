#version 450
#define VULTURED_TOON_CONSTANTS
#include "common.glsl"

layout(location = 0) in vec3 position;
layout(location = 1) in vec3 normal;
layout(location = 2) in vec2 uv;
layout(location = 0) out vec3 worldPosition;
layout(location = 1) out vec2 texCoord;
layout(location = 2) out vec3 surfaceNormal;
layout(location = 5) flat out int instanceIndex;
layout(location = 6) in vec4 darkening;
layout(location = 8) out vec4 vertexColor;

void main() {
    ObjectData instance = objects.data[gl_InstanceIndex];
    vec4 world = instance.model * vec4(position, 1.0);
    vec4 clip = frame.viewProjection * world;
    vec3 worldNormal = objectNormalMatrix(instance) * normal;
    vec4 direction = frame.viewProjection * vec4(worldNormal, 0.0);
    // Solve the perspective divide for the distance along the view-space normal
    // that moves the vertex by the requested number of framebuffer pixels.
    vec2 projected = (direction.xy * clip.w - clip.xy * direction.w) * (0.5 * frame.lightView.xy);
    float width = object.outline.w;
    float denominator = length(projected) - width * clip.w * direction.w;
    float distance = denominator > 1e-6 && clip.w > 0.0 ? width * clip.w * clip.w / denominator : 0.0;
    clip += distance * direction;
    worldPosition = world.xyz + distance * worldNormal;
    texCoord = materialUv(instance, uv);
    vertexColor = meshColor(instance, darkening);
    surfaceNormal = worldNormal;
    instanceIndex = gl_InstanceIndex;
    gl_Position = clip;
}
