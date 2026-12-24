// Instanced plants: per-instance placement and wind sway, shared by the colour and shadow vertex
// shaders so a plant's shadow follows the plant. Include after common.glsl.

#define WIND frame.wind
#include "wind.glsl"

layout(location = 4) in vec4 inInstance; // xyz = base position, w = yaw
layout(location = 5) in vec2 inVariation; // x = scale, y = tint

// Per-kind settings ride in the object push constants.
#define plantSway object.emissive.y // fraction of the height the top moves at 8 m/s wind
#define plantHeight object.emissive.z

mat2 yawRotation() {
    float s = sin(inInstance.w);
    float c = cos(inInstance.w);
    return mat2(c, -s, s, c);
}

vec3 plantNormal(vec3 localNormal) {
    vec2 turned = yawRotation() * localNormal.xz;
    return vec3(turned.x, localNormal.y, turned.y);
}

vec3 plantWorldPosition(vec3 local) {
    vec3 scaled = local * inVariation.x;
    vec2 turned = yawRotation() * scaled.xz;
    vec3 world = inInstance.xyz + vec3(turned.x, scaled.y, turned.y);

    float along = clamp(local.y / max(plantHeight, 0.1), 0.0, 1.0);
    vec2 wind = frame.cloudWind.xy;
    float speed = length(wind);
    vec2 direction = speed > 0.001 ? wind / speed : vec2(1.0, 0.0);
    float time = frame.cloudWind.z;
    float phase = dot(inInstance.xz, direction) * 0.06 - time * (0.8 + speed * 0.1);
    float gust = 0.6 + 0.4 * sin(phase) + 0.15 * sin(phase * 2.3 + inInstance.x * 0.5);
    // The wave above follows the global wind; how far and where a plant bends, the wind around its middle.
    vec2 here = windAt(inInstance.xyz + vec3(0.0, 0.5 * plantHeight * inVariation.x, 0.0)).xz;
    float hereSpeed = length(here);
    if (hereSpeed > 0.001) direction = here / hereSpeed;
    float amount = plantSway * plantHeight * inVariation.x * clamp(hereSpeed / 8.0, 0.3, 1.6) * along * along * gust;
    float flutter = sin(time * 3.1 + inInstance.x * 1.7 + local.y * 2.0);
    world.xz += direction * amount + vec2(-direction.y, direction.x) * flutter * amount * 0.25;
    return world;
}
