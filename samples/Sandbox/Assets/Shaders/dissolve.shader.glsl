// Burns the surface away along a noise pattern, with a glowing edge.
#pragma parameter float amount = 0.4 range(0, 1)
#pragma parameter float edge = 0.06 range(0.01, 0.3)
#pragma parameter float scale = 5 range(1, 20)
#pragma parameter color glow = (6, 1.2, 0.1, 1)

float hash(vec3 p) {
    p = fract(p * 0.3183099 + vec3(0.71, 0.113, 0.419));
    p *= 17.0;
    return fract(p.x * p.y * p.z * (p.x + p.y + p.z));
}

float noise(vec3 p) {
    vec3 cell = floor(p);
    vec3 f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    vec2 e = vec2(0.0, 1.0);
    return mix(
        mix(mix(hash(cell + e.xxx), hash(cell + e.yxx), f.x), mix(hash(cell + e.xyx), hash(cell + e.yyx), f.x), f.y),
        mix(mix(hash(cell + e.xxy), hash(cell + e.yxy), f.x), mix(hash(cell + e.xyy), hash(cell + e.yyy), f.x), f.y), f.z);
}

void surface(inout SurfaceInput i, inout SurfaceOutput o) {
    float pattern = noise(i.worldPosition * parameters.scale) * 0.7 + noise(i.worldPosition * parameters.scale * 2.3) * 0.3;
    float left = pattern - parameters.amount;
    // Alpha below the material's cutoff leaves a hole, in the shadow too.
    o.alpha = left > 0.0 ? 1.0 : 0.0;
    o.emissive += parameters.glow.rgb * (1.0 - smoothstep(0.0, parameters.edge, left));
}
