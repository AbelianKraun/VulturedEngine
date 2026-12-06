layout(set = 1, binding = 0) uniform accelerationStructureEXT rayScene;

uint rayHash(uint x) {
    x ^= x >> 16;
    x *= 0x7feb352du;
    x ^= x >> 15;
    x *= 0x846ca68bu;
    return x ^ (x >> 16);
}

float rayRandom(uint seed) {
    return float(rayHash(seed) >> 8) * (1.0 / 16777216.0);
}

vec3 rayDisk(vec3 axis, uint seed) {
    vec3 tangent = normalize(cross(abs(axis.y) < 0.99 ? vec3(0, 1, 0) : vec3(1, 0, 0), axis));
    float angle = 6.2831853 * rayRandom(seed + 1u);
    return sqrt(rayRandom(seed)) * (cos(angle) * tangent + sin(angle) * cross(axis, tangent));
}

float rayVisibility(vec3 position, vec3 direction, float distance, uint mask) {
    rayQueryEXT query;
    rayQueryInitializeEXT(query, rayScene, gl_RayFlagsOpaqueEXT | gl_RayFlagsTerminateOnFirstHitEXT,
        mask, position, 0.001, direction, max(0.001, distance));
    while (rayQueryProceedEXT(query)) {}
    return rayQueryGetIntersectionTypeEXT(query, true) == gl_RayQueryCommittedIntersectionNoneEXT ? 1.0 : 0.0;
}
