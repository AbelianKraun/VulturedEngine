void surface(inout SurfaceInput i, inout SurfaceOutput o) {
    float noise = texture(noiseMap, i.uv * 1.4).r;
    float edge = noise - parameters.threshold;
    o.alpha *= step(0.0, edge);
    o.emissive += parameters.rimColor.rgb * (1.0 - smoothstep(0.0, 0.065, edge));
    o.albedo *= 0.6 + 0.65 * noise;
}
