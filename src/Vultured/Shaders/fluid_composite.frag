#version 450
#define VULTURED_CUSTOM_PUSH_CONSTANTS
#include "common.glsl"
#include "fluid.glsl"
#define VULTURED_WATER_LIGHTING
#include "fog_grid.glsl"
#include "fog_surface.glsl"
#include "surface_lighting.glsl"

layout(location = 0) in vec2 uv;
layout(location = 0) out vec4 outColor;

layout(set = 3, binding = 0) uniform sampler2D surfaceDepth;
layout(set = 3, binding = 1) uniform sampler2D thicknessMap;

float depthAt(ivec2 pixel) {
    return texelFetch(surfaceDepth, clamp(pixel, ivec2(0), ivec2(fluid.target.xy) - 1), 0).r;
}

vec3 offsetAtPixel(ivec2 pixel, float depth) {
    return offsetAt(vec2(pixel) + 0.5, depth);
}

// The tangent along one screen axis from the neighbour on the side that continues the surface best; across a silhouette
// the neighbour is missing or far away and the other side is used.
vec3 tangent(ivec2 pixel, vec3 centre, float depth, ivec2 axis) {
    float before = depthAt(pixel - axis);
    float after = depthAt(pixel + axis);
    bool hasBefore = before > 0.0;
    bool hasAfter = after > 0.0;
    if (hasBefore && hasAfter) {
        if (abs(after - depth) < abs(before - depth)) hasBefore = false;
        else hasAfter = false;
    }
    if (hasAfter) return offsetAtPixel(pixel + axis, after) - centre;
    if (hasBefore) return centre - offsetAtPixel(pixel - axis, before);
    return vec3(0.0);
}

// The summed sphere chords are lumpy, thick at each centre and thin between: averaged over a disc about two particles
// wide they read as the liquid's depth.
vec2 smoothThickness(vec2 uv, float pixels) {
    vec2 step = min(pixels, 24.0) / fluid.target.xy;
    vec2 sum = textureLod(thicknessMap, uv, 0.0).rg;
    for (int i = 0; i < 8; i++) {
        float angle = float(i) * (PI / 4.0) + 0.39;
        sum += textureLod(thicknessMap, uv + step * vec2(cos(angle), sin(angle)), 0.0).rg;
        sum += textureLod(thicknessMap, uv + 0.5 * step * vec2(cos(angle + 0.39), sin(angle + 0.39)), 0.0).rg;
    }
    return sum / 17.0;
}

void main() {
    ivec2 pixel = ivec2(gl_FragCoord.xy);
    vec2 surface = texelFetch(surfaceDepth, pixel, 0).rg;
    if (surface.x <= 0.0) discard;
    Volume volume = volumes[int(surface.y + 0.5)];
    float radius = volume.surface.x;
    vec2 thicknessSpeed = smoothThickness(uv, radius * 2.0 * (fluidOrthographic() ? fluid.right.w : fluid.right.w / surface.x));
    float thickness = thicknessSpeed.x;
    float coverage = smoothstep(0.0, 0.3 * radius, textureLod(thicknessMap, uv, 0.0).r);
    if (coverage <= 0.002) discard;

    vec3 offset = offsetAtPixel(pixel, surface.x);
    vec3 position = fluid.camera.xyz + offset;
    vec3 view = fluidOrthographic() ? -fluidForward() : normalize(-offset);
    vec3 normal = cross(tangent(pixel, offset, surface.x, ivec2(0, 1)), tangent(pixel, offset, surface.x, ivec2(1, 0)));
    normal = dot(normal, normal) > 1e-12 ? normalize(normal) : view;
    if (dot(normal, view) < 0.0) normal = -normal;
    vec4 clip = frame.viewProjection * vec4(position, 1.0);
    float viewDepth = surfaceViewDepth(position, clip.w);

    // Refraction: the scene behind shifts along the surface slope, more through thicker liquid. A shifted read that lands
    // on something in front of the liquid would ghost it, so it falls back to the straight read.
    float ior = volume.surface.y;
    vec3 bend = (normal - view * dot(normal, view)) * (1.0 - 1.0 / ior);
    vec4 shifted = frame.viewProjection * vec4(position - bend * (0.5 * min(thickness, 0.25)), 1.0);
    vec2 sceneUv = uv;
    vec2 shiftedUv = shifted.xy / max(shifted.w, 1e-5) * 0.5 + 0.5;
    if (all(greaterThan(shiftedUv, vec2(0.0))) && all(lessThan(shiftedUv, vec2(1.0)))
        && opaqueViewDepth(shiftedUv) > surface.x) sceneUv = shiftedUv;
    vec3 behind = textureLod(opaqueColor, sceneUv, 0.0).rgb;

    vec3 light = normalize(-frame.sunDirection.xyz);
    float sun = sunVisibility(position, normal, viewDepth);
    vec3 sky = texture(irradianceMap, normal).rgb;
    vec3 lit = sky + frame.sunColor.rgb * (sun * max(dot(normal, light), 0.0) / PI);

    // Beer–Lambert: each channel fades with depth by how little of it the tint keeps, towards the light the liquid
    // scatters back in its own colour.
    vec3 tint = volume.colorAbsorption.rgb;
    vec3 transmission = exp(-volume.colorAbsorption.a * thickness * max(vec3(1.0) - tint, vec3(0.0)));
    vec3 color = mix(tint * lit, behind, transmission);

    float roughness = clamp(volume.surface.z, 0.02, 1.0);
    float f0 = (ior - 1.0) / (ior + 1.0);
    f0 *= f0;
    float fresnel = f0 + (1.0 - f0) * pow(1.0 - clamp(dot(normal, view), 0.0, 1.0), 5.0);
    float lastMip = float(textureQueryLevels(prefilteredMap) - 1);
    vec3 reflected = textureLod(prefilteredMap, reflect(-view, normal), roughness * lastMip).rgb;
    color = mix(color, reflected, fresnel);
    color += frame.sunColor.rgb * sun * waterSpecular(normal, view, light, roughness);
    color += waterPointHighlights(position, normal, view, roughness, false);

    // Foam: fast, thin liquid (spray, the lip of a pour) turns white.
    float speed = thicknessSpeed.y / max(thickness, 1e-4);
    float foam = volume.surface.w * smoothstep(2.0, 5.0, speed) * (1.0 - smoothstep(0.02, 0.15, thickness));
    color = mix(color, 0.9 * lit, foam);

    color = applyFog(applyAerialPerspective(color, position), viewDepth);
    gl_FragDepth = clamp(clip.z / clip.w, 0.0, 1.0);
    outColor = vec4(color, coverage);
}
