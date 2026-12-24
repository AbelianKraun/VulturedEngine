const int rippleSize = 128;
const float gravity = 9.81;
const float choppiness = 0.9;

layout(std430, set = 2, binding = 0) readonly buffer RippleCells {
    vec2 cells[];
} ripple;
layout(std140, set = 2, binding = 2) uniform OceanWaves {
    vec4 waves[8];
    vec4 cartoon[3];
} ocean;

layout(push_constant) uniform Water {
    vec4 originAndTime; // xy = ocean grid centre, z = elevation, w = time
    vec4 rippleGrid; // xy = world origin, z = reciprocal spacing, w = 0 open ocean, 1 flowing or still, 2 ocean in a shape
    vec4 absorption; // rgb = extinction, w = normal tiling
    vec4 deepColor; // rgb = deep colour, w = flow distance
    vec4 flow; // xy = phase offsets, z = weight of the second layer, w = WaterPreset
    vec4 shore; // flowing and still water: x = shore blend depth, y = screen reflections, z = rain rings, w = roughness
    vec4 medium; // rgb = extinction in the view under water, w = daylight lost with depth as a share of it
    vec4 view; // x = the camera is 0 outside, 1 at the surface, 2 under it; y = god rays, z = distortion, w = particles
} water;

float rippleHeight(vec2 position) {
    vec2 grid = (position - water.rippleGrid.xy) * water.rippleGrid.z;
    if (any(lessThan(grid, vec2(0))) || any(greaterThanEqual(grid, vec2(rippleSize - 1)))) return 0.0;
    ivec2 cell = ivec2(grid);
    int i = cell.y * rippleSize + cell.x;
    vec2 f = fract(grid);
    return mix(mix(ripple.cells[i].x, ripple.cells[i + 1].x, f.x),
               mix(ripple.cells[i + rippleSize].x, ripple.cells[i + rippleSize + 1].x, f.x), f.y);
}

float wavePhase(vec4 wave, vec2 position) {
    return dot(wave.xy, position) - sqrt(gravity * length(wave.xy)) * water.originAndTime.w + wave.w;
}

float toonPhase(vec4 wave, vec2 position) {
    return dot(wave.xy, position) - wave.w * water.originAndTime.w;
}

#ifdef REALISTIC_OCEAN
layout(set = 3, binding = 0) uniform sampler2DArray spectralMaps;
const float oceanLengths[3] = float[](250.0, 37.0, 7.0);

vec3 spectralUv(vec2 position, int cascade, int field) {
    return vec3(position / oceanLengths[cascade] + 0.5 / 256.0, float(cascade * 3 + field));
}
#endif
