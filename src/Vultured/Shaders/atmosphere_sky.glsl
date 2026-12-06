layout(set = 0, binding = 16) uniform sampler2D skyViewLut;

vec4 atmosphereSky(vec3 ray) {
    float radius = GroundRadius + frame.physicalSunColor.w;
    vec2 uv = skyViewUv(radius, ray);
    return textureLod(skyViewLut, lutTexelUv(uv, textureSize(skyViewLut, 0)), 0.0);
}

float starRandom(uvec3 cell) {
    uint h = cell.x * 1597334677u ^ cell.y * 3812015801u ^ cell.z * 2798796415u;
    h ^= h >> 16;
    h *= 2246822519u;
    h ^= h >> 13;
    return float(h >> 8) * (1.0 / 16777216.0);
}

vec3 stars(vec3 ray, float luminance) {
    float fade = 1.0 - smoothstep(0.003, 0.03, luminance);
    vec3 magnitude = abs(ray);
    vec2 facePosition;
    uint face;
    if (magnitude.x >= max(magnitude.y, magnitude.z)) {
        facePosition = ray.zy / magnitude.x;
        face = ray.x > 0.0 ? 1u : 2u;
    } else if (magnitude.y >= magnitude.z) {
        facePosition = ray.xz / magnitude.y;
        face = ray.y > 0.0 ? 3u : 4u;
    } else {
        facePosition = ray.xy / magnitude.z;
        face = ray.z > 0.0 ? 5u : 6u;
    }

    vec2 position = clamp(facePosition * 0.5 + 0.5, 0.0, 0.99999) * 96.0;
    uvec3 cell = uvec3(uvec2(position), face);
    float seed = starRandom(cell);
    float footprint = clamp(max(length(dFdx(position)), length(dFdy(position))), 0.015, 0.3);
    if (fade <= 0.0 || seed > 0.065) return vec3(0.0);
    float brightness = pow(seed / 0.065, 4.0);
    float radius = mix(0.025, 0.13, brightness);
    float support = max(radius, footprint * 0.5);
    vec2 center = mix(vec2(0.26), vec2(0.74), vec2(starRandom(cell + uvec3(0, 0, 6)),
        starRandom(cell + uvec3(0, 0, 12))));
    float spot = 1.0 - smoothstep(support * 0.2, support, length(fract(position) - center));
    float twinkle = 0.8 + 0.2 * sin(frame.cloudWind.z * mix(2.0, 5.0, brightness) + seed * 613.0);
    vec3 tint = mix(vec3(0.72, 0.83, 1.0), vec3(1.0, 0.87, 0.68), starRandom(cell + uvec3(0, 0, 18)));
    return tint * fade * twinkle * spot * brightness * 0.85 * (radius * radius / (support * support));
}

vec3 celestialDisks(vec3 ray, vec4 sky) {
    const float SunRadius = 0.004675;
    const float MoonRadius = 0.0045;
    vec3 sun = frame.physicalSun.xyz;
    vec3 moon = frame.physicalMoon.xyz;
    float radius = GroundRadius + frame.physicalSunColor.w;
    float groundVisibility = smoothstep(-1.0, 1.0,
        (ray.y - horizonCosine(radius)) / max(fwidth(ray.y), 1e-5));

    float moonOffset = length(cross(ray, moon)) / MoonRadius;
    float sunOffset = length(cross(ray, sun)) / SunRadius;
    float moonEdge = max(fwidth(moonOffset), 1e-4);
    float sunEdge = max(fwidth(sunOffset), 1e-4);
    float moonMask = groundVisibility * (1.0 - smoothstep(1.0 - moonEdge, 1.0 + moonEdge, moonOffset))
        * float(dot(ray, moon) > 0.0);
    float sunMask = groundVisibility * (1.0 - smoothstep(1.0 - sunEdge, 1.0 + sunEdge, sunOffset))
        * float(dot(ray, sun) > 0.0);

    float skyLuminance = dot(sky.rgb, vec3(0.2126, 0.7152, 0.0722));
    vec3 color = sky.rgb + stars(ray, skyLuminance) * sky.a * (1.0 - moonMask);
    if (moonMask > 0.0) {
        vec3 tangent = (ray - moon * dot(ray, moon)) / MoonRadius;
        vec3 normal = normalize(tangent - moon * sqrt(max(0.0, 1.0 - moonOffset * moonOffset)));
        float illumination = 0.002 + 0.18 * max(0.0, dot(normal, sun));
        color += moonMask * sky.a * illumination * vec3(0.7, 0.8, 1.0);
    }
    float limb = 0.4 + 0.6 * sqrt(max(0.0, 1.0 - sunOffset * sunOffset));
    vec3 sunCenter = min(frame.physicalSunColor.rgb / (0.8 * AtmospherePi * SunRadius * SunRadius), vec3(60000.0));
    return color + sunMask * limb * sunCenter;
}
