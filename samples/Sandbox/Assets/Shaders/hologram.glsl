#ifdef CUSTOM_VERTEX
vec3 vertexOffset(VertexInput i) {
    float wave = sin(i.position.y * 22.0 - shaderTime * 4.5);
    float pulse = sin(i.position.y * 4.0 - shaderTime * 2.0);
    return vec3(wave * wave * pulse, 0.0, wave * 0.35) * parameters.amplitude;
}
#endif

#ifdef CUSTOM_FRAGMENT
void surface(inout SurfaceInput i, inout SurfaceOutput o) {
    float rim = pow(1.0 - clamp(dot(i.worldNormal, i.viewDirection), 0.0, 1.0), 3.0);
    float sweep = 0.5 + 0.5 * sin(i.worldPosition.y * 47.0 - shaderTime * 6.0);
    float band = smoothstep(0.78, 0.94, sweep);
    o.albedo = parameters.tint.rgb * 0.12;
    o.emissive = parameters.tint.rgb * (0.25 + 1.35 * rim + 0.65 * band);
    o.alpha = 0.15 + 0.58 * rim + 0.21 * band;
}
#endif
