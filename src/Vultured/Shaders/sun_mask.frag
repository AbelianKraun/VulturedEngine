#version 450

layout(location = 0) in vec2 uv;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D source;
layout(push_constant) uniform Params {
    vec4 values;
    vec4 extra;
} params;

// Only the sun disc is far brighter than anything the scene lights, so luminance alone
// separates it from lit surfaces; geometry in front of it hides it, which is what shapes the shafts.
vec3 bright(vec2 p) {
    vec3 c = texture(source, p).rgb;
    float l = dot(c, vec3(0.2126, 0.7152, 0.0722));
    return min(c, vec3(32.0)) * smoothstep(6.0, 14.0, l);
}

void main() {
    // A small gather widens the disc so the shafts are thick enough to read; the mask is half resolution anyway.
    vec3 sum = bright(uv);
    for (int i = 0; i < 8; i++) {
        float a = float(i) * 0.785398;
        vec2 d = vec2(cos(a), sin(a));
        sum += bright(uv + d * vec2(0.012, 0.012 * 1.78)) + bright(uv + d * vec2(0.03, 0.03 * 1.78));
    }
    outColor = vec4(sum / 17.0, 1.0);
}
