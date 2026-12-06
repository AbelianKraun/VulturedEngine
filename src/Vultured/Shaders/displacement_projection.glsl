mat4 displacementProjection(int pass) {
    if (pass == -2) return frame.viewProjection;
    return shadowPassProjection(pass);
}
