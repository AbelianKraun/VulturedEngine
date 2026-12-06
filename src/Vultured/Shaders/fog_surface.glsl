layout(set = 0, binding = 19) uniform sampler3D integratedFog;

vec4 sampleFog(float viewDepth) {
    if (frame.fogGrid.x == 0.0) return vec4(0.0, 0.0, 0.0, 1.0);
    float slices = frame.fogGrid.x;
    float z = fogSliceCoordinate(viewDepth, frame.lightView.z, frame.fogGrid.y);
    // Texel zero is the near plane and texel 'slices' is the far plane.
    vec3 uvw = vec3(gl_FragCoord.xy / frame.lightView.xy, (clamp(z, 0.0, slices) + 0.5) / (slices + 1.0));
    return textureLod(integratedFog, uvw, 0.0);
}

vec3 applyFog(vec3 color, float viewDepth) {
    vec4 fog = sampleFog(viewDepth);
    return color * fog.a + fog.rgb;
}
