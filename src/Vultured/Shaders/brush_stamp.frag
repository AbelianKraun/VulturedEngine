#version 450

layout(location = 0) in vec2 uv;
layout(location = 0) out vec4 outColor;

layout(push_constant) uniform Stamp {
    vec4 brush; // Center in framebuffer pixels, radius, hardness.
    vec4 color; // RGB and alpha already scaled by brush opacity.
    vec2 extent;
} stamp;

void main() {
    float distanceFromCenter = length(uv * stamp.extent - stamp.brush.xy) / stamp.brush.z;
    if (distanceFromCenter > 1.0) discard;

    float hardness = stamp.brush.w;
    float coverage = 1.0;
    if (distanceFromCenter > hardness)
        coverage = 1.0 - smoothstep(hardness, 1.0, distanceFromCenter);
    outColor = stamp.color * coverage;
}
