#include "water_waves.glsl"

layout(location = 0) in vec3 position;
layout(location = 1) in vec3 normal;
layout(location = 2) in vec2 uv;

layout(location = 0) out vec3 worldPosition;
layout(location = 1) out vec2 restPosition;
layout(location = 2) out vec3 riverNormal;
layout(location = 3) out vec2 texCoord;
layout(location = 4) out vec3 riverPosition;

void main() {
    worldPosition = position;
    riverPosition = position;
    riverNormal = normal;
    texCoord = uv;
    restPosition = position.xz + water.originAndTime.xy;
    if (water.rippleGrid.w == 0.0) {
        worldPosition = vec3(restPosition.x, water.originAndTime.z, restPosition.y);
        addOceanWaves(worldPosition, restPosition, true);
    } else {
        // Shaped surfaces are stored with the level taken out, so a script can raise the water for free.
        worldPosition.y += water.originAndTime.z;
        if (water.rippleGrid.w == 2.0) {
            restPosition = position.xz;
            addOceanWaves(worldPosition, restPosition, false);
        }
    }
    worldPosition.y += rippleHeight(worldPosition.xz);
    gl_Position = frame.viewProjection * vec4(worldPosition, 1.0);
}
