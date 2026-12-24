// Jelly: waves run through the mesh in the vertex stage, and the shadow follows. The surface is the material's own, tinted
// where a wave lifts it.
#pragma parameter float amplitude = 0.08 range(0, 0.5)
#pragma parameter float frequency = 7 range(0, 30)
#pragma parameter float speed = 3 range(0, 10)
#pragma parameter vec3 direction = (0, 1, 0)
#pragma parameter color crest = (0.9, 1, 0.5, 1)
#pragma bounds 0.5

float wave(vec3 position) {
    return sin(dot(position, parameters.direction) * parameters.frequency - shaderTime * parameters.speed);
}

vec3 vertexOffset(VertexInput i) {
    return i.normal * wave(i.position) * parameters.amplitude;
}

void surface(inout SurfaceInput i, inout SurfaceOutput o) {
    float height = 0.5 + 0.5 * wave(i.worldPosition);
    o.albedo = mix(o.albedo, parameters.crest.rgb, height * height * 0.4);
}
