#version 450

layout(location = 0) in vec2 uv;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D source;
layout(push_constant) uniform Params {
    vec4 grade;  // x = contrast, y = saturation, z = temperature (-1..1), w = exposure
    vec4 finish; // x = vignette, y = film grain, z = frame number for the grain, w = 1 for neutral tone mapping
    vec4 lift;   // rgb = lift, w = green-magenta tint (-1..1)
    vec4 gamma;  // rgb = gamma, w = levels per channel of the colour table, 0 without one
    vec4 gain;   // rgb = gain, w = strength of the colour table
    vec4 filterRedGreen; // what the player's colour filter adds to red, then to green (ColorFilterShift), zero without one
    vec4 filterBlue;     // xy = what it adds to blue
} params;
layout(set = 1, binding = 0) uniform sampler2D colorTable;

// Narkowicz's fit of the ACES filmic curve: maps unbounded light to 0..1 with a soft shoulder.
vec3 aces(vec3 x) {
    return clamp((x * (2.51 * x + 0.03)) / (x * (2.43 * x + 0.59) + 0.14), 0.0, 1.0);
}

float luminance(vec3 c) {
    return dot(c, vec3(0.2126, 0.7152, 0.0722));
}

vec3 toScreen(vec3 c) {
    return mix(c * 12.92, 1.055 * pow(max(c, vec3(0.0031308)), vec3(1.0 / 2.4)) - 0.055, greaterThan(c, vec3(0.0031308)));
}

vec3 toLinear(vec3 c) {
    return mix(c / 12.92, pow((c + 0.055) / 1.055, vec3(2.4)), greaterThan(c, vec3(0.04045)));
}

vec3 tableEntry(vec3 cell, float levels) {
    return toScreen(texelFetch(colorTable, ivec2(cell.r + cell.b * levels, cell.g), 0).rgb);
}

// The strip of ColorLut: one tile per level of blue, red to the right and green downwards. The image is sRGB, so it reads
// linear; the four entries around the colour blend as screen values, which keeps a neutral table neutral.
vec3 lookUp(vec3 screen, float levels) {
    vec3 cell = clamp(screen, 0.0, 1.0) * (levels - 1.0);
    vec3 low = min(floor(cell), levels - 2.0);
    vec3 f = cell - low;
    // The tetrahedron that holds the colour: its corners step along the channels from the largest fraction to the smallest.
    vec3 larger = step(f.yzx, f);
    vec3 smaller = 1.0 - larger;
    float high = max(f.r, max(f.g, f.b)), least = min(f.r, min(f.g, f.b));
    float middle = f.r + f.g + f.b - high - least;
    return tableEntry(low, levels) * (1.0 - high) + tableEntry(low + min(larger, smaller.zxy), levels) * (high - middle)
        + tableEntry(low + max(larger, smaller.zxy), levels) * (middle - least) + tableEntry(low + 1.0, levels) * least;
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
    // Tint: green against red and blue.
    color *= vec3(1.0 + 0.1 * params.lift.w, 1.0 - 0.2 * params.lift.w, 1.0 + 0.1 * params.lift.w);
    // Saturation: blend between the grey of the pixel and the pixel itself.
    color = max(mix(vec3(luminance(color)), color, params.grade.y), 0.0);
    // Contrast: a power curve pivoting on middle grey (0.18), so it leaves mid tones where they are.
    color = 0.18 * pow(color / 0.18, vec3(params.grade.x));

    vec3 mapped = params.finish.w > 0.5 ? min(color, 1.0) : aces(color);

    // Lift, gamma and gain shape the shadows, midtones and highlights as they look on screen. Neutral values skip it.
    if (params.lift.rgb != vec3(0.0) || params.gamma.rgb != vec3(1.0) || params.gain.rgb != vec3(1.0)) {
        vec3 shown = toScreen(mapped);
        shown = shown * params.gain.rgb + params.lift.rgb * (1.0 - shown);
        mapped = toLinear(pow(clamp(shown, 0.0, 1.0), 1.0 / params.gamma.rgb));
    }
    if (params.gamma.w > 0.0) mapped = mix(mapped, toLinear(lookUp(toScreen(mapped), params.gamma.w)), params.gain.w);

    // The player's colour filter: every channel takes a share of its difference to the other two.
    mapped = max(mapped + vec3(dot(params.filterRedGreen.xy, mapped.gb - mapped.r), dot(params.filterRedGreen.zw, mapped.rb - mapped.g),
        dot(params.filterBlue.xy, mapped.rg - mapped.b)), 0.0);

    // Vignette: darken by distance from the centre, 0 at the middle, 1 at the corners.
    float corner = length(uv - 0.5) * 1.4142136;
    mapped *= 1.0 - params.finish.x * smoothstep(0.3, 1.0, corner);

    // Grain: strongest in mid tones, so black and white stay clean.
    float mid = 4.0 * luminance(mapped) * (1.0 - luminance(mapped));
    mapped += noise(gl_FragCoord.xy, params.finish.z) * params.finish.y * 0.12 * (0.3 + 0.7 * mid);

    outColor = vec4(max(mapped, 0.0), 1.0); // The sRGB target applies gamma.
}
