// Exponential boundaries share the cluster near and far planes (FogMath and LightClusters).
float fogSliceDepth(float slice) {
    return frame.lightView.z * exp(frame.fogGrid.y * slice / max(frame.fogGrid.x, 1.0));
}

float fogSliceCoordinate(float depth, float nearPlane, float logDepthRange) {
    return log(max(depth, nearPlane) / nearPlane) * (frame.fogGrid.x / logDepthRange);
}

// For a perspective camera, this ray advances by one unit of view depth per step.
vec3 fogRay(vec2 uv) {
    vec4 p = frame.inverseViewProjection * vec4(uv * 2.0 - 1.0, 0.0, 1.0);
    return (p.xyz / p.w - frame.cameraPosition.xyz) / frame.lightView.z;
}
