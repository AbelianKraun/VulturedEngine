// The wind at a world point: the same formulas as WindMath.cs, so shaders and the CPU agree.
// Define WIND as the WindField to read, then include this file.

float windGust(float gustiness, float travel, float phase) {
    float wave = travel * 0.35 - phase;
    return 1.0 + gustiness * (0.6 * sin(wave) + 0.4 * sin(2.3 * wave + 1.7));
}

vec3 windEddies(vec3 p, float phase) {
    return vec3(sin(p.z * 0.9 + p.y * 0.5 + phase * 1.3), 0.5 * sin(p.x * 1.1 + p.z * 0.7 + phase * 1.7),
        sin(p.x * 0.8 - p.y * 0.6 + phase * 1.1));
}

vec3 windZone(int i, vec3 p) {
    vec4 point = vec4(p, 1.0);
    vec3 local = vec3(dot(WIND.sources[i].x, point), dot(WIND.sources[i].y, point), dot(WIND.sources[i].z, point));
    vec4 flow = WIND.sources[i].flow;
    vec3 share = abs(local);
    float distance = flow.w == 0.0 ? max(share.x, max(share.y, share.z)) : flow.w == 1.0 ? length(local) : max(share.y, length(local.xz));
    if (!(distance <= 1.0)) return vec3(0.0);
    vec4 center = WIND.sources[i].center;
    float t = center.w <= 0.0 ? 1.0 : clamp((1.0 - distance) / center.w, 0.0, 1.0);
    float weight = t * t * (3.0 - 2.0 * t);

    vec4 speeds = WIND.sources[i].speeds;
    vec3 way = p - center.xyz;
    vec3 velocity;
    float travel;
    if (flow.w == 0.0) {
        velocity = flow.xyz * speeds.x;
        travel = dot(way, flow.xyz);
    } else if (flow.w == 1.0) {
        travel = length(way);
        velocity = way * (speeds.x * min(length(local) * 6.0, 1.0) / max(travel, 1e-5));
    } else {
        vec3 outward = way - flow.xyz * dot(way, flow.xyz);
        travel = length(outward);
        float spin = min(length(local.xz) * 6.0, 1.0) / max(travel, 1e-5);
        velocity = (cross(flow.xyz, outward) * speeds.x - outward * speeds.z) * spin + flow.xyz * speeds.y;
    }
    vec4 gusts = WIND.sources[i].gusts;
    return (velocity * windGust(gusts.x, travel, gusts.y) + windEddies(p, gusts.z) * (abs(speeds.x) * speeds.w)) * weight;
}

vec3 windAt(vec3 p) {
    vec3 wind = WIND.mean.xyz;
    vec4 gusts = WIND.gusts;
    float speed = length(wind);
    if ((gusts.x != 0.0 || gusts.z != 0.0) && speed >= 1e-4)
        wind = wind * windGust(gusts.x, dot(p, wind) / speed, gusts.y) + windEddies(p, gusts.w) * (speed * gusts.z);
    int count = int(WIND.mean.w);
    for (int i = 0; i < count; i++) wind += windZone(i, p);
    return wind;
}
