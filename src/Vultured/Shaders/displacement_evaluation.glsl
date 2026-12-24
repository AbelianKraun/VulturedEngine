layout(triangles, equal_spacing, cw) in;
layout(location = 0) in vec3 patchPosition[];
layout(location = 1) in vec3 patchNormal[];
layout(location = 2) in vec2 patchUv[];
layout(location = 3) in vec4 patchTangent[];
layout(location = 4) in vec3 patchPrevious[];
layout(location = 5) patch in ivec2 patchInstancePass;
layout(location = 6) in vec3 patchPreviousNormal[];
layout(location = 7) in vec4 patchColor[];

layout(set = 1, binding = 16) uniform sampler2D heightTexture;
layout(location = 0) out vec3 worldPosition;
layout(location = 1) out vec3 worldNormal;
layout(location = 2) out vec2 texCoord;
layout(location = 5) flat out int instanceIndex;
layout(location = 8) out vec4 vertexColor;
#ifndef DISPLACEMENT_SHADOW
layout(location = 3) out vec4 worldTangent;
layout(location = 4) out vec4 previousClip;
#endif

#define interpolatePatch(value) (value[0] * gl_TessCoord.x + value[1] * gl_TessCoord.y + value[2] * gl_TessCoord.z)

vec3 unitNormal(vec3 normal) {
    float squared = dot(normal, normal);
    return squared > 1e-12 ? normal * inversesqrt(squared) : vec3(0, 1, 0);
}

void main() {
    ObjectData instance = objects.data[patchInstancePass.x];
    mat3 normalMatrix = objectNormalMatrix(instance);
    texCoord = materialUv(instance, interpolatePatch(patchUv));
    vec3 localNormal = interpolatePatch(patchNormal);
    vec3 normal = unitNormal(normalMatrix * localNormal);
    // Mip zero is shared by adjacent patches and all passes, independently of their raster footprint.
    float height = textureLod(heightTexture, texCoord, 0.0).r;
    vec3 world = (instance.model * vec4(interpolatePatch(patchPosition), 1.0)).xyz;
    world += normal * ((height - instance.displacement.y) * instance.displacement.x);
    gl_Position = displacementProjection(patchInstancePass.y) * vec4(world, 1.0);
    worldPosition = world;
    worldNormal = normal;
    instanceIndex = patchInstancePass.x;
    vertexColor = interpolatePatch(patchColor);
#ifndef DISPLACEMENT_SHADOW
    vec4 tangent = interpolatePatch(patchTangent);
    worldTangent = vec4(mat3(instance.model) * tangent.xyz, tangent.w);
    if (frame.motionHistory.x == 0.0) {
        previousClip = gl_Position;
        return;
    }
    vec3 previous = (instance.previousModel * vec4(interpolatePatch(patchPrevious), 1.0)).xyz;
    if (instance.previousDisplacement.w == 3.0) {
        mat3 linear = mat3(instance.previousModel);
        mat3 previousNormal = abs(determinant(linear)) > 1e-12 ? transpose(inverse(linear)) : normalMatrix;
        previous += unitNormal(previousNormal * interpolatePatch(patchPreviousNormal))
            * ((height - instance.previousDisplacement.y) * instance.previousDisplacement.x);
    }
    previousClip = frame.previousViewProjection * vec4(previous, 1.0);
#endif
}
