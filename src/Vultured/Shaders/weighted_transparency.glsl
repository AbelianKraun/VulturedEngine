// Weighted blended order-independent transparency (McGuire and Bavoil 2013); weighted_transparency.frag puts the sums
// over the scene. Colour adds up and alpha multiplies by 1 - alpha in both targets, so they share one blend state.
// The browser's counterpart is weighted_fragment in mesh.wgsl.
layout(location = 1) out vec4 outWeight;

void weightTransparency(vec3 position) {
    float alpha = clamp(outColor.a, 0.0, 1.0);
    float depth = orthographicView() ? dot(vec4(position, 1.0), frame.orthographicViewDepth) : 1.0 / gl_FragCoord.w;
    float near = pow(abs(depth) / 10.0, 3.0), far = pow(abs(depth) / 200.0, 6.0);
    float weight = alpha * clamp(1.0 / (1e-6 + near + far), 1e-3, 300.0);
    // Half floats end at 65504: a very bright surface counts less, so that the sum of a hundred of them does not overflow.
    vec3 color = outColor.rgb * alpha;
    weight = min(weight, 512.0 / max(max(color.r, max(color.g, color.b)), 1e-4));
    outColor = vec4(color * weight, alpha);
    outWeight = vec4(alpha * weight, 0.0, 0.0, alpha);
}
