#version 450
#define WEIGHTED_TRANSPARENCY
#define MATERIAL_LAYERS
#define WEATHER_DEPTH
#include "common.glsl"
#include "surface_mapping.glsl"
#include "fog_grid.glsl"
#include "fog_surface.glsl"
#ifndef CUSTOM_FRAGMENT
#define MESH_LIGHTMAP
#define MESH_DYNAMIC_LAYERS
#endif
#include "decal_surface.glsl"
#include "dynamic_layers.glsl"
#include "surface_lighting.glsl"
