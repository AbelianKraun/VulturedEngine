layout(location = 0) in vec3 worldPosition;
layout(location = 1) flat in vec4 sphere;
layout(location = 2) flat in float speed;

// The eye ray through this fragment and where it enters and leaves the sphere; false when it misses.
bool traceSphere(out vec3 origin, out vec3 direction, out vec2 hits) {
    vec3 forward = fluidForward();
    if (fluidOrthographic()) {
        direction = forward;
        origin = worldPosition - forward * viewDepthOf(worldPosition);
    } else {
        origin = fluid.camera.xyz;
        direction = normalize(worldPosition - origin);
    }
    vec3 offset = origin - sphere.xyz;
    float b = dot(offset, direction);
    float h = b * b - (dot(offset, offset) - sphere.w * sphere.w);
    if (h <= 0.0) return false;
    h = sqrt(h);
    hits = vec2(max(-b - h, 0.0), -b + h);
    return true;
}

// Distance along the ray to the opaque scene behind this fragment.
float opaqueDistance(vec3 origin, vec3 direction) {
    vec2 uv = gl_FragCoord.xy / fluid.target.xy;
    float depth = textureLod(opaqueDepth, uv, 0.0).r;
    if (depth >= 1.0) return 1e30;
    vec4 hit = frame.inverseViewProjection * vec4(uv * 2.0 - 1.0, depth, 1.0);
    return dot(hit.xyz / hit.w - origin, direction);
}
