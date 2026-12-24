#version 450
#define WEATHER_DEPTH
#include "common.glsl"
#include "terrain_morph.glsl"
#include "terrain_ground.glsl"

// Terrain vertices are already in world space; the chunk's mesh is a Vertex with the splat UV in texCoord.
layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inSplatUv;
layout(location = 3) in vec4 inMorphTarget;

layout(location = 0) out vec3 worldPosition;
layout(location = 1) out vec3 worldNormal;
layout(location = 2) out vec2 splatUv;
layout(location = 3) out float groundSoft;

void main() {
    float morph = terrainMorphFactor();
    worldPosition = vec3(inPosition.x, mix(inPosition.y, inMorphTarget.w, morph), inPosition.z);
    worldNormal = mix(inNormal, inMorphTarget.xyz, morph);
    splatUv = inSplatUv;
    groundSoft = terrainSoftness(worldPosition, normalize(worldNormal), splatUv);
    worldPosition.y += groundSoft;
    gl_Position = frame.viewProjection * vec4(worldPosition, 1.0);
}
