#version 450

layout(location = 0) in vec2 uv;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D mask;
layout(push_constant) uniform Params {
    vec4 values; // z = strength
    vec4 extra;  // xy = sun position in uv space, z = aspect ratio
} params;

float blob(float distance, float radius) {
    float x = distance / radius;
    return exp(-x * x);
}

void main() {
    vec2 aspect = vec2(params.extra.z, 1.0);
    vec2 p = (uv - 0.5) * aspect;
    vec2 sunP = (params.extra.xy - 0.5) * aspect;

    // Visibility: how much of the sun is left in the mask, so the flare vanishes behind geometry.
    float visible = 0.0;
    for (int i = 0; i < 5; i++) {
        float a = float(i) * 1.2566;
        vec2 o = i == 0 ? vec2(0.0) : vec2(cos(a), sin(a)) * 0.015;
        vec3 c = texture(mask, params.extra.xy + o).rgb;
        visible += dot(c, vec3(0.2126, 0.7152, 0.0722));
    }
    visible = clamp(visible / 5.0 / 3.0, 0.0, 1.0);

    // Ghosts sit on the line from the sun through the screen centre.
    vec3 color = vec3(0.0);
    color += vec3(1.0, 0.7, 0.4) * blob(length(p - sunP * -0.45), 0.06) * 0.5;
    color += vec3(0.4, 0.8, 1.0) * blob(length(p - sunP * -0.8), 0.11) * 0.25;
    color += vec3(0.5, 1.0, 0.6) * blob(length(p - sunP * 0.35), 0.04) * 0.4;
    color += vec3(1.0, 0.5, 0.8) * blob(length(p - sunP * -1.5), 0.2) * 0.12;
    // Halo: a thin ring around the sun.
    float ring = exp(-pow((length(p - sunP) - 0.3) / 0.025, 2.0));
    color += vec3(0.9, 0.85, 1.0) * ring * 0.2;

    outColor = vec4(color * visible * params.values.z, 1.0);
}
