// The surface seen from under water: a window to the sky inside the critical angle, a mirror of the depths outside it.
// Include underwater.glsl and the fragment inputs of water_fragment.glsl first.

// What a refracted ray meets above the water: the picture where it shows that direction, the environment elsewhere.
vec3 aboveWater(vec3 direction, vec3 light) {
    vec3 sky = reflectedSurroundings(worldPosition, direction, 0.0);
    // The environment leaves out the sun.
    sky += sunLight() * (12.0 * smoothstep(0.9975, 0.9995, dot(direction, light)));
    float reach = 1000.0;
    for (int i = 0; i < 3; i++) {
        vec4 clip = frame.viewProjection * vec4(worldPosition + direction * reach, 1.0);
        if (clip.w <= 1e-4) return sky;
        vec2 uv = clip.xy / clip.w * 0.5 + 0.5;
        vec2 edge = smoothstep(vec2(0.0), vec2(0.08), uv) * smoothstep(vec2(0.0), vec2(0.08), 1.0 - uv);
        float weight = edge.x * edge.y;
        if (weight <= 0.0) return sky;
        float depth = textureLod(opaqueDepth, uv, 0.0).r;
        if (depth >= 1.0) return mix(sky, textureLod(opaqueColor, uv, 0.0).rgb, weight);
        vec3 hit = worldAt(uv, depth);
        if (hit.y < worldPosition.y - 0.02) return sky; // Something under water stands in front.
        // The ray of a near object is another one than that of the sky behind it.
        float distance = max(dot(hit - worldPosition, direction), 0.05);
        if (i == 2 || abs(distance - reach) < 0.05 * reach) return mix(sky, textureLod(opaqueColor, uv, 0.0).rgb, weight);
        reach = distance;
    }
    return sky;
}

// What the mirrored ray meets below: the sea bed where the picture has it, else open water.
vec3 mirroredDepths(vec3 direction) {
    const int steps = 16;
    float reach = min(4.0 / max(min(water.medium.r, min(water.medium.g, water.medium.b)), 0.05), 40.0);
    float previous = 0.0;
    for (int i = 1; i <= steps; i++) {
        float t = float(i) / float(steps);
        t *= t * reach;
        vec3 p = worldPosition + direction * t;
        vec4 clip = frame.viewProjection * vec4(p, 1.0);
        if (clip.w <= frame.lightView.z) break;
        vec2 uv = clip.xy / clip.w * 0.5 + 0.5;
        if (any(lessThan(uv, vec2(0.0))) || any(greaterThan(uv, vec2(1.0)))) break;
        float depth = textureLod(opaqueDepth, uv, 0.0).r;
        if (depth < 1.0) {
            vec3 hit = worldAt(uv, depth);
            float behind = distance(p, frame.cameraPosition.xyz) - distance(hit, frame.cameraPosition.xyz);
            if (behind > 0.0 && behind < 2.0 * (t - previous) + 0.2) {
                vec2 edge = smoothstep(vec2(0.0), vec2(0.1), uv) * smoothstep(vec2(0.0), vec2(0.1), 1.0 - uv);
                vec3 found = throughWater(textureLod(opaqueColor, uv, 0.0).rgb, worldPosition, direction, t, depthUnder(hit));
                return mix(scatteredLight(worldPosition, direction, 1000.0), found, edge.x * edge.y);
            }
        }
        previous = t;
    }
    return scatteredLight(worldPosition, direction, 1000.0);
}

// normal points down, at the eye.
vec3 undersideColor(vec3 normal, vec3 view, vec3 light, float foam) {
    float inside = dot(normal, view);
    if (inside < 0.02) {
        normal = normalize(normal + view * (0.02 - inside));
        inside = dot(normal, view);
    }
    vec3 mirrored = reflect(-view, normal);
    mirrored = normalize(vec3(mirrored.x, min(mirrored.y, -0.01), mirrored.z));
    float sine = WATER_IOR * WATER_IOR * (1.0 - inside * inside); // Squared, of the angle in the air.
    float fresnel = 1.0;
    vec3 window = vec3(0.0);
    if (sine < 1.0) {
        float outside = sqrt(1.0 - sine);
        float s = (WATER_IOR * inside - outside) / (WATER_IOR * inside + outside);
        float p = (WATER_IOR * outside - inside) / (WATER_IOR * outside + inside);
        fresnel = 0.5 * (s * s + p * p);
        vec3 out_ = normalize(refract(-view, normal, WATER_IOR));
        window = aboveWater(normalize(vec3(out_.x, max(out_.y, 0.005), out_.z)), light);
    }
    vec3 color = fresnel < 1.0 ? window * (1.0 - fresnel) : vec3(0.0);
    if (fresnel > 0.01) color += mirroredDepths(mirrored) * fresnel;
    // Foam shines through from above.
    vec3 daylight = texture(irradianceMap, vec3(0, 1, 0)).rgb + sunLight() * (max(light.y, 0.0) / PI);
    return mix(color, daylight * vec3(0.30, 0.38, 0.40), foam * 0.7);
}
