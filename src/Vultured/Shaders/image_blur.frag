#version 450

layout(location = 0) in vec2 uv;
layout(location = 0) out vec4 result;
layout(set = 0, binding = 0) uniform sampler2D source;
layout(push_constant) uniform Parameters { vec4 values; } p;
layout(constant_id = 0) const int blurMode = 0;

void main() {
    vec2 texel = 1.0 / vec2(textureSize(source, 0));
    vec4 center = texture(source, uv);
    if (blurMode == 0) {
        float sigma = max(0.5, p.values.z / 3.0);
        float total = 1.0;
        vec4 sum = center;
        for (int i = 1; i <= int(ceil(p.values.z)); ++i) {
            float weight = exp(-0.5 * pow(float(i) / sigma, 2.0)) * clamp(p.values.z + 1.0 - i, 0.0, 1.0);
            vec2 stepUv = float(i) * texel * p.values.xy;
            sum += weight * (texture(source, uv - stepUv) + texture(source, uv + stepUv));
            total += 2.0 * weight;
        }
        result = sum / total;
        return;
    }

    vec2 d = texel * p.values.z;
    vec4 diagonal = texture(source, uv + d) + texture(source, uv - d)
                  + texture(source, uv + vec2(d.x, -d.y)) + texture(source, uv + vec2(-d.x, d.y));
    if (blurMode == 1) {
        result = (4.0 * center + diagonal) / 8.0;
        return;
    }
    vec4 axial = texture(source, uv + vec2(2.0 * d.x, 0)) + texture(source, uv - vec2(2.0 * d.x, 0))
               + texture(source, uv + vec2(0, 2.0 * d.y)) + texture(source, uv - vec2(0, 2.0 * d.y));
    result = (axial + 2.0 * diagonal) / 12.0;
}
