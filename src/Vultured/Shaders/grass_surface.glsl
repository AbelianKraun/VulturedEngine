layout(location = 0) in vec3 worldPosition;
layout(location = 1) in vec3 faceNormal;
layout(location = 2) in float along;
layout(location = 3) in float bladeShade;

layout(location = 0) out vec4 outColor;
#ifdef SCREEN_PREPASS
layout(location = 1) out vec2 outVelocity;
#endif

void main() {
#ifdef SCREEN_PREPASS
    if (surfacePass == 1) {
        outColor = packScreenSurface(0.8, gl_FrontFacing ? faceNormal : -faceNormal);
        vec4 world = vec4(worldPosition, 1.0);
        outVelocity = screenVelocity(frame.viewProjection * world, frame.previousViewProjection * world);
        return;
    }
#endif

    // Dark at the root, bright at the tip; each blade a little yellower or greener than its neighbours.
    vec3 root = vec3(0.012, 0.045, 0.008);
    vec3 tip = mix(vec3(0.10, 0.26, 0.035), vec3(0.22, 0.34, 0.045), bladeShade);
    vec3 albedo = mix(root, tip, along) * (0.75 + 0.5 * bladeShade);

    // Both sides of a blade are lit, with the normal leaning towards the sky as in a lawn.
    vec3 face = gl_FrontFacing ? faceNormal : -faceNormal;
    vec3 N = normalize(mix(face, vec3(0.0, 1.0, 0.0), 0.65));
    float occlusion = mix(0.3, 1.0, along);
    vec3 color = lightSurface(worldPosition, N, vec3(0.0, 1.0, 0.0), albedo, 0.0, 0.8, occlusion);
    outColor = vec4(applySurfaceAtmosphere(color, worldPosition), 1.0);
}
