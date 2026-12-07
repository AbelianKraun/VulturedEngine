#version 450
#define VULTURED_CUSTOM_PUSH_CONSTANTS
#define SCREEN_PREPASS
#include "common.glsl"
#include "water.glsl"
#include "fog_grid.glsl"
#include "fog_surface.glsl"
#include "surface_lighting.glsl"

// Still and flowing water with screen reflections joins the screen prepass as a flat surface, so the material SSR pass
// traces it like any opaque surface. The water shader then reads that reflection and bends it with the ripples.
layout(location = 0) in vec3 worldPosition;
layout(location = 2) in vec3 riverNormal;
layout(location = 0) out vec4 outColor;
layout(location = 1) out vec2 outVelocity;

void main() {
    vec4 clip = frame.viewProjection * vec4(worldPosition, 1.0);
    outColor = packScreenSurface(water.shore.w, dot(riverNormal, riverNormal) > 1e-6 ? riverNormal : vec3(0, 1, 0));
    outVelocity = screenVelocity(clip, frame.previousViewProjection * vec4(worldPosition, 1.0));
}
