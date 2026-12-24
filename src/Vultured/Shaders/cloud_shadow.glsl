// Shadows of the clouds overhead, read from the map cloud_shadow.frag draws once a frame. Include common.glsl first.
#ifndef CLOUD_SHADOW
#define CLOUD_SHADOW
layout(set = 0, binding = 42) uniform sampler2D cloudShadowMap;

// Share of the sunlight that passes the clouds on its way to a point, 1 without cloud shadows. The map holds it where the
// rays cross the base of the clouds, finest around the camera and with no edge: each half axis covers every distance.
float cloudShadow(vec3 p) {
    if (frame.cloudShadow.x <= 0.0) return 1.0;
    float rise = frame.cloudShape.z - p.y;
    vec2 at = p.xz + frame.cloudShadowSun.xy * rise - frame.cloudShadow.zw;
    float light = textureLod(cloudShadowMap, at / (frame.cloudShadow.y + abs(at)) * 0.5 + 0.5, 0.0).r;
    // Inside the clouds the shadow thins out towards their top.
    return mix(light, 1.0, clamp(-rise / max(frame.cloudShape.w, 1.0), 0.0, 1.0));
}
#endif
