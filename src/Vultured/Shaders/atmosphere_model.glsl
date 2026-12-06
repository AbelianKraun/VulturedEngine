// Distances in km and scattering and extinction coefficients in km^-1.
const vec3 Rayleigh = vec3(0.005802, 0.013558, 0.0331);
const float MieScattering = 0.003996;
const float MieExtinction = 0.00444;
const vec3 Ozone = vec3(0.000650, 0.001881, 0.000085);
const vec3 LunarTint = vec3(0.7, 0.8, 1.0);
const vec3 NightAmbient = vec3(0.0025, 0.004, 0.008);
const vec3 GroundAlbedo = vec3(0.12, 0.11, 0.10);

layout(set = 0, binding = 0) uniform sampler2D transmittanceLut;
layout(set = 0, binding = 1) uniform sampler2D multipleScatteringLut;
layout(push_constant) uniform Atmosphere {
    mat4 inverseViewProjection; // Camera-relative; rotation and projection only.
    vec4 sun; // Direction towards sun, irradiance in w.
    vec4 moon; // Direction towards moon, irradiance in w.
    vec4 view; // Observer altitude and aerial perspective range in km.
} atmosphere;

float distanceToTop(float radius, float mu) {
    float b = radius * mu;
    float c = (TopRadius - radius) * (TopRadius + radius);
    float root = sqrt(b * b + c);
    return b > 0.0 ? c / (root + b) : root - b;
}

float distanceToGround(float radius, float mu) {
    float c = (radius - GroundRadius) * (radius + GroundRadius);
    float b = -radius * mu;
    return c / max(1e-6, b + sqrt(max(0.0, b * b - c)));
}

vec2 transmittanceUv(float radius, float mu) {
    float H = sqrt((TopRadius - GroundRadius) * (TopRadius + GroundRadius));
    float rho = sqrt(max(0.0, (radius - GroundRadius) * (radius + GroundRadius)));
    float dMin = TopRadius - radius;
    return vec2((distanceToTop(radius, mu) - dMin) / (rho + H - dMin), rho / H);
}

vec2 transmittanceRay(vec2 uv) {
    float H = sqrt((TopRadius - GroundRadius) * (TopRadius + GroundRadius));
    float rho = H * uv.y;
    float radius = sqrt(rho * rho + GroundRadius * GroundRadius);
    float d = mix(TopRadius - radius, rho + H, uv.x);
    float mu = d <= 0.0 ? 1.0 : ((TopRadius - radius) * (TopRadius + radius) - d * d) / (2.0 * radius * d);
    return vec2(radius, clamp(mu, -1.0, 1.0));
}

vec3 directTransmittance(float radius, float mu) {
    float horizon = horizonCosine(radius);
    float visibility = smoothstep(horizon - 0.004675, horizon + 0.004675, mu);
    if (visibility <= 0.0) return vec3(0.0);
    vec2 uv = transmittanceUv(radius, max(mu, horizon));
    return visibility * textureLod(transmittanceLut, lutTexelUv(uv, textureSize(transmittanceLut, 0)), 0.0).rgb;
}

struct Medium {
    vec3 rayleigh;
    float mie;
    vec3 extinction;
};

Medium sampleMedium(float radius) {
    float height = max(radius - GroundRadius, 0.0);
    vec3 rayleigh = Rayleigh * exp(-height / 8.0);
    float aerosol = exp(-height / 1.2);
    vec3 ozone = Ozone * max(0.0, 1.0 - abs(height - 25.0) / 15.0);
    return Medium(rayleigh, MieScattering * aerosol, rayleigh + MieExtinction * aerosol + ozone);
}

vec3 scatteringPhase(Medium medium, float cosine) {
    float rayleigh = 3.0 / (16.0 * AtmospherePi) * (1.0 + cosine * cosine);
    const float g = 0.8;
    float mie = 3.0 / (8.0 * AtmospherePi) * (1.0 - g * g) * (1.0 + cosine * cosine)
        / ((2.0 + g * g) * pow(1.0 + g * g - 2.0 * g * cosine, 1.5));
    return medium.rayleigh * rayleigh + medium.mie * mie;
}

vec3 multipleScattering(float radius, float mu) {
    vec2 uv = vec2(mu * 0.5 + 0.5, (radius - GroundRadius) / (TopRadius - GroundRadius));
    return textureLod(multipleScatteringLut, lutTexelUv(uv, textureSize(multipleScatteringLut, 0)), 0.0).rgb;
}

// Analytic integral within a step. Use the small-optical-depth limit to avoid cancellation.
vec3 stepIntegral(vec3 extinction, float segment, vec3 transmittance) {
    return mix((1.0 - transmittance) / max(extinction, vec3(1e-8)), vec3(segment),
        lessThan(extinction * segment, vec3(1e-4)));
}

vec3 lightSource(Medium medium, float radius, vec3 up, vec3 ray, vec3 light) {
    float mu = dot(up, light);
    return scatteringPhase(medium, dot(ray, light)) * directTransmittance(radius, mu)
        + (medium.rayleigh + medium.mie) * multipleScattering(radius, mu);
}

struct RayMarch {
    vec3 radiance;
    vec3 transmittance;
};

RayMarch integrateAtmosphere(vec3 origin, vec3 ray, float distance, int steps) {
    RayMarch result = RayMarch(vec3(0.0), vec3(1.0));
    bool moonlit = atmosphere.moon.w > 0.0;
    for (int i = 0; i < steps; i++) {
        float a = float(i) / float(steps);
        float b = float(i + 1) / float(steps);
        float segment = distance * (b * b - a * a);
        vec3 p = origin + ray * (distance * 0.5 * (a * a + b * b));
        float radius = length(p);
        vec3 up = p / radius;
        Medium medium = sampleMedium(radius);
        vec3 scattering = lightSource(medium, radius, up, ray, atmosphere.sun.xyz) * atmosphere.sun.w;
        if (moonlit)
            scattering += lightSource(medium, radius, up, ray, atmosphere.moon.xyz) * LunarTint * atmosphere.moon.w;
        scattering += (medium.rayleigh + medium.mie) * NightAmbient;
        vec3 transmittance = exp(-medium.extinction * segment);
        result.radiance += result.transmittance * scattering * stepIntegral(medium.extinction, segment, transmittance);
        result.transmittance *= transmittance;
    }
    return result;
}
