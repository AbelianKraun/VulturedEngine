// Chunk distance to the camera determines the factor in both the scene and shadow passes.
float terrainMorphFactor() {
    float morph = object.emissive.y;
    if (morph == 0.0) return 0.0;

    int stride = int(object.emissive.z);
    int side = int(object.emissive.w);
    int gridCount = side * side;
    int vertex = gl_VertexIndex % (gridCount + 4 * side);
    // In a skirt row only the coordinate along the edge matters; its fixed coordinate is even.
    int coordinates = vertex < gridCount
        ? (vertex % side) | (vertex / side)
        : (vertex - gridCount) % side;
    return (coordinates & stride) != 0 ? morph : 0.0;
}
