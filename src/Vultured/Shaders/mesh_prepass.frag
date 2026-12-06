#version 450
#define SCREEN_PREPASS
#define VULTURED_TOON_CONSTANTS
#define WEATHER_DEPTH
#include "common.glsl"
#ifndef CUSTOM_SHADOW
#include "fog_grid.glsl"
#include "fog_surface.glsl"
#define MESH_TOON
#include "decal_surface.glsl"
#include "surface_lighting.glsl"
#endif
#include "mesh_surface.glsl"
