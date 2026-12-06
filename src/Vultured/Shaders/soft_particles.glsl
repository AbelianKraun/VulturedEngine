layout(set = 0, binding = 13) uniform sampler2D opaqueDepth;

float sceneDeviceDepth() {
    return texelFetch(opaqueDepth, ivec2(gl_FragCoord.xy), 0).r;
}

// Standard Vulkan Z: near maps to 0 and far maps to 1. Matches SoftParticleDepth.Linearize.
float linearDepth(float depth, vec2 nearFar) {
    return nearFar.x / ((1.0 - depth) + depth * (nearFar.x / nearFar.y));
}

float softFade(float sceneDepth, float effectDepth, float softnessDistance) {
    return softnessDistance > 0.0 ? clamp((sceneDepth - effectDepth) / softnessDistance, 0.0, 1.0) : 1.0;
}
