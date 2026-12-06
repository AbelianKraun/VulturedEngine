#version 450
#define VULTURED_TOON_CONSTANTS
#define WEATHER_DEPTH
#include "common.glsl"
#ifndef CUSTOM_SHADOW
#include "fog_grid.glsl"
#include "fog_surface.glsl"
#define MESH_TOON
#ifndef CUSTOM_FRAGMENT
#define MESH_LIGHTMAP
#endif
#include "decal_surface.glsl"
#include "surface_lighting.glsl"
#endif
#include "mesh_surface.glsl"
