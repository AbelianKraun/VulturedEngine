layout(location = 0) in vec3 position;
layout(location = 1) in vec3 normal;
layout(location = 2) in vec2 uv;

layout(location = 0) out vec3 worldPosition;
layout(location = 1) out vec2 restPosition;
layout(location = 2) out vec3 riverNormal;
layout(location = 3) out vec2 texCoord;
layout(location = 4) out vec3 riverPosition;

// Adds the ocean waves at rest position xz. Shaped water moves only vertically so it keeps its outline.
void addOceanWaves(inout vec3 p, vec2 xz, bool lateral) {
#ifdef REALISTIC_OCEAN
    float distanceXZ = length(xz - frame.cameraPosition.xz);
    float footprint = max(0.5, 0.055 * distanceXZ);
    for (int cascade = 0; cascade < 3; ++cascade) {
        float lod = max(0.0, log2(footprint * 256.0 / oceanLengths[cascade]));
        vec3 displacement = textureLod(spectralMaps, spectralUv(xz, cascade, 0), lod).xyz;
        if (lateral) p += displacement;
        else p.y += displacement.y;
    }
#else
    if (water.flow.w == 2.0) {
        for (int i = 0; i < ocean.cartoon.length(); ++i) {
            vec4 wave = ocean.cartoon[i];
            p.y += wave.z * sin(toonPhase(wave, xz));
        }
    } else {
        for (int i = 0; i < ocean.waves.length(); ++i) {
            vec4 wave = ocean.waves[i];
            float phase = wavePhase(wave, xz);
            if (lateral) p.xz += choppiness * wave.z * cos(phase) * normalize(wave.xy);
            p.y += wave.z * sin(phase);
        }
    }
#endif
}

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
