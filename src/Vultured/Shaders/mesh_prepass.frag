#version 450
#define SCREEN_PREPASS
#define VULTURED_TOON_CONSTANTS
#define WEATHER_DEPTH
#include "common.glsl"
#include "surface_mapping.glsl"
#ifndef CUSTOM_SHADOW
#include "fog_grid.glsl"
#include "fog_surface.glsl"
#define MESH_TOON
#if !defined(CUSTOM_FRAGMENT) && !defined(CUSTOM_SHADOW)
#define MESH_DYNAMIC_LAYERS
#endif
#include "decal_surface.glsl"
#include "dynamic_layers.glsl"
#include "surface_lighting.glsl"
#endif
#include "mesh_surface.glsl"
