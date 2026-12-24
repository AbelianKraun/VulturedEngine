// The WebGPU twin of hologram.shader.glsl. Its parameters and #pragma lines come from the GLSL file.
fn vertexUv(i: VertexInput, uv: vec2f) -> vec2f {
    return uv + vec2f(0.0, shaderTime() * parameters.speed * 0.2);
}

fn surface(i: ptr<function, SurfaceInput>, o: ptr<function, SurfaceOutput>) {
    let rim = pow(1.0 - clamp(abs(dot((*i).worldNormal, (*i).viewDirection)), 0.0, 1.0), 2.0);
    var line = 1.0;
    if (parameters.scanLines != 0u) {
        line = smoothstep(0.2, 0.8, 0.5 + 0.5 * sin(((*i).worldPosition.y - shaderTime() * parameters.speed * 0.2) * parameters.lines * 6.2831853));
    }
    let light = textureSample(pattern, patternSampler, (*i).uv).rgb;
    (*o).albedo = parameters.tint.rgb * (0.3 + 1.6 * rim) * light;
    (*o).emissive = vec3f(0.0);
    (*o).alpha = clamp((0.2 + 0.8 * rim) * (0.35 + 0.65 * line), 0.0, 1.0);
}
