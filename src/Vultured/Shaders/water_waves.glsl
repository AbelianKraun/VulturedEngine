// How the ocean moves the vertices of a water surface, for the vertex shader and for the underwater view, which finds the
// waterline on the lens from the same triangles. Include water.glsl first.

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
