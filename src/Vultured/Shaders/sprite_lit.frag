#version 450
#define VULTURED_CUSTOM_PUSH_CONSTANTS
#include "common.glsl"
#include "fog_grid.glsl"
#include "fog_surface.glsl"
#include "surface_lighting.glsl"
#include "sprite_surface.glsl"

layout(set = 1, binding = 1) uniform sampler2D spriteNormals;

layout(location = 0) out vec4 outColor;

void main() {
    vec4 texel = sampleSprite(spriteTexture) * color;
    if (texel.a <= 0.0) discard;
    vec3 T = normalize(axisX.xyz);
    vec3 B = normalize(axisY.xyz);
    // Both faces show, so the normal turns to whoever looks. A mirrored sprite keeps its relief: T and B are mirrored with it.
    vec3 face = normalize(cross(T, B));
    if (dot(face, viewDirectionFrom(worldPosition)) < 0.0) face = -face;
    vec2 slope = (sampleSprite(spriteNormals).xy * 2.0 - 1.0) * normalStrength;
    vec3 N = normalize(T * slope.x + B * slope.y + face * sqrt(max(1.0 - dot(slope, slope), 0.01)));
    vec2 span = uvRect.zw - uvRect.xy;
    debugTexture(spriteTexture, dFdx(tile) * span, dFdy(tile) * span, worldPosition);
    vec3 lit = lightSurface(worldPosition, N, face, texel.rgb, 0.0, 1.0, 1.0);
    outColor = vec4(applySurfaceAtmosphere(lit, worldPosition), texel.a);
}
