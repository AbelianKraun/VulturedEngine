#version 450

layout(location = 0) in vec2 uv;
layout(location = 0) out vec4 result;
layout(set = 0, binding = 0) uniform sampler2D source;
layout(set = 0, binding = 1) uniform sampler2D surface;
layout(set = 0, binding = 2) uniform sampler2D depthImage;
layout(set = 0, binding = 3) uniform sampler2D neighborImage;
layout(push_constant) uniform Parameters { vec4 values; vec4 projection; } p;
layout(constant_id = 0) const int pass = 0; // TileMax, NeighborMax, reconstruction, copy

float lengthSquared(vec2 v) { return dot(v, v); }

vec2 velocity(vec2 motionUv, vec2 extent) {
    vec2 pixels = motionUv * extent * p.values.x;
    return pixels * min(1.0, p.values.y / max(length(pixels), 0.0001));
}

float viewDepth(vec2 point) {
    float z = texture(depthImage, point).r;
    return (p.projection.z - z * p.projection.w) / (p.projection.x - z * p.projection.y);
}

float cone(float distance, vec2 motion, vec2 direction) {
    float radius = length(motion);
    float axial = abs(dot(motion, direction)) / max(radius, 0.001);
    return max(0.0, 1.0 - distance / max(radius, 0.001)) * axial * axial;
}

void main() {
    int tile = int(p.values.z);
    ivec2 pixel = ivec2(gl_FragCoord.xy);
    if (pass == 0) {
        ivec2 extent = textureSize(source, 0);
        ivec2 start = pixel * tile;
        ivec2 end = min(start + tile, extent);
        vec2 largest = vec2(0.0);
        for (int y = start.y; y < end.y; ++y)
            for (int x = start.x; x < end.x; ++x) {
                vec2 v = texelFetch(source, ivec2(x, y), 0).rg * vec2(extent);
                if (lengthSquared(v) > lengthSquared(largest)) largest = v;
            }
        result = vec4(velocity(largest / vec2(extent), vec2(extent)), 0.0, 0.0);
        return;
    }
    if (pass == 1) {
        ivec2 last = textureSize(source, 0) - 1;
        vec2 largest = vec2(0.0);
        int range = int(ceil(p.values.y / float(tile)));
        for (int y = -range; y <= range; ++y)
            for (int x = -range; x <= range; ++x) {
                vec2 v = texelFetch(source, clamp(pixel + ivec2(x, y), ivec2(0), last), 0).rg;
                if (lengthSquared(v) > lengthSquared(largest)) largest = v;
            }
        result = vec4(largest, 0.0, 0.0);
        return;
    }

    vec3 center = texture(source, uv).rgb;
    if (pass == 3) {
        result = vec4(center, 1.0);
        return;
    }
    vec2 extent = vec2(textureSize(source, 0));
    vec2 dominant = texelFetch(neighborImage, pixel / tile, 0).rg;
    float radius = length(dominant);
    if (radius < 0.5) {
        result = vec4(center, 1.0);
        return;
    }
    float centerDepth = viewDepth(uv);
    vec2 local = velocity(texture(surface, uv).rg, extent);
    vec3 sum = center;
    float total = 1.0;
    const int taps = 16;
    for (int i = 0; i < taps; ++i) {
        float t = (float(i) + 0.5) * (2.0 / float(taps)) - 1.0;
        // Interleave dominant and local directions so crossing objects retain their own motion.
        vec2 axis = (i % 2 == 0 || lengthSquared(local) < 0.25) ? dominant : local;
        vec2 offset = axis * t;
        float distance = length(offset);
        vec2 point = uv + offset / extent;
        if (any(lessThan(point, vec2(0.0))) || any(greaterThan(point, vec2(1.0)))) continue;
        vec2 sampleMotion = velocity(texture(surface, point).rg, extent);
        float sampleDepth = viewDepth(point);
        float depthFade = max(centerDepth * 0.02, 0.02);
        float behind = smoothstep(-depthFade, depthFade, sampleDepth - centerDepth);
        vec2 direction = normalize(axis);
        float fromSample = cone(distance, sampleMotion, direction);
        float fromCenter = cone(distance, local, direction);
        float weight = (1.0 - behind) * fromSample + behind * fromCenter + fromSample * fromCenter;
        sum += weight * texture(source, point).rgb;
        total += weight;
    }
    result = vec4(sum / total, 1.0);
}
