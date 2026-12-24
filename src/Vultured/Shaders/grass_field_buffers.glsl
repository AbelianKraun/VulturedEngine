#include "wind_source.glsl"

layout(std140, set = 0, binding = 0) uniform GrassField {
    vec4 ground;      // origin XZ, world extent, height sample spacing
    vec4 sizes;       // height samples, tiles, map samples, trampling samples
    vec4 placement;   // density, splat layer, minimum weight, max slope tangent
    vec4 lod;         // first and second LOD boundaries, blend width, max distance
    vec4 blade;       // fade start, min height, max height, width
    vec4 budget;      // draw limit, allocated capacity, seed bits, source count
    vec4 species[3];  // packed linear colour, height scale, weight; the first one's w is 1 when the terrain has holes
    vec4 interaction; // recovery multiplier, largest height, wind multiplier, gust amplitude
    vec4 sources[128]; // pairs of current XYZ + radius and previous XYZ + strength
    WindField wind;
} grass;

layout(std430, set = 0, binding = 1) readonly buffer TerrainData { uint terrain[]; };
layout(std430, set = 0, binding = 2) buffer TramplingField { uint trampling[]; };

uint hash(uint x) {
    uint state = x * 747796405u + 2891336453u;
    uint word = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
    return (word >> 22u) ^ word;
}

float random01(uint seed) { return float(hash(seed) >> 8u) * (1.0 / 16777216.0); }

vec4 heightCorners(vec2 local, out vec2 uv) {
    int side = int(grass.sizes.x);
    vec2 samplePosition = clamp(local / grass.ground.w, vec2(0), vec2(side - 1));
    ivec2 cell = min(ivec2(samplePosition), ivec2(side - 2));
    uv = samplePosition - vec2(cell);
    int index = cell.y * side + cell.x;
    return uintBitsToFloat(uvec4(terrain[index], terrain[index + 1], terrain[index + side], terrain[index + side + 1]));
}

float heightAt(vec4 y, vec2 uv) {
    // Same diagonal as TerrainGeometry. The two planes meet at u + v == 1.
    return uv.x + uv.y <= 1.0 ? y.x + dot(y.yz - y.xx, uv) : y.w + dot(y.zy - y.ww, 1.0 - uv);
}
