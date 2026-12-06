layout(push_constant) uniform Trail {
    mat4 viewProjection;
    vec4 params; // near, far, orthographic, softness distance
    int additive;
} trail;
