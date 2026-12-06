vec4 postProcess(vec2 uv) {
    vec2 radial = uv * 2.0 - 1.0;
    float radius = dot(radial, radial);
    vec2 pixel = uv * resolution;
    vec2 shift = vec2(0.75 / resolution.x, 0.0);
    vec3 split = vec3(texture(previousPass, uv + shift).r, texture(previousPass, uv).g,
        texture(previousPass, uv - shift).b);
    float lines = 0.5 - 0.5 * cos(pixel.y * 2.0944);
    float mask = 1.0 - parameters.strength * (0.72 * lines + 0.27 * radius * radius);
    float depth = texture(sceneDepth, uv).r;
    vec3 scene = texture(sceneColor, uv).rgb;
    return vec4(mix(split, scene, smoothstep(0.995, 1.0, depth) * 0.45) * mask, 1.0);
}
