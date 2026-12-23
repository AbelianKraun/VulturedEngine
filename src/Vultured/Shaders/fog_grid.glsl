// Exponential boundaries share the cluster near and far planes (FogMath and LightClusters).
float fogSliceDepth(float slice) {
    return frame.lightView.z * exp(frame.fogGrid.y * slice / max(frame.fogGrid.x, 1.0));
}

float fogSliceCoordinate(float depth, float nearPlane, float logDepthRange) {
    return log(max(depth, nearPlane) / nearPlane) * (frame.fogGrid.x / logDepthRange);
}

// The points a froxel column covers: origin + direction * view depth. The direction advances one unit of view depth.
struct FogRay {
    vec3 origin;
    vec3 direction;
};

FogRay fogRay(vec2 uv) {
    vec4 p = frame.inverseViewProjection * vec4(uv * 2.0 - 1.0, 0.0, 1.0);
    vec3 nearPoint = p.xyz / p.w;
    if (orthographicView()) {
        vec4 plane = frame.orthographicViewDepth;
        return FogRay(nearPoint - plane.xyz * dot(plane, vec4(nearPoint, 1.0)), plane.xyz);
    }
    return FogRay(frame.cameraPosition.xyz, (nearPoint - frame.cameraPosition.xyz) / frame.lightView.z);
}
