#version 450
#include "common.glsl"
#include "clouds.glsl"
#include "atmosphere_coordinates.glsl"
#include "atmosphere_sky.glsl"
#include "fog_grid.glsl"
#include "fog_surface.glsl"

layout(set = 1, binding = 2) uniform sampler2D resolvedCloud;
layout(set = 1, binding = 3) uniform sampler2D cloudDistance;
layout(location = 0) in vec3 viewRay;
layout(location = 0) out vec4 outColor;
layout(early_fragment_tests) in;
layout(constant_id = 0) const int unfilteredClouds = 0;

vec4 upsampleCloud(vec2 uv) {
    vec4 visible = step(vec4(0.0), textureGather(cloudDistance, uv));
    if (all(equal(visible, vec4(1.0)))) return textureLod(resolvedCloud, uv, 0.0);

    // Every surviving full-resolution sample is at sky depth. Ignore low-resolution
    // taps whose depth footprint was covered by foreground and renormalize.
    vec2 texel = uv * vec2(textureSize(resolvedCloud, 0)) - 0.5;
    vec2 f = fract(texel);
    vec4 weight = visible * vec4((1.0-f.x)*f.y, f.x*f.y, f.x*(1.0-f.y), (1.0-f.x)*(1.0-f.y));
    float sum = dot(weight, vec4(1.0));
    if (sum <= 0.0001) return vec4(0, 0, 0, 1);
    ivec2 base = ivec2(floor(texel));
    ivec2 limit = textureSize(resolvedCloud, 0) - 1;
    return (weight.x * texelFetch(resolvedCloud, clamp(base + ivec2(0, 1), ivec2(0), limit), 0) +
            weight.y * texelFetch(resolvedCloud, clamp(base + ivec2(1, 1), ivec2(0), limit), 0) +
            weight.z * texelFetch(resolvedCloud, clamp(base + ivec2(1, 0), ivec2(0), limit), 0) +
            weight.w * texelFetch(resolvedCloud, clamp(base, ivec2(0), limit), 0)) / sum;
}

void main() {
    vec3 direction = normalize(viewRay);
    vec3 color;
    if (frame.physicalSun.w > 0.0) {
        vec3 tint = frame.weatherDrift.z > 0.0 ? frame.weatherLook.rgb : vec3(1.0);
        color = celestialDisks(direction, atmosphereSky(direction) * vec4(tint, 1.0) * (1.0 - 0.3 * frame.weatherDrift.w));
    } else {
        color = skyRadiance(direction);
        float towardSun = max(dot(direction, normalize(-frame.sunDirection.xyz)), 0.0);
        color += frame.sunColor.rgb * (pow(towardSun, 3000.0) * 20.0 + pow(towardSun, 60.0) * 0.08);
    }
    if (frame.cloudShape.x > 0.0 && frame.cloudShape.y > 0.0 && frame.cloudShape.w > 0.0) {
        float cloudDistanceUnused;
        vec4 clouds = unfilteredClouds != 0
            ? marchClouds(frame.cameraPosition.xyz, direction, cloudJitter(gl_FragCoord.xy, 0), 16, cloudDistanceUnused)
            : upsampleCloud(gl_FragCoord.xy / frame.lightView.xy);
        color = color * clouds.a + clouds.rgb;
        if (frame.lightning.w > 0.0) {
            vec3 flashDirection = normalize(frame.lightning.xyz + vec3(0, 54, 0) - frame.cameraPosition.xyz);
            float glow = 0.13 + 1.5 * pow(max(dot(direction, flashDirection), 0.0), 7.0);
            color += vec3(0.51, 0.67, 1.0) * (1.0 - clouds.a) * glow * frame.lightning.w;
        }
    }
    outColor = vec4(applyFog(color, fogSliceDepth(frame.fogGrid.x)), 1.0);
}
