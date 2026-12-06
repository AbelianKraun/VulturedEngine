#version 450
#define MATERIAL_LAYERS
#define WEATHER_DEPTH
#define MATERIAL_REFRACTION
#include "common.glsl"
#include "fog_grid.glsl"
#include "fog_surface.glsl"
#ifndef CUSTOM_FRAGMENT
#define MESH_LIGHTMAP
#endif
#include "decal_surface.glsl"
#include "surface_lighting.glsl"
