layout(push_constant) uniform ShadowSettings {
    vec2 radius; // angular sun radius and local emitter radius
    uint seed;
    uint mask;
    uint history;
    uint lightCount;
} shadow;
