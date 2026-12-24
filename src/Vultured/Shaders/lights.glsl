// The lights of the frame set. The layouts here must match GpuLight in LightPacking.cs and LightProfile.cs.

struct Light {
    vec4 positionRange; // xyz = position, w = range
    vec4 colorOffset; // rgb = colour, w = spot angle offset
    vec4 directionScale; // xyz = direction the light travels (rect: its normal), w = spot angle scale (0 for point lights)
    vec4 extra; // x = kind (0 point or spot, 1 rectangle), y = image layer or -1, z = cube layer or -1, w = rect two-sided
    vec4 axisA; // xyz = spot: cookie x axis / tan(outer angle); rect: right half-extent; w = share that fog scatters
    vec4 axisB; // xyz = spot: cookie y axis / tan(outer angle); rect: up half-extent; w = shadow slot + 1, 0 for none
    uvec4 masks; // x = light channels it shines on, y = channels that cast its shadows, z = profile slot + 1, 0 for none
    vec4 profileAxis; // xyz = where the profile's horizontal angle 0 points
};

layout(std430, set = 0, binding = 3) readonly buffer Lights { Light lights[]; };

// Photometric profiles relative to their peak: 181 rows, one per degree from the light's direction, of 144 columns
// around it. Two 16-bit values share a word.
layout(std430, set = 0, binding = 41) readonly buffer LightProfiles { uint lightProfiles[]; };

float lightProfileTexel(uint slot, int row, int column) {
    int index = row * 144 + column;
    return float(bitfieldExtract(lightProfiles[slot * 13032u + uint(index >> 1)], (index & 1) * 16, 16)) / 65535.0;
}

// Share of the light's peak that leaves it along a unit direction. LightProfile.Relative is the CPU reference.
float lightProfile(Light light, vec3 direction) {
    if (light.masks.z == 0u) return 1.0;
    vec3 forward = light.directionScale.xyz;
    vec3 axis = light.profileAxis.xyz;
    vec2 planar = vec2(dot(direction, axis), dot(direction, cross(axis, forward)));
    float around = length(planar);
    float row = atan(around, dot(direction, forward)) * 57.29577951;
    float column = around > 1e-6 ? fract(atan(planar.y, planar.x) / 6.28318531) * 144.0 : 0.0;
    int top = clamp(int(row), 0, 179);
    int left = min(int(column), 143);
    int right = left == 143 ? 0 : left + 1;
    uint slot = light.masks.z - 1u;
    vec2 near = vec2(lightProfileTexel(slot, top, left), lightProfileTexel(slot, top, right));
    vec2 far = vec2(lightProfileTexel(slot, top + 1, left), lightProfileTexel(slot, top + 1, right));
    vec2 between = mix(near, far, row - float(top));
    return mix(between.x, between.y, column - float(left));
}
