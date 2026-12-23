// Include common.glsl first.
layout(set = 0, binding = 13) uniform sampler2D opaqueDepth;

float sceneDeviceDepth() {
    return texelFetch(opaqueDepth, ivec2(gl_FragCoord.xy), 0).r;
}

// Standard Vulkan Z: near maps to 0 and far maps to 1. Matches SoftParticleDepth.Linearize.
float linearDepth(float depth, vec2 nearFar) {
    return nearFar.x / ((1.0 - depth) + depth * (nearFar.x / nearFar.y));
}

// View depth of a depth value at this pixel. A mirror's oblique projection has its own depth equation.
float viewDepthAt(float deviceDepth, vec2 nearFar) {
    bool mirrored = dot(frame.reflectionDepth, frame.reflectionDepth) > 0.0;
    if (!mirrored && !orthographicView()) return linearDepth(deviceDepth, nearFar);
    vec4 ndc = vec4(gl_FragCoord.xy / frame.lightView.xy * 2.0 - 1.0, deviceDepth, 1.0);
    if (!mirrored) return dot(frame.orthographicViewDepth, frame.inverseViewProjection * ndc);
    float depth = dot(frame.reflectionDepth, ndc);
    return orthographicView() ? depth : 1.0 / max(depth, 1e-6);
}

// The fragment's own view depth, which is 1/gl_FragCoord.w only in perspective.
float fragmentViewDepth() {
    return orthographicView() ? viewDepthAt(gl_FragCoord.z, vec2(0.0)) : 1.0 / gl_FragCoord.w;
}

float softFade(float sceneDepth, float effectDepth, float softnessDistance) {
    return softnessDistance > 0.0 ? clamp((sceneDepth - effectDepth) / softnessDistance, 0.0, 1.0) : 1.0;
}

// Set by the overdraw view (DebugPipelines.cs), which draws an effect as one flat, additive layer.
layout(constant_id = 1) const int debugView = 0;
const vec4 OVERDRAW_LAYER = vec4(0.10, 0.045, 0.018, 1.0); // As in surface_lighting.glsl.
