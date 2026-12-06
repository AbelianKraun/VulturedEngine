const float AtmospherePi = 3.14159265359;
const float GroundRadius = 6360.0;
const float TopRadius = 6460.0;

float horizonCosine(float radius) {
    return -sqrt(max(0.0, (radius - GroundRadius) * (radius + GroundRadius))) / radius;
}

vec2 skyViewUv(float radius, vec3 ray) {
    float horizon = acos(horizonCosine(radius));
    float zenith = acos(clamp(ray.y, -1.0, 1.0));
    float azimuth = dot(ray.xz, ray.xz) > 1e-10 ? atan(ray.z, ray.x) : 0.0;
    float v = zenith <= horizon
        ? 0.5 * (1.0 - sqrt(max(0.0, 1.0 - zenith / horizon)))
        : 0.5 * (1.0 + sqrt((zenith - horizon) / (AtmospherePi - horizon)));
    return vec2(0.5 + azimuth / (2.0 * AtmospherePi), v);
}

vec3 skyViewRay(float radius, vec2 uv) {
    float horizon = acos(horizonCosine(radius));
    float t = 2.0 * uv.y - 1.0;
    float zenith = t < 0.0 ? horizon * (1.0 - t * t) : horizon + (AtmospherePi - horizon) * t * t;
    float azimuth = (uv.x - 0.5) * 2.0 * AtmospherePi;
    return vec3(cos(azimuth) * sin(zenith), cos(zenith), sin(azimuth) * sin(zenith));
}

// LUT endpoints sit at texel centres, including the duplicated azimuth seam.
vec2 lutTexelUv(vec2 uv, ivec2 size) {
    return (0.5 + clamp(uv, 0.0, 1.0) * vec2(size - 1)) / vec2(size);
}
