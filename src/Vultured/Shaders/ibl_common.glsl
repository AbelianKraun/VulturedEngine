// Helpers shared by the image-based lighting passes. Standalone: needs no other include.

const float IBL_PI = 3.14159265359;

// Direction through uv (0..1, origin at the top left) of a cube face, following the Vulkan face table.
vec3 cubeDirection(int face, vec2 uv) {
    vec2 c = uv * 2.0 - 1.0;
    switch (face) {
        case 0: return vec3(1.0, -c.y, -c.x);
        case 1: return vec3(-1.0, -c.y, c.x);
        case 2: return vec3(c.x, 1.0, c.y);
        case 3: return vec3(c.x, -1.0, -c.y);
        case 4: return vec3(c.x, -c.y, 1.0);
        default: return vec3(-c.x, -c.y, -1.0);
    }
}

// Equirectangular lookup: u wraps around Y, v runs from straight up (0) to straight down (1).
// The mip is chosen from the direction's footprint, which avoids the seam atan() would put in screen derivatives.
vec3 sampleEquirect(sampler2D equirect, vec3 direction) {
    vec3 d = normalize(direction);
    vec2 uv = vec2(atan(d.z, d.x) / (2.0 * IBL_PI) + 0.5, acos(clamp(d.y, -1.0, 1.0)) / IBL_PI);
    float footprint = max(length(dFdx(d)), length(dFdy(d)));
    float lod = max(log2(max(footprint * float(textureSize(equirect, 0).x) / (2.0 * IBL_PI), 1e-6)), 0.0);
    return textureLod(equirect, uv, lod).rgb;
}

vec2 hammersley(uint i, uint count) {
    return vec2(float(i) / float(count), float(bitfieldReverse(i)) * 2.3283064365386963e-10);
}

// Half vector sampled from the GGX distribution around N; `a` is roughness squared.
vec3 importanceSampleGGX(vec2 xi, vec3 N, float a) {
    float phi = 2.0 * IBL_PI * xi.x;
    float cosTheta = sqrt((1.0 - xi.y) / (1.0 + (a * a - 1.0) * xi.y));
    float sinTheta = sqrt(max(1.0 - cosTheta * cosTheta, 0.0));
    vec3 H = vec3(sinTheta * cos(phi), sinTheta * sin(phi), cosTheta);
    vec3 up = abs(N.z) < 0.999 ? vec3(0.0, 0.0, 1.0) : vec3(1.0, 0.0, 0.0);
    vec3 T = normalize(cross(up, N));
    vec3 B = cross(N, T);
    return normalize(T * H.x + B * H.y + N * H.z);
}
