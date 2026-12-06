layout(push_constant) uniform CloudHistory {
    mat4 previousViewProjection;
    vec4 previousCamera;
    vec4 windDeltaAndJitter;
} history;
