#version 450
#include "common.glsl"

layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inTexCoord;

layout(location = 0) out vec3 worldPosition;
layout(location = 1) out vec3 worldNormal;
layout(location = 2) out vec2 texCoord;
layout(location = 5) flat out int instanceIndex;
layout(location = 6) in vec4 darkening;
layout(location = 8) out vec4 vertexColor;

void main() {
    ObjectData instance = objects.data[gl_InstanceIndex];
    vec4 world = instance.model * vec4(inPosition, 1.0);
    worldPosition = world.xyz;
    worldNormal = objectNormalMatrix(instance) * inNormal;
    texCoord = materialUv(instance, inTexCoord);
    vertexColor = meshColor(instance, darkening);
    instanceIndex = gl_InstanceIndex;
    gl_Position = depthPassProjection() * world;
}
