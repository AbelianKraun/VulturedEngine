#version 450
#define FRAME_ONLY
#include "common.glsl"
#include "soft_particles.glsl"
#include "fog_grid.glsl"
#include "fog_surface.glsl"
// Raymarches a procedural fire density inside the proxy box. The box's back faces are rasterized, so
// the ray starts at the camera when it is inside. Output is HDR emission for additive blending.

layout(push_constant) uniform Flame {
    mat4 viewProjection;
    vec4 cameraTime; // xyz = camera position, w = seconds
    vec4 positionRadius; // xyz = base centre, w = radius
    vec4 params; // x = height, y = intensity, z = turbulence speed, w = temperature in kelvin
    vec4 softDepth; // x/y = camera near/far, z = softness distance
} flame;

layout(location = 0) in vec3 worldPosition;
layout(location = 0) out vec4 outColor;

const float BOUNDS_SCALE = 1.5; // Must match VolumetricFlame.BoundsScale.
const int STEPS = 40;
const float COLD_KELVIN = 850.0;
const float EMISSION = 14.0; // Emitted radiance per metre of fully dense flame.
const float ABSORPTION = 3.0;

float hash13(vec3 p) {
    p = fract(p * 0.1031);
    p += dot(p, p.zyx + 31.32);
    return fract((p.x + p.y) * p.z);
}

float valueNoise(vec3 p) {
    vec3 i = floor(p);
    vec3 f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(mix(hash13(i), hash13(i + vec3(1, 0, 0)), f.x),
                   mix(hash13(i + vec3(0, 1, 0)), hash13(i + vec3(1, 1, 0)), f.x), f.y),
               mix(mix(hash13(i + vec3(0, 0, 1)), hash13(i + vec3(1, 0, 1)), f.x),
                   mix(hash13(i + vec3(0, 1, 1)), hash13(i + vec3(1, 1, 1)), f.x), f.y), f.z);
}

float fbm(vec3 p) {
    float sum = 0.0;
    float amplitude = 0.5;
    for (int i = 0; i < 4; i++) {
        sum += amplitude * valueNoise(p);
        p = p * 2.03 + vec3(17.1, 5.3, 9.7);
        amplitude *= 0.5;
    }
    return sum;
}

// Linear RGB of a blackbody, normalised so the largest channel is 1. Matches VolumetricFlame.ColorFromKelvin.
vec3 kelvinColor(float kelvin) {
    float t = clamp(kelvin, 1000.0, 12000.0) / 100.0;
    float r = t <= 66.0 ? 1.0 : 1.29293 * pow(t - 60.0, -0.1332);
    float g = t <= 66.0 ? 0.39008 * log(t) - 0.63184 : 1.12998 * pow(t - 60.0, -0.0755);
    float b = t >= 66.0 ? 1.0 : (t <= 19.0 ? 0.0 : 0.5432 * log(t - 10.0) - 1.19625);
    return pow(clamp(vec3(r, g, b), 0.0, 1.0), vec3(2.2));
}

// Flame density at `q`, relative to the base centre. Zero outside the tapering, swaying core.
float flameDensity(vec3 q, float time) {
    float radius = flame.positionRadius.w;
    float height = flame.params.x;
    float speed = flame.params.z;
    float u = q.y / height;
    if (u < 0.0 || u > 1.0) return 0.0;

    // Noise coordinates in units of the radius, stretched along y so detail forms vertical tongues
    // and scrolled downwards so it appears to rise.
    vec3 seed = vec3(flame.positionRadius.x, 0.0, flame.positionRadius.z) * 7.13;
    vec3 p = vec3(q.x, q.y * 0.6, q.z) / radius * 1.4 + seed;
    p.y -= time * 1.8 * speed;

    // Low-frequency warp makes the whole column lean and writhe more towards the tip.
    vec2 warp = vec2(valueNoise(p * 0.5 + vec3(0.0, 3.1, 0.0)), valueNoise(p * 0.5 + vec3(5.2, 0.0, 1.3))) - 0.5;
    vec2 axis = warp * radius * (0.3 + 1.6 * u);
    float d = length(q.xz - axis);

    float width = radius * 1.15 * pow(1.0 - u, 0.65) * (0.75 + 0.25 * smoothstep(0.0, 0.25, u));
    float core = 1.0 - d / max(width, 1e-4);

    float turbulence = fbm(p + 0.8 * vec3(warp.x, 0.0, warp.y));
    float tongues = (turbulence - 0.3) * (0.3 + 1.3 * u);
    float density = clamp(core * 1.5 - tongues, 0.0, 1.0);
    return density * smoothstep(0.0, 0.06, u);
}

void main() {
    if (debugView != 0) {
        outColor = OVERDRAW_LAYER;
        return;
    }
    vec3 origin = flame.cameraTime.xyz;
    vec3 direction = normalize(worldPosition - origin);
    if (orthographicView()) {
        // Parallel rays, each starting on the camera plane, so the distance along one is the view depth.
        direction = frame.orthographicViewDepth.xyz;
        origin = worldPosition - direction * dot(frame.orthographicViewDepth, vec4(worldPosition, 1.0));
    }
    float time = flame.cameraTime.w;
    float extent = flame.positionRadius.w * BOUNDS_SCALE;
    vec3 base = flame.positionRadius.xyz;
    vec3 boxMin = base - vec3(extent, 0.0, extent);
    vec3 boxMax = base + vec3(extent, flame.params.x, extent);

    vec3 invDirection = 1.0 / direction;
    vec3 t0 = (boxMin - origin) * invDirection;
    vec3 t1 = (boxMax - origin) * invDirection;
    vec3 tNearAxes = min(t0, t1);
    vec3 tFarAxes = max(t0, t1);
    float tNear = max(max(max(tNearAxes.x, tNearAxes.y), tNearAxes.z), 0.0);
    float tFar = min(min(tFarAxes.x, tFarAxes.y), tFarAxes.z);

    // Clip the march at the opaque surface and fade the visible density towards that surface.
    float depthPerMetre = orthographicView() ? 1.0 : (flame.viewProjection * vec4(direction, 0.0)).w;
    float softness = flame.softDepth.z;
    float surfaceDepth = 0.0;
    if (softness > 0.0) {
        float sceneDepth = sceneDeviceDepth();
        if (sceneDepth < 1.0) {
            surfaceDepth = viewDepthAt(sceneDepth, flame.softDepth.xy);
            tFar = min(tFar, surfaceDepth / depthPerMetre);
        } else {
            softness = 0.0;
        }
    }
    if (tFar <= tNear) discard;

    // Depth of the ray's entry, so geometry in front of the flame hides it.
    vec4 entry = flame.viewProjection * vec4(origin + direction * tNear, 1.0);
    gl_FragDepth = entry.w > 0.0 ? clamp(entry.z / entry.w, 0.0, 1.0) : 0.0;

    float stepLength = (tFar - tNear) / float(STEPS);
    // Per-pixel offset trades banding for noise that the animation hides.
    float jitter = hash13(vec3(gl_FragCoord.xy, time * 60.0));
    float temperature = flame.params.w;
    float intensity = flame.params.y;

    vec3 radiance = vec3(0.0);
    float transmittance = 1.0;
    for (int i = 0; i < STEPS; i++) {
        float t = tNear + (float(i) + jitter) * stepLength;
        vec3 q = origin + direction * t - base;
        float density = flameDensity(q, time) * softFade(surfaceDepth, t * depthPerMetre, softness);
        if (density <= 0.0) continue;

        // Hottest in the dense core near the base; cooler towards the tip and the edges.
        float heat = pow(density, 0.8) * (1.0 - 0.6 * q.y / flame.params.x);
        float kelvin = mix(COLD_KELVIN, temperature, clamp(heat, 0.0, 1.0));
        // Stefan-Boltzmann: radiance falls with the fourth power of temperature.
        float power = pow(kelvin / temperature, 4.0);
        vec3 emitted = kelvinColor(kelvin) * power * intensity;

        radiance += transmittance * emitted * density * EMISSION * stepLength * sampleFog(t * depthPerMetre).a;
        transmittance *= exp(-density * ABSORPTION * stepLength);
        if (transmittance < 0.01) break;
    }
    outColor = vec4(radiance, 1.0);
}
