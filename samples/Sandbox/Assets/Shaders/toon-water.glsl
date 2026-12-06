void surface(inout SurfaceInput i, inout SurfaceOutput o) {
    vec2 uv = i.uv + parameters.flow * shaderTime;
    float phase = 20.0 * uv.x + 2.2 * sin(13.0 * uv.y);
    float wave = sin(phase) + 0.55 * sin(31.0 * uv.y - 7.0 * uv.x);
    float crest = smoothstep(0.72, 0.86, wave);
    float trough = smoothstep(-0.55, -0.45, wave);
    o.albedo = mix(parameters.deep.rgb * mix(0.52, 1.0, trough), parameters.foam.rgb, crest);
    o.normal = normalize(vec3(0.15 * cos(phase), 0.18 * cos(31.0 * uv.y - 7.0 * uv.x), 1.0));
    o.roughness = mix(0.21, 0.48, crest);
    o.metallic = 0.2;
    o.emissive = parameters.foam.rgb * crest * 0.16;
}
