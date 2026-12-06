#version 450

layout(location = 0) in vec2 uv;
layout(location = 0) out vec4 outColor;
layout(constant_id = 0) const int composite = 0;
layout(set = 0, binding = 0) uniform sampler2D diffuseLight;
layout(set = 0, binding = 1) uniform sampler2D horizontalLight;
layout(push_constant) uniform Settings {
    vec4 profile; // signed projection scale, near, far, strength
} settings;

float linearDepth(float alpha) {
    float z = clamp(alpha - 1.0, 0.0, 1.0);
    float near = settings.profile.y, far = settings.profile.z;
    return settings.profile.x < 0.0 ? mix(near, far, z) : near * far / mix(far, near, z);
}

void accumulate(ivec2 tap, float interpolation, vec3 weight, float depth, inout vec3 sum, inout vec3 total) {
    vec4 original = texelFetch(diffuseLight, tap, 0);
    if (original.a <= 0.0 || interpolation <= 0.0) return;
    float difference = abs(linearDepth(original.a) - depth);
    float edge = 1.0 - smoothstep(max(0.008, depth * 0.002), max(0.025, depth * 0.012), difference);
    vec3 sampleLight = composite == 0 ? original.rgb : texelFetch(horizontalLight, tap, 0).rgb;
    weight *= interpolation * edge;
    sum += sampleLight * weight;
    total += weight;
}

void main() {
    ivec2 size = textureSize(diffuseLight, 0);
    ivec2 pixel = ivec2(gl_FragCoord.xy);
    vec4 center = texelFetch(diffuseLight, pixel, 0);
    if (center.a <= 0.0) {
        outColor = vec4(0.0);
        return;
    }
    float depth = linearDepth(center.a);
    float projection = settings.profile.x;
    float radius = min(abs(projection) / (projection > 0.0 ? depth : 1.0), 64.0);
    ivec2 axis = composite == 0 ? ivec2(1, 0) : ivec2(0, 1);
    vec3 sum = vec3(0.0);
    vec3 total = vec3(0.0);
    // Separable skin profile: red travels farther, with a narrow lobe preserving fine detail.
    for (int i = -4; i <= 4; i++) {
        float offset = float(i) / 4.0;
        float displacement = radius * offset;
        ivec2 tap = pixel + axis * int(floor(displacement));
        float fraction = fract(displacement);
        vec3 spread = vec3(0.52, 0.24, 0.15);
        vec3 weight = 0.25 * exp(-offset * offset / 0.035)
            + 0.75 * exp(-0.5 * (offset / spread) * (offset / spread));
        // Bilateral interpolation tests both pixels before assigning their subpixel weights.
        accumulate(clamp(tap, ivec2(0), size - 1), 1.0 - fraction, weight, depth, sum, total);
        accumulate(clamp(tap + axis, ivec2(0), size - 1), fraction, weight, depth, sum, total);
    }
    vec3 filtered = sum / total;
    // The scene already contains the original diffuse contribution. Add the signed redistribution only.
    outColor = composite == 0 ? vec4(filtered, 0.0)
        : vec4((filtered - center.rgb) * settings.profile.w, 0.0);
}
