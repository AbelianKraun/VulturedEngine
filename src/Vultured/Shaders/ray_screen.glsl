layout(set = 1, binding = 1) uniform sampler2D rayDepth;
layout(set = 1, binding = 2) uniform sampler2D raySurface;

vec3 rayWorldPosition(ivec2 pixel, float depth) {
    vec2 uv = (vec2(pixel) + 0.5) / frame.lightView.xy;
    vec4 world = frame.inverseViewProjection * vec4(uv * 2.0 - 1.0, depth, 1.0);
    return world.xyz / world.w;
}
