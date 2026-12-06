layout(location = 0) in vec3 worldPosition;
layout(location = 1) in vec3 worldNormal;
layout(location = 2) in float part;
layout(location = 3) in float heightFraction;
layout(location = 4) in float tint;

layout(location = 0) out vec4 outColor;
#ifdef SCREEN_PREPASS
layout(location = 1) out vec2 outVelocity;
#endif

// Colours ride in the object push constants: trunk in baseColor, leaves in surface, roughness in emissive.x.
#define trunkColor object.baseColor.rgb
#define leafColor object.surface.rgb
#define plantRoughness object.emissive.x

void main() {
#ifdef SCREEN_PREPASS
    if (surfacePass == 1) {
        outColor = packScreenSurface(plantRoughness, worldNormal);
        vec4 world = vec4(worldPosition, 1.0);
        outVelocity = screenVelocity(frame.viewProjection * world, frame.previousViewProjection * world);
        return;
    }
#endif

    vec3 N = normalize(worldNormal);
    vec3 leaves = leafColor * (0.7 + 0.6 * tint) * mix(vec3(1.0), vec3(1.15, 1.0, 0.7), tint * 0.5);
    vec3 albedo = part < 0.5 ? trunkColor : leaves;
    // Crowns are darker inside and at the bottom; trunks darken towards the ground.
    float occlusion = part < 0.5 ? 0.6 + 0.4 * heightFraction : mix(0.45, 1.0, heightFraction);
    vec3 color = lightSurface(worldPosition, N, N, albedo, 0.0, plantRoughness, occlusion);
    outColor = vec4(applySurfaceAtmosphere(color, worldPosition), 1.0);
}
