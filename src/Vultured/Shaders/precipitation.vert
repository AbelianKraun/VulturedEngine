#version 450
#define FRAME_ONLY
#define WEATHER_DEPTH
#include "common.glsl"

layout(push_constant) uniform WeatherDraw { int kind; } settings; // rain, snow, splash ring, splash droplets
layout(location = 0) out vec2 uv;
layout(location = 1) out vec3 worldPosition;
layout(location = 2) flat out vec2 effect;

const vec2 corners[6] = vec2[](vec2(-1, -1), vec2(1, -1), vec2(1, 1), vec2(-1, -1), vec2(1, 1), vec2(-1, 1));

// Instances of rain, snow, splash rings and splash droplets at full intensity. CPU: WeatherRendering.PrecipitationCounts.
const float capacity[4] = float[](9500.0, 6500.0, 650.0, 2600.0);

float random01(uint x) { return float(weatherHash(x) >> 8) * (1.0 / 16777216.0); }

void main() {
    uint instance = uint(gl_InstanceIndex);
    uint id = (settings.kind == 3 ? instance / 4u : instance) * 11u + 13u;
    vec3 random = vec3(random01(id), random01(id + 1u), random01(id + 2u));
    uv = corners[gl_VertexIndex];
    float time = frame.cloudWind.z;
    vec3 camera = frame.cameraPosition.xyz;
    vec2 wind = frame.cloudWind.xy;
    vec3 center;
    effect = vec2(1.0);

    if (settings.kind >= 2) {
        float clock = time * (1.05 + random.z * 0.8) + random.y * 19.0;
        float age = fract(clock);
        uint cycle = uint(floor(clock)) * 541u;
        vec2 sampleXZ = vec2(random01(id + cycle), random01(id + cycle + 1u)) * 37.0;
        sampleXZ = camera.xz + mod(sampleXZ - camera.xz + 18.5, 37.0) - 18.5;
        vec2 mapUv = weatherCoordinates(vec3(sampleXZ.x, camera.y, sampleXZ.y)).xy;
        float depth = textureLod(precipitationDepth, mapUv, 0.0).r;
        float hit = frame.weatherVolume.x - depth * frame.weatherVolume.y;
        float progress = age / 0.29;
        center = vec3(sampleXZ.x, hit + 0.05, sampleXZ.y);
        float radius = mix(0.035, 0.22, progress) * mix(0.5, 1.3, random.z);
        worldPosition = center + vec3(uv.x, 0.0, uv.y) * radius;
        effect.x = depth < 1.0 ? max(1.0 - progress, 0.0) : 0.0;
        if (settings.kind == 3) {
            float angle = (float(instance % 4u) + random.y) * 1.5708;
            vec3 side = normalize(cross(camera - center, vec3(0, 1, 0)) + vec3(1e-5, 0, 0));
            float arc = 4.0 * progress * max(1.0 - progress, 0.0) * (0.10 + random.z * 0.13);
            worldPosition = center + vec3(cos(angle) * radius, arc, sin(angle) * radius)
                + (side * uv.x + vec3(0, uv.y, 0)) * 0.021;
        }
    } else {
        bool snow = settings.kind == 1;
        float speed = snow ? mix(0.9, 2.3, random.z) : mix(13.0, 24.0, random.z);
        float altitude = camera.y + mod(random.y * 24.0 - speed * time - camera.y + 12.0, 24.0) - 12.0;
        vec2 drift = frame.weatherDrift.xy * (snow ? 0.72 : 0.65);
        if (snow) drift += 0.46 * vec2(sin(time * 2.3 + random.x * 47.0), cos(time * 1.7 + random.z * 43.0));
        vec2 offset = mod(random.xz * 44.0 + drift - camera.xz + 22.0, 44.0) - 22.0;
        center = vec3(camera.x + offset.x, altitude, camera.z + offset.y);
        vec3 sight = normalize(camera - center + vec3(0, 0, 1e-5));
        vec3 axis = snow ? vec3(0, 1, 0) : normalize(vec3(wind.x * 0.65, -speed, wind.y * 0.65));
        vec3 side = normalize(cross(sight, axis) + vec3(1e-5, 0, 0));
        vec3 up = snow ? cross(side, sight) : axis;
        float width = snow ? mix(0.019, 0.065, random.x) : mix(0.008, 0.023, random.y);
        float height = snow ? width : speed * mix(0.012, 0.027, random.x);
        worldPosition = center + side * (uv.x * width) + up * (uv.y * height);
        float edge = max(max(abs(offset.x), abs(offset.y)) / 22.0, abs(altitude - camera.y) / 12.0);
        float distanceToCamera = distance(center, camera);
        effect.x = (1.0 - smoothstep(0.78, 1.0, edge)) * smoothstep(0.35, 1.25, distanceToCamera);
        effect.y = random.z;
    }

    // The draw has enough for the region where it rains or snows most; elsewhere the last ones stay away.
    if (frame.weatherRegionCount.x > 0.0) {
        vec4 amounts = weatherAt(center);
        if (float(instance) >= ceil((settings.kind == 1 ? amounts.y : amounts.x) * capacity[settings.kind])) effect.x = 0.0;
    }

    gl_Position = effect.x > 0.0 ? frame.viewProjection * vec4(worldPosition, 1.0) : vec4(0, 0, -1, 1);
}
