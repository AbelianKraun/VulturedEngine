#version 450
#define FRAME_ONLY
#define VULTURED_CUSTOM_PUSH_CONSTANTS
#include "common.glsl"

// One quad per sprite piece; see SpriteInstance in SpriteBatcher.cs.
layout(location = 0) in vec4 inOrigin; // xyz = corner at the start of both axes, w = normal map strength
layout(location = 1) in vec4 inAxisX; // xyz = width, w = repetitions
layout(location = 2) in vec4 inAxisY; // xyz = height, w = repetitions
layout(location = 3) in vec4 inUv; // left, bottom, right, top
layout(location = 4) in vec4 inClamp;
layout(location = 5) in vec4 inColor;
layout(location = 6) in vec4 inGlow; // rgb = emission, w = SpriteBatcher.Code

// Where the instances are: the world for sprites, the map for tiles. See SpriteSpace in TileChunkMesh.cs.
layout(push_constant) uniform Space {
    mat4 world;
    vec4 tint;
    float normalStrength;
    float code;
} space;

layout(location = 0) out vec3 worldPosition;
layout(location = 1) out vec2 tile;
layout(location = 2) flat out vec4 uvRect;
layout(location = 3) flat out vec4 uvClamp;
layout(location = 4) flat out vec4 color;
layout(location = 5) out vec3 axisX;
layout(location = 6) out vec3 axisY;
layout(location = 7) flat out vec3 relief;
layout(location = 8) flat out vec4 glow;

const vec2 corners[6] = vec2[](vec2(0, 0), vec2(1, 0), vec2(1, 1), vec2(0, 0), vec2(1, 1), vec2(0, 1));

void main() {
    vec2 corner = corners[gl_VertexIndex];
    worldPosition = (space.world * vec4(inOrigin.xyz + inAxisX.xyz * corner.x + inAxisY.xyz * corner.y, 1.0)).xyz;
    gl_Position = frame.viewProjection * vec4(worldPosition, 1.0);
    tile = corner * vec2(inAxisX.w, inAxisY.w);
    uvRect = inUv;
    uvClamp = inClamp;
    color = inColor * space.tint;
    axisX = mat3(space.world) * inAxisX.xyz;
    axisY = mat3(space.world) * inAxisY.xyz;
    relief = vec3(inOrigin.w * space.normalStrength, inAxisX.w, inAxisY.w);
    glow = vec4(inGlow.rgb, inGlow.w + space.code);
}
