#version 450
#define FRAME_ONLY
#define VULTURED_CUSTOM_PUSH_CONSTANTS
#include "common.glsl"

// The parts of the sprite rigs: triangles that up to four bones bend. See SpriteSkinVertex in SpriteBatcher.cs.
layout(location = 0) in vec2 inPosition; // in the rig at rest
layout(location = 1) in vec2 inUv;
layout(location = 2) in uvec4 inJoints;
layout(location = 3) in vec4 inWeights;
layout(location = 4) in uint inPart; // where its record starts

// Per part: colour; emission and SpriteBatcher.Code; the texels it may sample; normal map strength and where its bones
// start; the width and the height of its image in the rig at rest. Per bone: the rows of its matrix.
layout(set = 3, binding = 0) readonly buffer Skins { vec4 skins[]; };

layout(location = 0) out vec3 worldPosition;
layout(location = 1) out vec2 tile;
layout(location = 2) flat out vec4 uvRect;
layout(location = 3) flat out vec4 uvClamp;
layout(location = 4) flat out vec4 color;
layout(location = 5) out vec3 axisX;
layout(location = 6) out vec3 axisY;
layout(location = 7) flat out vec3 relief;
layout(location = 8) flat out vec4 glow;

void main() {
    int part = int(inPart);
    vec4 placement = skins[part + 3];
    vec4 axes = skins[part + 4];
    int bones = int(placement.y);
    mat3x4 rows = mat3x4(0.0);
    for (int i = 0; i < 4; i++) {
        int bone = bones + int(inJoints[i]) * 3;
        rows += inWeights[i] * mat3x4(skins[bone], skins[bone + 1], skins[bone + 2]);
    }
    worldPosition = vec4(inPosition, 0.0, 1.0) * rows;
    axisX = vec4(axes.xy, 0.0, 0.0) * rows;
    axisY = vec4(axes.zw, 0.0, 0.0) * rows;
    gl_Position = frame.viewProjection * vec4(worldPosition, 1.0);
    tile = inUv;
    uvRect = vec4(0.0, 0.0, 1.0, 1.0);
    uvClamp = skins[part + 2];
    color = skins[part];
    relief = vec3(placement.x, 1.0, 1.0);
    glow = skins[part + 1];
}
