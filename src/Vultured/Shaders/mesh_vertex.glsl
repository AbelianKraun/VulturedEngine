layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inTexCoord;
layout(location = 3) in vec4 inTangent; // w = handedness of the bitangent

#ifdef PREVIOUS_SKIN_POSITION
layout(location = 4) in vec3 inPreviousPosition;
#else
#define inPreviousPosition inPosition
#endif

#ifndef CUSTOM_SHADOW_OPAQUE
layout(location = 0) out vec3 worldPosition;
layout(location = 1) out vec3 worldNormal;
layout(location = 2) out vec2 texCoord;
layout(location = 3) out vec4 worldTangent;
layout(location = 6) in vec4 inDarkening;
layout(location = 8) out vec4 vertexColor;

#ifndef CUSTOM_SHADOW
layout(location = 4) out vec4 previousClip;
#endif
#endif

#ifndef CUSTOM_SHADOW_OPAQUE
layout(location = 5) flat out int instanceIndex;
#endif

#ifdef MESH_LIGHTMAP
layout(std430, set = 1, binding = 18) readonly buffer LightmapUvs { vec2 uv1[]; };
layout(location = 6) out vec2 lightmapUv;
// Dynamic layers: their UV set per vertex follows the parameters in the same buffer (dynamic_layers.glsl).
layout(std430, set = 1, binding = 29) readonly buffer DynamicLayerData { vec4 layerParameters[11]; vec2 layerUvs[]; };
layout(location = 7) out vec3 layerUv;
#endif

// CUSTOM_VERTEX_SOURCE

void main() {
#ifndef CUSTOM_SHADOW_OPAQUE
    instanceIndex = gl_InstanceIndex;
#endif
    ObjectData instance = objects.data[gl_InstanceIndex];
#ifdef MESH_LIGHTMAP
    lightmapUv = instance.normalRows[0].w > 0.0 ? uv1[gl_VertexIndex] : vec2(0.0);
    layerUv = instance.normalRows[1].w > 0.0 ? vec3(layerUvs[gl_VertexIndex], 1.0) : vec3(0.0);
#endif
    vec3 position = inPosition;
    vec3 previousPosition = inPreviousPosition;
#ifdef CUSTOM_VERTEX_OFFSET
    position += vertexOffset(VertexInput(inPosition, inNormal, inTexCoord, inTangent));
#ifndef CUSTOM_SHADOW
    if (frame.motionHistory.x != 0.0)
        previousPosition += vertexOffset(VertexInput(inPreviousPosition, inNormal, inTexCoord, inTangent));
#endif
#endif
    vec4 world = instance.model * vec4(position, 1.0);
#ifndef CUSTOM_SHADOW_OPAQUE
    worldPosition = world.xyz;
    worldNormal = objectNormalMatrix(instance) * inNormal;
    // Tangents lie in the surface, so the model matrix (not the normal matrix) is the right transform.
    worldTangent = vec4(mat3(instance.model) * inTangent.xyz, inTangent.w);
    texCoord = materialUv(instance, inTexCoord);
    vertexColor = meshColor(instance, inDarkening);
#ifdef CUSTOM_VERTEX_UV
    texCoord = vertexUv(VertexInput(inPosition, inNormal, inTexCoord, inTangent), texCoord);
#endif
#endif
#ifdef CUSTOM_SHADOW
    gl_Position = depthPassProjection() * world;
#else
    gl_Position = frame.viewProjection * world;
    previousClip = frame.previousViewProjection * instance.previousModel * vec4(previousPosition, 1.0);
#endif
}
