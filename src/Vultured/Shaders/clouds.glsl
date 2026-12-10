// Shared by the screen-space march and the procedural IBL cube. Include common.glsl first.
layout(set = 0, binding = 14) uniform sampler3D cloudShapeNoise;
layout(set = 0, binding = 15) uniform sampler3D cloudDetailNoise;

const float CLOUD_MAX_DISTANCE = 40000.0;
const vec4 CLEAR_CLOUD = vec4(0.0, 0.0, 0.0, 1.0);

float cloudJitter(vec2 pixel, float frameIndex) {
    float spatial = fract(52.9829189 * fract(dot(pixel, vec2(0.06711056, 0.00583715))));
    return fract(spatial + frameIndex * 0.61803398875);
}

float cumulusDensity(vec3 p, float height, bool detail) {
    // A broad horizontal field controls which towers grow. The isotropic volume leaves rounded lobes.
    vec3 base = vec3(p.x * 0.000043, 0.37, p.z * 0.000043);
    float footprint = textureLod(cloudShapeNoise, base, 0.0).r;
    float tower = smoothstep(0.27, 0.81, footprint);
    float crest = mix(0.60, 1.04, tower);
    float profile = smoothstep(0.0, 0.065, height) * (1.0 - smoothstep(crest * 0.42, crest, height));
    vec3 lobeUv = p * 0.000086 + vec3(0.21, 0.57, 0.38);
    float lobes = textureLod(cloudShapeNoise, lobeUv, 0.0).r;
    float threshold = mix(0.68, 0.28, frame.cloudShape.x);
    float shape = mix(footprint, lobes, mix(0.32, 0.57, height)) * profile;
    float density = shape - threshold;
    if (detail && density > 0.0) {
        float fringe = 1.0 - smoothstep(0.03, 0.24, density);
        float erosion = textureLod(cloudDetailNoise, p * 0.00025, 0.0).r;
        density -= erosion * fringe * 0.11;
    }
    return max(0.0, density) * 9.0 * frame.cloudShape.y;
}

float cloudDensity(vec3 p, float height, bool detail) {
    p *= max(1.0, frame.weatherDrift.z);
    if (frame.cloudWind.w > 0.0) return cumulusDensity(p, height, detail);
    float shape = textureLod(cloudShapeNoise, p * (0.00045 / 16.0), 0.0).r;
    float profile = smoothstep(0.0, 0.15, height) * (1.0 - smoothstep(0.55, 1.0, height));
    float d = shape * profile - (1.0 - frame.cloudShape.x) * 0.75;
    if (detail && d > 0.0) {
        float erosion = textureLod(cloudDetailNoise, p * (0.00045 * 5.0 / 8.0), 0.0).r;
        d -= (erosion - 0.46) * 0.18;
    }
    return max(d, 0.0) * 4.0 * frame.cloudShape.y;
}

float henyeyGreenstein(float cosTheta, float g) {
    float g2 = g * g;
    return (1.0 - g2) / pow(1.0 + g2 - 2.0 * g * cosTheta, 1.5);
}

// RGB is premultiplied in-scattered radiance, alpha is transmittance.
// distance is the opacity-weighted distance used to reproject the volume.
vec4 marchClouds(vec3 origin, vec3 direction, float jitter, int steps, out float distance) {
    distance = 0.0;
    float bottom = frame.cloudShape.z;
    float thickness = frame.cloudShape.w;
    if (frame.cloudShape.x <= 0.0 || frame.cloudShape.y <= 0.0 || thickness <= 0.0 || abs(direction.y) < 1e-3)
        return CLEAR_CLOUD;

    float tBottom = (bottom - origin.y) / direction.y;
    float tTop = (bottom + thickness - origin.y) / direction.y;
    float tNear = max(min(tBottom, tTop), 0.0);
    float tFar = min(max(tBottom, tTop), CLOUD_MAX_DISTANCE);
    if (tFar <= tNear) return CLEAR_CLOUD;

    float stepLength = (tFar - tNear) / float(steps);
    vec3 toSun = normalize(-frame.sunDirection.xyz);
    float cosTheta = dot(direction, toSun);
    float phase = mix(henyeyGreenstein(cosTheta, -0.25), henyeyGreenstein(cosTheta, 0.65), 0.7) * 0.25;
    vec3 across = normalize(cross(toSun, abs(toSun.y) < 0.9 ? vec3(0, 1, 0) : vec3(1, 0, 0)));
    float lightStep = thickness * 0.3;
    vec3 lightNear = (toSun + across * 0.12) * lightStep * 0.5;
    vec3 lightFar = (toSun - across * 0.22) * lightStep * 1.5;
    vec2 shift = frame.weatherDrift.z > 0.0 ? frame.weatherDrift.xy : frame.cloudWind.xy * frame.cloudWind.z;
    vec3 drift = vec3(shift.x, 0.0, shift.y);
    vec3 noiseOrigin = origin - drift;

    float transmittance = 1.0;
    vec3 scattered = vec3(0.0);
    int empty = 0;
    bool skipped = false;
    for (int i = 0; i < steps;) {
        float t = tNear + (float(i) + jitter) * stepLength;
        float height = (origin.y + direction.y * t - bottom) / thickness;
        vec3 p = noiseOrigin + direction * t;
        float density = cloudDensity(p, height, true);
        if (density <= 0.001) {
            // Search at twice the spacing after empty samples. Keep the final sample as an anchor.
            empty++;
            skipped = empty >= 2 && i + 2 < steps;
            i += skipped ? 2 : 1;
            continue;
        }
        if (skipped) {
            // Revisit the skipped interval before integrating the cloud boundary.
            skipped = false;
            empty = 0;
            i--;
            continue;
        }
        empty = 0;

        float hNear = height + lightNear.y / thickness;
        float hFar = height + lightFar.y / thickness;
        float lightDepth = 0.0;
        if (hNear > 0.0 && hNear < 1.0) lightDepth += cloudDensity(p + lightNear, hNear, false);
        if (hFar > 0.0 && hFar < 1.0) lightDepth += cloudDensity(p + lightFar, hFar, false);
        lightDepth *= lightStep * 0.0012;
        if (frame.cloudWind.w > 0.0) {
            vec3 through = toSun * (lightStep * 2.4);
            float hThrough = height + through.y / thickness;
            if (hThrough > 0.0 && hThrough < 1.0)
                lightDepth += cloudDensity(p + through, hThrough, false) * lightStep * 0.0012;
        }
        float sunVisibility = exp(-lightDepth) + 0.25 * exp(-lightDepth * 0.2);
        vec3 ambient = mix(frame.skyHorizon.rgb, frame.skyZenith.rgb, height) * mix(0.6, 1.2, height);
        vec3 light = frame.sunColor.rgb * sunVisibility * phase + ambient;
        float stepTransmittance = exp(-density * stepLength * 0.0012);
        float weight = transmittance * (1.0 - stepTransmittance);
        scattered += weight * light;
        distance += weight * t;
        transmittance *= stepTransmittance;
        if (transmittance < 0.02) break;
        i++;
    }

    distance = distance / max(1.0 - transmittance, 1e-6);
    float fade = 1.0 - smoothstep(0.4, 1.0, tNear / CLOUD_MAX_DISTANCE);
    return vec4(scattered * fade, mix(1.0, transmittance, fade));
}
