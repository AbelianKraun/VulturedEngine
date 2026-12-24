// The WebGPU twin of wobble.shader.glsl. Its parameters and #pragma lines come from the GLSL file.
fn wave(position: vec3f) -> f32 {
    return sin(dot(position, parameters.direction) * parameters.frequency - shaderTime() * parameters.speed);
}

fn vertexOffset(i: VertexInput) -> vec3f {
    return i.normal * wave(i.position) * parameters.amplitude;
}

fn surface(i: ptr<function, SurfaceInput>, o: ptr<function, SurfaceOutput>) {
    let height = 0.5 + 0.5 * wave((*i).worldPosition);
    (*o).albedo = mix((*o).albedo, parameters.crest.rgb, height * height * 0.4);
}
