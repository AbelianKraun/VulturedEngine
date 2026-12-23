// Reflection probes: pictures of the surroundings that replace the sky in reflections inside their volumes. Mirrors
// GpuReflectionProbe in ReflectionProbes.cs, which also evaluates the same weights and directions on the CPU.

#ifndef REFLECTION_PROBES
#define REFLECTION_PROBES

layout(set = 0, binding = 40) uniform samplerCubeArray reflectionProbeMap;

vec3 probeLocal(ReflectionProbe probe, vec4 v) {
    return vec3(dot(probe.axisX, v), dot(probe.axisY, v), dot(probe.axisZ, v));
}

// 1 inside the volume, falling to 0 over the blend distance. The centimetre keeps walls on the boundary inside.
float probeWeight(ReflectionProbe probe, vec3 local) {
    local -= probe.center.xyz;
    float outside = (probe.extent.w > 0.0 ? length(local) - probe.extent.x
        : length(max(abs(local) - probe.extent.xyz, vec3(0.0)))) - 0.01;
    return outside <= 0.0 ? 1.0 : outside < probe.center.w ? 1.0 - outside / probe.center.w : 0.0;
}

// Where the reflection leaves the projection box, seen from the place of the picture (Lagarde and Zanuttini 2012).
vec3 probeDirection(ReflectionProbe probe, vec3 local, vec3 direction) {
    vec3 along = probeLocal(probe, vec4(direction, 0.0));
    if (probe.boxMin.w == 0.0) return along;
    vec3 start = clamp(local, probe.boxMin.xyz, probe.boxMax.xyz);
    vec3 safe = mix(along, vec3(1e-6), lessThan(abs(along), vec3(1e-6)));
    vec3 reach = max((probe.boxMin.xyz - start) / safe, (probe.boxMax.xyz - start) / safe);
    vec3 hit = start + along * min(reach.x, min(reach.y, reach.z));
    return dot(hit, hit) > 1e-8 ? hit : along;
}

// What a surface reflects of its surroundings: the first two probes that reach it, then the sky.
vec3 reflectedEnvironment(vec3 position, vec3 direction, float roughness, vec3 sky) {
    vec3 sum = vec3(0.0);
    float remaining = 1.0;
    int used = 0;
    for (int i = 0; i < int(frame.reflectionProbeCount.x) && used < 2 && remaining > 0.0; ++i) {
        ReflectionProbe probe = frame.reflectionProbes[i];
        vec3 local = probeLocal(probe, vec4(position, 1.0));
        float weight = probeWeight(probe, local);
        if (weight <= 0.0) continue;
        if (probe.boxMax.w > 0.0)
            sum += remaining * weight * probe.boxMax.w * textureLod(reflectionProbeMap,
                vec4(probeDirection(probe, local, direction), probe.picture.x), probe.picture.y + roughness * probe.picture.z).rgb;
        remaining *= 1.0 - weight;
        ++used;
    }
    return sum + remaining * sky;
}

#endif
