#version 450

layout(location = 0) in vec2 uv;
layout(location = 0) out vec4 result;
layout(set = 0, binding = 0) uniform sampler2D hdr;
layout(set = 0, binding = 1) uniform sampler2D depthImage;
layout(set = 0, binding = 2) uniform sampler2D nearImage;
layout(set = 0, binding = 3) uniform sampler2D farImage;
layout(push_constant) uniform Parameters { vec4 values; vec4 projection; vec4 lens; } p;
layout(constant_id = 0) const int pass = 0; // Near, far, composite

float viewDepth(float z) {
    return (p.projection.z - z * p.projection.w) / (p.projection.x - z * p.projection.y);
}

float circleOfConfusion(vec2 point, float focus) {
    float depth = max(viewDepth(texture(depthImage, point).r), 0.001);
    return clamp(p.lens.z * (1.0 - focus / depth) / (focus - p.lens.y), -p.lens.w, p.lens.w);
}

void main() {
    float centerDepth = texture(depthImage, vec2(0.5)).r;
    float focus = p.values.x > 0.0 && centerDepth < 1.0 ? viewDepth(centerDepth) : p.lens.x;
    focus = max(focus, p.lens.y + 0.001);
    float centerCoc = circleOfConfusion(uv, focus);
    vec3 center = texture(hdr, uv).rgb;
    if (pass == 2) {
        vec4 nearField = texture(nearImage, uv);
        vec4 farField = texture(farImage, uv);
        float farBlend = smoothstep(0.5, 2.5, centerCoc) * farField.a;
        vec3 background = mix(center, farField.rgb / max(farField.a, 0.001), farBlend);
        result = vec4(background * (1.0 - nearField.a) + nearField.rgb, 1.0);
        return;
    }

    bool nearField = pass == 0;
    float radius = nearField ? p.lens.w : centerCoc;
    if (radius <= 0.5) {
        result = vec4(0.0);
        return;
    }
    vec2 texel = 1.0 / vec2(textureSize(depthImage, 0));
    vec3 color = vec3(0.0);
    float total = 0.0;
    const int taps = 32;
    for (int i = 0; i <= taps; ++i) {
        float distance = radius * sqrt(float(i) / float(taps));
        float angle = float(i) * 2.39996323;
        vec2 point = uv + texel * distance * vec2(cos(angle), sin(angle));
        float sampleCoc = circleOfConfusion(point, focus);
        float support = nearField ? -sampleCoc : sampleCoc;
        float weight = smoothstep(0.5, 2.0, support) * smoothstep(distance - 1.0, distance + 1.0, support);
        if (!nearField) weight *= smoothstep(centerCoc * 0.25, centerCoc * 0.8, support);
        color += weight * texture(hdr, point).rgb;
        total += weight;
    }
    // Premultiply so bilinear upsampling can read across empty field pixels.
    float coverage = nearField
        ? max(smoothstep(0.5, 2.5, -centerCoc), clamp(total * 3.0 / float(taps), 0.0, 1.0))
        : clamp(total * 2.0 / float(taps), 0.0, 1.0);
    result = vec4(color * (coverage / max(total, 0.001)), coverage);
}
