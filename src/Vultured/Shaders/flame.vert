#version 450
// Proxy box for a raymarched flame, generated from the vertex index. Standalone: push constants only.

layout(push_constant) uniform Flame {
    mat4 viewProjection;
    vec4 cameraTime; // xyz = camera position, w = seconds
    vec4 positionRadius; // xyz = base centre, w = radius
    vec4 params; // x = height, y = intensity, z = turbulence speed, w = temperature in kelvin
    vec4 softDepth; // x/y = camera near/far, z = softness distance
} flame;

layout(location = 0) out vec3 worldPosition;

// Must match VolumetricFlame.BoundsScale.
const float BOUNDS_SCALE = 1.5;

// Corner i = (i & 1, (i >> 1) & 1, i >> 2); two counter-clockwise triangles per face seen from outside.
const int indices[36] = int[](
    0, 4, 6, 0, 6, 2,
    5, 1, 3, 5, 3, 7,
    0, 1, 5, 0, 5, 4,
    3, 2, 6, 3, 6, 7,
    1, 0, 2, 1, 2, 3,
    4, 5, 7, 4, 7, 6);

void main() {
    int corner = indices[gl_VertexIndex];
    float extent = flame.positionRadius.w * BOUNDS_SCALE;
    vec3 unit = vec3(corner & 1, (corner >> 1) & 1, corner >> 2);
    vec3 offset = vec3((unit.x * 2.0 - 1.0) * extent, unit.y * flame.params.x, (unit.z * 2.0 - 1.0) * extent);
    worldPosition = flame.positionRadius.xyz + offset;
    gl_Position = flame.viewProjection * vec4(worldPosition, 1.0);
}
