#version 450
#define WEIGHTED_TRANSPARENCY
#define DISPLACEMENT_FRAGMENT
#define DISPLACEMENT_DEPTH
#define VULTURED_TOON_CONSTANTS
#define WEATHER_DEPTH
#include "common.glsl"
#include "displacement_fragment.glsl"
#include "surface_mapping.glsl"
#ifndef CUSTOM_SHADOW
#include "fog_grid.glsl"
#include "fog_surface.glsl"
#define MESH_TOON
#include "decal_surface.glsl"
#include "surface_lighting.glsl"
#endif
#include "mesh_surface.glsl"
