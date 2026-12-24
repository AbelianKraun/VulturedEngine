#version 450
// The average colour of the transparent layers, over the scene by how much of it they cover together.
layout(set = 0, binding = 0) uniform sampler2D layerColors; // rgb = weighted sum, a = what still shows of the scene
layout(set = 0, binding = 1) uniform sampler2D layerWeights;

layout(location = 0) out vec4 outColor;

void main() {
    ivec2 pixel = ivec2(gl_FragCoord.xy);
    vec4 sum = texelFetch(layerColors, pixel, 0);
    if (sum.a >= 1.0) discard;
    outColor = vec4(sum.rgb / max(texelFetch(layerWeights, pixel, 0).r, 1e-7), 1.0 - sum.a);
}
