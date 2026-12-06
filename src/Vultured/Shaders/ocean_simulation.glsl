const int oceanSize = 256;
const int oceanMask = oceanSize - 1;
const float tau = 6.28318530718;
const float gravity = 9.81;
const float choppiness = 1.65;
const float lengths[3] = float[](250.0, 37.0, 7.0);

layout(push_constant) uniform OceanSimulation {
    vec4 clock; // seconds, delta seconds, reset foam
    vec4 wind; // direction XZ and speed
} simulation;

int oceanIndex(ivec3 cell) {
    return (cell.z * oceanSize + (cell.y & oceanMask)) * oceanSize + (cell.x & oceanMask);
}

vec2 complexMultiply(vec2 a, vec2 b) {
    return vec2(a.x * b.x - a.y * b.y, a.x * b.y + a.y * b.x);
}
