#version 450
#define VULTURED_GRASS_LIGHTING
layout(early_fragment_tests) in;
#include "common.glsl"
#include "fog_grid.glsl"
#include "fog_surface.glsl"
#include "surface_lighting.glsl"
#include "grass_field_surface.glsl"
