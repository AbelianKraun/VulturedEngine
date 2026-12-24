// How far the terrain gives way at a vertex, in metres: the softness of its layers and the snow on it.
#include "ground_marks.glsl"
layout(set = 1, binding = 0) uniform sampler2DArray splatMap;

float terrainSoftness(vec3 position, vec3 normal, vec2 splat) {
    if (!groundMarksOn()) return 0.0;
    float soft = groundSnow(position, normal);
    if (frame.groundSnow.w > 0.0) {
        int slices = min(textureSize(splatMap, 0).z, 4);
        for (int i = 0; i < slices; i++)
            if (any(greaterThan(frame.groundLayers[i], vec4(0.0))))
                soft += dot(textureLod(splatMap, vec3(splat, i), 0.0), frame.groundLayers[i]);
    }
    return soft;
}
