#version 450
#define FRAME_ONLY
#define WEATHER_DEPTH
#include "common.glsl"
#include "soft_particles.glsl"
#include "fog_grid.glsl"
#include "fog_surface.glsl"
#include "caustics.glsl"

layout(push_constant) uniform WeatherDraw { int kind; } settings;
layout(location = 0) in vec2 uv;
layout(location = 1) in vec3 worldPosition;
layout(location = 2) flat in vec2 effect;
layout(location = 0) out vec4 outColor;

void main() {
    if (debugView != 0) {
        outColor = OVERDRAW_LAYER;
        return;
    }
    // A camera under water sees rain only through the surface, not in the water around it.
    if (frame.underwater.count.y > 0.0) {
        vec2 bend;
        CausticWater around = frame.underwater.waters[0];
        if (causticInside(around, worldPosition.xz) && causticDepth(around, worldPosition, bend) > 0.0) discard;
    }
    float alpha;
    vec3 color;
    float radius = length(uv);
    if (settings.kind >= 2) {
        alpha = settings.kind == 2 ? (1.0 - smoothstep(0.09, 0.26, abs(radius - 0.65))) * 0.58
            : (1.0 - smoothstep(0.16, 1.0, radius)) * 0.82;
        color = vec3(0.66, 0.82, 1.0);
    } else {
        float exposed = weatherSkyExposure(worldPosition, vec3(0, 1, 0));
        if (exposed <= 0.0) discard;
        if (settings.kind == 0) {
            alpha = pow(max(1.0 - abs(uv.x), 0.0), 1.4) * max(1.0 - abs(uv.y), 0.0) * 0.65;
            color = vec3(0.49, 0.68, 0.87) * mix(0.55, 1.2, effect.y);
        } else {
            alpha = (1.0 - smoothstep(0.23, 1.0, radius)) * 0.9;
            color = vec3(0.8, 0.88, 1.0) * mix(0.6, 1.12, effect.y);
        }
        float depth = sceneDeviceDepth();
        if (depth < 1.0) {
            vec2 ndc = gl_FragCoord.xy / frame.lightView.xy * 2.0 - 1.0;
            vec4 scene = frame.inverseViewProjection * vec4(ndc, depth, 1.0);
            alpha *= clamp(length(scene.xyz / scene.w - worldPosition) / 0.24, 0.0, 1.0);
        }
        alpha *= exposed;
    }
    // Drops and splashes show the sky around them, so they are only as bright as that light. The colours above are
    // their look under the default daylight sky, whose mean luminance (0.3525) is the reference; at dusk or at night
    // the precipitation dims with the sky instead of glowing.
    float sky = dot(0.5 * (frame.skyZenith.rgb + frame.skyHorizon.rgb), vec3(0.2126, 0.7152, 0.0722));
    color *= sky / 0.3525;
    outColor = vec4(applyFog(color, fragmentViewDepth()), alpha * effect.x);
}
