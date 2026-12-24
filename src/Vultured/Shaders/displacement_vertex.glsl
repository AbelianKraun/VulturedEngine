layout(location = 0) in vec3 position;
layout(location = 1) in vec3 normal;
layout(location = 2) in vec2 uv;
layout(location = 3) in vec4 tangent;
#ifdef PREVIOUS_SKIN_POSITION
layout(location = 4) in vec3 previousPosition;
layout(location = 5) in vec3 previousNormal;
#endif

layout(location = 0) out vec3 controlPosition;
layout(location = 1) out vec3 controlNormal;
layout(location = 2) out vec2 controlUv;
layout(location = 3) out vec4 controlTangent;
layout(location = 4) out vec3 controlPrevious;
layout(location = 5) flat out ivec2 controlInstancePass;
layout(location = 6) out vec3 controlPreviousNormal;
layout(location = 6) in vec4 darkening;
layout(location = 7) out vec4 controlColor;

void main() {
    controlPosition = position;
    controlNormal = normal;
    controlUv = uv;
    controlTangent = tangent;
    controlColor = meshColor(objects.data[gl_InstanceIndex], darkening);
#ifdef PREVIOUS_SKIN_POSITION
    controlPrevious = previousPosition;
    controlPreviousNormal = previousNormal;
#else
    controlPrevious = position;
    controlPreviousNormal = normal;
#endif
#ifdef DISPLACEMENT_SHADOW
    controlInstancePass = ivec2(gl_InstanceIndex, object.shadowCascade);
    mat4 projection = depthPassProjection();
#else
    controlInstancePass = ivec2(gl_InstanceIndex, -2);
    mat4 projection = frame.viewProjection;
#endif
    gl_Position = projection * objects.data[gl_InstanceIndex].model * vec4(position, 1.0);
}
