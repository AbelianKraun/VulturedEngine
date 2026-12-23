#version 450

// Motion vectors as colour: the hue is the direction, the brightness the length, full at 32 pixels a frame.
layout(location = 0) in vec2 uv;
layout(location = 0) out vec4 outColor;
layout(set = 0, binding = 1) uniform sampler2D velocityImage;

void main() {
    ivec2 pixel = ivec2(gl_FragCoord.xy);
    vec2 motion = texelFetch(velocityImage, pixel, 0).rg * vec2(textureSize(velocityImage, 0));
    float amount = clamp(log2(1.0 + length(motion)) / 5.0, 0.0, 1.0);
    float hue = atan(motion.y, motion.x) / 6.28318531 + 0.5;
    vec3 color = clamp(abs(fract(hue + vec3(0.0, 2.0, 1.0) / 3.0) * 6.0 - 3.0) - 1.0, 0.0, 1.0);
    outColor = vec4(mix(vec3(0.012), color, amount), 1.0);
}
