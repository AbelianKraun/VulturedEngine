// A projection made of light: bright at grazing angles, crossed by lines that scroll. Use it with alpha mode Blend.
#pragma unlit
#pragma parameter color tint = (0.05, 0.8, 1.4, 1)
#pragma parameter float speed = 0.6 range(-3, 3)
#pragma parameter float lines = 28 range(1, 80)
#pragma parameter toggle scanLines = true
#pragma parameter texture pattern

// The vertex stage scrolls the pattern texture up the surface.
vec2 vertexUv(VertexInput i, vec2 uv) {
    return uv + vec2(0.0, shaderTime * parameters.speed * 0.2);
}

void surface(inout SurfaceInput i, inout SurfaceOutput o) {
    float rim = pow(1.0 - clamp(abs(dot(i.worldNormal, i.viewDirection)), 0.0, 1.0), 2.0);
    float line = 1.0;
    if (parameters.scanLines)
        line = smoothstep(0.2, 0.8, 0.5 + 0.5 * sin((i.worldPosition.y - shaderTime * parameters.speed * 0.2) * parameters.lines * 6.2831853));
    vec3 light = texture(pattern, i.uv).rgb;
    o.albedo = parameters.tint.rgb * (0.3 + 1.6 * rim) * light;
    o.emissive = vec3(0.0);
    o.alpha = clamp((0.2 + 0.8 * rim) * (0.35 + 0.65 * line), 0.0, 1.0);
}
