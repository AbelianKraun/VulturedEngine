#version 450

layout(location = 0) in vec2 uv;
layout(location = 0) out vec4 reduced;
layout(set = 0, binding = 1) uniform sampler2D source;
layout(constant_id = 0) const int mode = 0; // 0: depth base, 1: depth bounds, 2: HDR copy, 3: HDR mips

void main() {
    ivec2 pixel = ivec2(gl_FragCoord.xy);
    if (mode == 2) {
        // Reflections light the next frame's HDR from this copy: keep it in the finite half-float range, so one
        // overflowing pixel cannot feed back through every surface that reflects it.
        reduced = clamp(texelFetch(source, pixel, 0), 0.0, 65504.0);
        return;
    }
    ivec2 size = textureSize(source, 0);
    ivec2 target = max(size / 2, ivec2(1));
    ivec2 lo = pixel * size / target;
    ivec2 hi = ((pixel + 1) * size + target - 1) / target;
    vec2 bounds = vec2(1.0, 0.0);
    vec4 color = vec4(0.0);
    float total = 0.0;
    for (int y = lo.y; y < hi.y; ++y) {
        for (int x = lo.x; x < hi.x; ++x) {
            vec4 value = texelFetch(source, ivec2(x, y), 0);
            if (mode == 3) {
                // Area weighting for odd dimensions, where a source texel can straddle two cells.
                vec2 begin = vec2(pixel * size) / vec2(target);
                vec2 end = vec2((pixel + 1) * size) / vec2(target);
                vec2 overlap = min(end, vec2(x + 1, y + 1)) - max(begin, vec2(x, y));
                float weight = overlap.x * overlap.y;
                total += weight;
                color += value * weight;
            } else {
                bounds.x = min(bounds.x, value.r);
                bounds.y = max(bounds.y, mode == 0 ? value.r : value.g);
            }
        }
    }
    reduced = mode == 3 ? color / total : vec4(bounds, 0.0, 0.0);
}
