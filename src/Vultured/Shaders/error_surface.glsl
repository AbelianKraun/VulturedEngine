// Drawn in place of a custom shader that does not compile.
void surface(inout SurfaceInput i, inout SurfaceOutput o) {
    float dark = mod(dot(floor(i.worldPosition * 4.0 + 0.001), vec3(1.0)), 2.0);
    o.albedo = mix(vec3(1.0, 0.0, 1.0), vec3(0.01), dark);
    o.emissive = vec3(0.0);
    o.alpha = 1.0;
}
