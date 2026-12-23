#version 450

layout(location = 0) in vec2 uv;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D source;
layout(push_constant) uniform Params {
    vec4 grade;  // x = contrast, y = saturation, z = temperature (-1..1), w = exposure
    vec4 finish; // x = vignette, y = film grain, z = frame number for the grain, w = 1 for neutral tone mapping
} params;

// Narkowicz's fit of the ACES filmic curve: maps unbounded light to 0..1 with a soft shoulder.
vec3 aces(vec3 x) {
    return clamp((x * (2.51 * x + 0.03)) / (x * (2.43 * x + 0.59) + 0.14), 0.0, 1.0);
}

float luminance(vec3 c) {
    return dot(c, vec3(0.2126, 0.7152, 0.0722));
}

// Cheap hash noise in -0.5..0.5, different for every pixel and frame.
float noise(vec2 pixel, float frame) {
    vec3 p = fract(vec3(pixel, frame) * vec3(0.1031, 0.1030, 0.0973));
    p += dot(p, p.yzx + 33.33);
    return fract((p.x + p.y) * p.z) - 0.5;
}

void main() {
    vec3 color = texture(source, uv).rgb * params.grade.w;

    // White balance: a simple warm/cool tilt of red against blue in linear light.
    color *= vec3(1.0 + 0.25 * params.grade.z, 1.0, 1.0 - 0.25 * params.grade.z);
    // Saturation: blend between the grey of the pixel and the pixel itself.
    color = max(mix(vec3(luminance(color)), color, params.grade.y), 0.0);
    // Contrast: a power curve pivoting on middle grey (0.18), so it leaves mid tones where they are.
    color = 0.18 * pow(color / 0.18, vec3(params.grade.x));

    vec3 mapped = params.finish.w > 0.5 ? min(color, 1.0) : aces(color);

    // Vignette: darken by distance from the centre, 0 at the middle, 1 at the corners.
    float corner = length(uv - 0.5) * 1.4142136;
    mapped *= 1.0 - params.finish.x * smoothstep(0.3, 1.0, corner);

    // Grain: strongest in mid tones, so black and white stay clean.
    float mid = 4.0 * luminance(mapped) * (1.0 - luminance(mapped));
    mapped += noise(gl_FragCoord.xy, params.finish.z) * params.finish.y * 0.12 * (0.3 + 0.7 * mid);

    outColor = vec4(max(mapped, 0.0), 1.0); // The sRGB target applies gamma.
}
