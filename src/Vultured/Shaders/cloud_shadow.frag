#version 450
#include "common.glsl"
#include "clouds.glsl"

// How much sunlight passes the clouds, for the points of their base that cloudShadow() in cloud_shadow.glsl looks up.
layout(location = 0) in vec2 uv;
layout(location = 0) out float light;

const int STEPS = 8;
const int TAPS = 6;

float transmittance(vec2 start) {
    float thickness = frame.cloudShape.w;
    float ray = thickness * sqrt(1.0 + dot(frame.cloudShadowSun.xy, frame.cloudShadowSun.xy)) / float(STEPS);
    vec2 drift = frame.weatherDrift.z > 0.0 ? frame.weatherDrift.xy : frame.cloudWind.xy * frame.cloudWind.z;
    float depth = 0.0;
    for (int i = 0; i < STEPS; i++) {
        float height = (float(i) + 0.5) / float(STEPS);
        vec2 at = start + frame.cloudShadowSun.xy * (height * thickness);
        depth += cloudDensity(vec3(at.x - drift.x, frame.cloudShape.z + height * thickness, at.y - drift.y), height, true);
    }
    return exp(-depth * ray * 0.0012);
}

void main() {
    vec2 n = uv * 2.0 - 1.0;
    vec2 start = frame.cloudShadow.zw + n * frame.cloudShadow.y / max(1.0 - abs(n), 1e-3);
    float passed = 0.0;
    for (int i = 0; i < TAPS; i++) {
        float angle = float(i) * 2.39996323;
        passed += transmittance(start + vec2(cos(angle), sin(angle)) * (frame.cloudShadowSun.z * sqrt((float(i) + 0.5) / float(TAPS))));
    }
    passed /= float(TAPS);
    // An overcast weather already dims the sun everywhere, and a shadow only counts where it is darker than that.
    light = min((1.0 - frame.cloudShadow.x * (1.0 - passed)) / frame.cloudShadowSun.w, 1.0);
}
