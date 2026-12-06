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
#ifdef REALISTIC_OCEAN
        float distanceXZ = length(restPosition - frame.cameraPosition.xz);
        float footprint = max(0.5, 0.055 * distanceXZ);
        for (int cascade = 0; cascade < 3; ++cascade) {
            float lod = max(0.0, log2(footprint * 256.0 / oceanLengths[cascade]));
            worldPosition += textureLod(spectralMaps, spectralUv(restPosition, cascade, 0), lod).xyz;
        }
#else
        if (water.flow.w == 2.0) {
            for (int i = 0; i < ocean.cartoon.length(); ++i) {
                vec4 wave = ocean.cartoon[i];
                worldPosition.y += wave.z * sin(toonPhase(wave, restPosition));
            }
        } else {
            for (int i = 0; i < ocean.waves.length(); ++i) {
                vec4 wave = ocean.waves[i];
                float phase = wavePhase(wave, restPosition);
                worldPosition.xz += choppiness * wave.z * cos(phase) * normalize(wave.xy);
                worldPosition.y += wave.z * sin(phase);
            }
        }
#endif
    }
    worldPosition.y += rippleHeight(worldPosition.xz);
    gl_Position = frame.viewProjection * vec4(worldPosition, 1.0);
}
