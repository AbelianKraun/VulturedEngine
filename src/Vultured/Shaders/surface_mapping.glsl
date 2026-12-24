// Samples a material's maps through its texture mapping: the mesh's uv, already transformed in the vertex shader and
// shifted by parallax, or a triplanar projection. main calls mapSurface before the first sample.
#ifndef DISPLACEMENT_FRAGMENT
layout(location = 5) flat in int instanceIndex;
#endif

#ifndef CUSTOM_SURFACE
layout(location = 8) in vec4 vertexColor;

const vec4 SHARED_UV = vec4(1.0, 0.0, 0.0, 1.0);

#ifdef DISPLACEMENT_FRAGMENT
vec4 sampleMapped(sampler2D map, vec4 matrix, vec2 offset) {
    return textureGrad(map, mappingLinear(matrix, reliefUv) + offset, mappingLinear(matrix, reliefUvDx), mappingLinear(matrix, reliefUvDy));
}
#else
vec2 mappedUv;
bool mappedPlanes = false;
MappingPlanes planes;
vec2 planeDx[3], planeDy[3];
vec3 mappedFacing;

void mapSurface(vec3 position, vec3 normal, vec2 uv) {
    mappedUv = uv;
    vec4 settings = objects.data[instanceIndex].triplanar;
    vec3 dx = dFdx(position), dy = dFdy(position);
    if (settings.x == 0.0) return;
    vec4 matrix = objects.data[instanceIndex].uvMatrix;
    mappedPlanes = true;
    mappedFacing = normal;
    planes = mappingPlanes(position, normal, mat4x3(objects.data[instanceIndex].model), settings, matrix,
        objects.data[instanceIndex].uvOffset.xy);
    // From the position, because the uv of a plane jumps where the surface turns to its other side.
    for (int i = 0; i < 3; ++i) {
        planeDx[i] = mappingLinear(matrix, mappingPlaneUv(planes, i, dx) * settings.y);
        planeDy[i] = mappingLinear(matrix, mappingPlaneUv(planes, i, dy) * settings.y);
    }
}

vec4 samplePlane(sampler2D map, int i, vec4 matrix, vec2 offset) {
    return textureGrad(map, mappingLinear(matrix, planes.uv[i]) + offset, mappingLinear(matrix, planeDx[i]), mappingLinear(matrix, planeDy[i]));
}

vec4 sampleMapped(sampler2D map, vec4 matrix, vec2 offset) {
    if (!mappedPlanes) return texture(map, mappingLinear(matrix, mappedUv) + offset);
    vec4 sum = vec4(0.0);
    for (int i = 0; i < 3; ++i)
        if (planes.weight[i] > 0.0) sum += planes.weight[i] * samplePlane(map, i, matrix, offset);
    return sum;
}
#endif

// Derivatives of the coordinate sampleSurface reads at, on the plane that weighs most for a triplanar projection.
void mappedGradients(out vec2 dx, out vec2 dy) {
#ifdef DISPLACEMENT_FRAGMENT
    dx = reliefUvDx;
    dy = reliefUvDy;
#else
    dx = dFdx(mappedUv);
    dy = dFdy(mappedUv);
    if (!mappedPlanes) return;
    vec3 weight = planes.weight;
    int plane = weight.x >= max(weight.y, weight.z) ? 0 : weight.y >= weight.z ? 1 : 2;
    dx = planeDx[plane];
    dy = planeDy[plane];
#endif
}

vec4 sampleSurface(sampler2D map) {
    return sampleMapped(map, SHARED_UV, vec2(0.0));
}

// The albedo and alpha of the surface: the map, the mesh's vertex colour and the base colour.
vec4 baseSurface(sampler2D albedo) {
    return sampleSurface(albedo) * vertexColor * objects.data[instanceIndex].baseColor;
}

vec4 sampleNormalMap(sampler2D map) {
    return sampleMapped(map, objects.data[instanceIndex].normalUvMatrix, objects.data[instanceIndex].uvOffset.zw);
}

// The world normal from a normal map. basis = the mesh's tangent frame around the surface normal in its third column.
// ownUv: the material's base normal map, which can have a transform of its own.
vec3 mappedNormal(sampler2D map, mat3 basis, float strength, uint flag, bool ownUv) {
    vec4 matrix = ownUv ? objects.data[instanceIndex].normalUvMatrix : SHARED_UV;
    vec2 offset = ownUv ? objects.data[instanceIndex].uvOffset.zw : vec2(0.0);
#ifndef DISPLACEMENT_FRAGMENT
    if (mappedPlanes) {
        // Whiteout blending: each plane's bump tilts the surface normal in that plane's frame, so no tangents are needed.
        float side = dot(basis[2], mappedFacing) < 0.0 ? -1.0 : 1.0;
        vec3 n = basis[2] * side;
        vec3 sum = vec3(0.0);
        for (int i = 0; i < 3; ++i) {
            if (planes.weight[i] <= 0.0) continue;
            vec3 bump = mappingNormal(decodeSurfaceNormal(samplePlane(map, i, matrix, offset).xyz, flag), objects.data[instanceIndex].uvMatrix, matrix);
            bump.xy = bump.xy * strength + vec2(dot(n, planes.right[i]), dot(n, planes.up[i]));
            bump.z *= dot(n, planes.axis[i]);
            sum += planes.weight[i] * (planes.right[i] * bump.x + planes.up[i] * bump.y + planes.axis[i] * bump.z);
        }
        return side * normalize(sum);
    }
#endif
    vec3 bump = mappingNormal(decodeSurfaceNormal(sampleMapped(map, matrix, offset).xyz, flag), objects.data[instanceIndex].uvMatrix, matrix);
    return normalize(basis * vec3(bump.xy * strength, bump.z));
}
#endif
