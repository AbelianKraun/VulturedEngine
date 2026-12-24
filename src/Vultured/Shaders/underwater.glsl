// Light in the water around the camera: absorption, and one bounce of daylight off the water itself. For the surface seen
// from below and for the underwater view. Include water.glsl and surface_lighting.glsl first; frame.underwater.waters[0]
// is the water the camera is in.

vec3 worldAt(vec2 uv, float depth) {
    vec4 p = frame.inverseViewProjection * vec4(uv * 2.0 - 1.0, depth, 1.0);
    return p.xyz / p.w;
}

float stillLevel(vec2 xz) {
    CausticWater around = frame.underwater.waters[0];
    return around.center.y + dot(around.slope.xy, xz - around.center.xz);
}

float depthUnder(vec3 position) { return max(stillLevel(position.xz) - position.y, 0.0); }

// The sun as a ray that has entered the water: towards the surface, along the light.
vec3 sunInWater() {
    vec2 bent = -frame.sunDirection.xz / WATER_IOR;
    return vec3(bent.x, sqrt(max(1.0 - dot(bent, bent), 0.0)), bent.y);
}

vec3 daylightLeft(float depth) { return exp(-water.medium.rgb * (water.medium.w * depth)); }

// Radiance that length metres of water add along a ray, seen through the water in front of it: the integral of
// extinction * colour * daylight(depth) * transmission. The daylight falls exponentially too, so it has a closed form.
vec3 scatteredLight(vec3 origin, vec3 direction, float length) {
    vec3 up = vec3(0.0, 1.0, 0.0);
    float height = max(-frame.sunDirection.y, 0.0);
    vec3 light = texture(irradianceMap, up).rgb + sunLight() * (height / 3.14159265);
    // Water scatters forwards: it glows around the sun.
    float glow = pow(max(dot(direction, sunInWater()), 0.0), 6.0) * step(1e-3, height);
    vec3 extinction = max(water.medium.rgb, vec3(1e-4));
    vec3 rate = extinction * (1.0 - water.medium.w * direction.y);
    vec3 x = rate * length;
    vec3 integral = mix((1.0 - exp(-clamp(x, vec3(-30.0), vec3(80.0)))) / rate, vec3(length), lessThan(abs(x), vec3(1e-3)));
    return water.deepColor.rgb * light * (1.0 + 1.5 * glow) * extinction * daylightLeft(depthUnder(origin)) * integral;
}

// A colour seen through the water. depth is how deep the point of that colour lies, which dims the daylight on it.
vec3 throughWater(vec3 color, vec3 origin, vec3 direction, float length, float depth) {
    return color * exp(-water.medium.rgb * length) * daylightLeft(depth) + scatteredLight(origin, direction, length);
}
