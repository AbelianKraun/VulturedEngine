// The WebGPU twin of dissolve.shader.glsl. Its parameters come from the GLSL file.
fn hash(point: vec3f) -> f32 {
    let p = fract(point * 0.3183099 + vec3f(0.71, 0.113, 0.419)) * 17.0;
    return fract(p.x * p.y * p.z * (p.x + p.y + p.z));
}

fn noise(p: vec3f) -> f32 {
    let cell = floor(p);
    var f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    let e = vec2f(0.0, 1.0);
    return mix(
        mix(mix(hash(cell + e.xxx), hash(cell + e.yxx), f.x), mix(hash(cell + e.xyx), hash(cell + e.yyx), f.x), f.y),
        mix(mix(hash(cell + e.xxy), hash(cell + e.yxy), f.x), mix(hash(cell + e.xyy), hash(cell + e.yyy), f.x), f.y), f.z);
}

fn surface(i: ptr<function, SurfaceInput>, o: ptr<function, SurfaceOutput>) {
    let pattern = noise((*i).worldPosition * parameters.scale) * 0.7 + noise((*i).worldPosition * parameters.scale * 2.3) * 0.3;
    let left = pattern - parameters.amount;
    (*o).alpha = select(0.0, 1.0, left > 0.0);
    (*o).emissive += parameters.glow.rgb * (1.0 - smoothstep(0.0, parameters.edge, left));
}
