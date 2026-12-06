// Shared by the half-resolution traces, temporal filter and bilateral upsample.
layout(std140, set = 0, binding = 0) uniform ScreenSpace {
    mat4 projection;
    mat4 inverseProjection;
    mat4 previousClipFromView;
    vec4 parameters;      // AO radius, SSR distance, SSR thickness, AO strength
    vec4 temporal;        // valid AO history, valid SSR history, frame sequence, near plane
    vec4 reflectionFade;  // edge width, roughness fade start/end
} screen;

layout(set = 0, binding = 1) uniform sampler2D depthImage;

const float screenPi = 3.14159265359;

bool onScreen(vec2 uv) { return all(greaterThanEqual(uv, vec2(0))) && all(lessThan(uv, vec2(1))); }

ivec2 fullPixel(vec2 uv) {
    ivec2 size = textureSize(depthImage, 0);
    return clamp(ivec2(uv * vec2(size)), ivec2(0), size - 1);
}

vec2 fullUv(ivec2 pixel) { return (vec2(pixel) + 0.5) / vec2(textureSize(depthImage, 0)); }
float depthAt(ivec2 pixel) { return texelFetch(depthImage, pixel, 0).r; }

vec3 viewPosition(vec2 uv, float depth) {
    vec4 point = screen.inverseProjection * vec4(uv * 2.0 - 1.0, depth, 1.0);
    return point.xyz / point.w;
}

float viewDepth(float depth) { return screen.projection[3][2] / (depth + screen.projection[2][2]); }

vec3 viewNormal(ivec2 pixel, float depth, vec3 point) {
    ivec2 size = textureSize(depthImage, 0);
    ivec2 left = max(pixel - ivec2(1, 0), ivec2(0));
    ivec2 right = min(pixel + ivec2(1, 0), size - 1);
    ivec2 top = max(pixel - ivec2(0, 1), ivec2(0));
    ivec2 bottom = min(pixel + ivec2(0, 1), size - 1);
    float zl = depthAt(left), zr = depthAt(right), zt = depthAt(top), zb = depthAt(bottom);
    // Choose the neighbour most likely to lie on the same surface, including at the screen boundary.
    vec3 dx = pixel.x == right.x || (pixel.x > 0 && abs(zl - depth) < abs(zr - depth))
        ? point - viewPosition(fullUv(left), zl) : viewPosition(fullUv(right), zr) - point;
    vec3 dy = pixel.y == bottom.y || (pixel.y > 0 && abs(zt - depth) < abs(zb - depth))
        ? point - viewPosition(fullUv(top), zt) : viewPosition(fullUv(bottom), zb) - point;
    vec3 n = cross(dy, dx);
    if (dot(n, n) < 1e-20) return normalize(-point);
    return normalize(dot(n, point) > 0.0 ? -n : n);
}

bool previousSurface(sampler2D previousDepth, vec3 point, out vec2 previousUv) {
    vec4 clip = screen.previousClipFromView * vec4(point, 1.0);
    if (clip.w <= 0.0 || clip.z < 0.0 || clip.z > clip.w) return false;
    previousUv = clip.xy / clip.w * 0.5 + 0.5;
    if (!onScreen(previousUv)) return false;
    float depth = textureLod(previousDepth, previousUv, 0.0).r;
    return depth < 1.0 && abs(viewDepth(depth) - clip.w) < max(0.035, 0.015 * clip.w);
}

float surfaceWeight(vec3 center, vec3 normal, vec3 samplePoint) {
    vec3 delta = samplePoint - center;
    // The local tangent plane lets a sloping surface interpolate while rejecting silhouette crossings.
    float planeError = abs(dot(delta, normal)) / max(0.015, 0.006 * -center.z);
    float depthError = abs(delta.z) / max(0.1, 0.05 * -center.z);
    return exp2(-4.0 * planeError - depthError);
}
