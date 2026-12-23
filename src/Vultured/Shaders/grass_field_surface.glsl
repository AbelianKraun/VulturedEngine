layout(location = 0) in vec3 worldPosition;
layout(location = 1) flat in vec3 normal;
layout(location = 2) in vec2 bladeUv;
layout(location = 3) flat in vec4 colorAndSpecies;

layout(location = 0) out vec4 outColor;
#ifdef SCREEN_PREPASS
layout(location = 1) out vec2 outVelocity;
#endif

void main() {
    int lod = int(object.baseColor.z);
    float t = bladeUv.y;
#ifdef GRASS_CARDS
    {
        // The distant card depicts three blades. Its outer pair ends below the central blade.
        float u = bladeUv.x;
        bool center = abs(u - (0.50 + 0.07 * t * t)) < 0.17 * (1.0 - t);
        bool left = t < 0.75 && abs(u - (0.41 - 0.29 * t)) < 0.13 * (1.0 - t / 0.75);
        bool right = t < 0.88 && abs(u - (0.56 + 0.36 * t)) < 0.14 * (1.0 - t / 0.88);
        if (!(center || left || right)) discard;
    }
#endif
    vec3 n = normalize(mix(gl_FrontFacing ? normal : -normal, vec3(0, 1, 0), 0.75));
#ifdef SCREEN_PREPASS
    if (surfacePass == 1) {
        outColor = packScreenSurface(0.8, n);
        vec4 world = vec4(worldPosition, 1.0);
        outVelocity = screenVelocity(frame.viewProjection * world, frame.previousViewProjection * world);
        return;
    }
#endif
    if (debugView == 0 && object.baseColor.y > 0.5) {
        vec3 lodColor = lod == 0 ? vec3(0.12, 0.88, 0.27) : lod == 1 ? vec3(1.0, 0.55, 0.06) : vec3(0.13, 0.48, 1.0);
        outColor = vec4(lodColor * mix(0.45, 1.0, t), 1.0);
        return;
    }
    vec3 tip = colorAndSpecies.rgb;
    vec3 albedo = tip * mix(0.24, 1.0, t);
    if (colorAndSpecies.w == 2.0) albedo = mix(vec3(0.06, 0.18, 0.025), tip, smoothstep(0.64, 0.91, t));
    vec3 color = lightGrassSurface(worldPosition, n, albedo, mix(0.48, 1.0, t));
    outColor = vec4(applySurfaceAtmosphere(color, worldPosition), 1.0);
}
