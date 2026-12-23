// What the lit and the unlit sprite share: the texel under the fragment, wherever the piece repeats.
layout(set = 1, binding = 0) uniform sampler2D spriteTexture;

layout(location = 0) in vec3 worldPosition;
layout(location = 1) in vec2 tile;
layout(location = 2) flat in vec4 uvRect;
layout(location = 3) flat in vec4 uvClamp;
layout(location = 4) flat in vec4 color;
layout(location = 5) flat in vec4 axisX; // w = repetitions
layout(location = 6) flat in vec4 axisY;
layout(location = 7) flat in float normalStrength;

vec4 sampleSprite(sampler2D image) {
    vec2 span = uvRect.zw - uvRect.xy;
    // Interpolation may pass the last edge by a rounding error, which stays in the last repetition. The derivatives come
    // from the unwrapped coordinate, which has no jump between repetitions.
    vec2 last = ceil(vec2(axisX.w, axisY.w)) - 1.0;
    vec2 local = tile - clamp(floor(tile), vec2(0.0), last);
    return textureGrad(image, clamp(uvRect.xy + span * local, uvClamp.xy, uvClamp.zw), dFdx(tile) * span, dFdy(tile) * span);
}
