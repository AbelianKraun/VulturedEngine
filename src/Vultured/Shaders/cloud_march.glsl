#ifdef CLOUD_MSAA
layout(set = 1, binding = 4) uniform sampler2DMS sceneDepth;
#else
layout(set = 1, binding = 4) uniform sampler2D sceneDepth;
#endif

layout(location = 0) in vec2 uv;
layout(location = 0) out vec4 cloud;
// Negative for foreground, zero for clear sky, positive for a cloud hit (in metres).
layout(location = 1) out float cloudDistance;

bool hasSky(ivec2 pixel) {
#ifdef CLOUD_MSAA
    // Try sample zero first, then include partially covered pixels at silhouettes.
    for (int i = 0; i < textureSamples(sceneDepth); i++)
        if (texelFetch(sceneDepth, pixel, i).r >= 1.0) return true;
    return false;
#else
    return texelFetch(sceneDepth, pixel, 0).r >= 1.0;
#endif
}

void main() {
#ifdef CLOUD_MSAA
    ivec2 size = textureSize(sceneDepth);
#else
    ivec2 size = textureSize(sceneDepth, 0);
#endif
    ivec2 corner = max(ivec2(uv * vec2(size) - 0.5), ivec2(0));
    ivec2 next = min(corner + 1, size - 1);
    // Keep a low-resolution sample whenever its footprint includes sky.
    if (!hasSky(corner) && !hasSky(ivec2(next.x, corner.y)) &&
        !hasSky(ivec2(corner.x, next.y)) && !hasSky(next)) {
        cloud = CLEAR_CLOUD;
        cloudDistance = -1.0;
        return;
    }
    vec4 farPoint = frame.inverseViewProjection * vec4(uv * 2.0 - 1.0, 1.0, 1.0);
    vec3 direction = normalize(farPoint.xyz / farPoint.w - frame.cameraPosition.xyz);
    float jitter = cloudJitter(gl_FragCoord.xy, history.windDeltaAndJitter.w);
    cloud = marchClouds(frame.cameraPosition.xyz, direction, jitter, frame.cloudWind.w > 0.0 ? 36 : 24, cloudDistance);
}
