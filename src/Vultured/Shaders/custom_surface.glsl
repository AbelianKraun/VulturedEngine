struct SurfaceInput {
    vec2 uv;
    vec3 worldPosition;
    vec3 worldNormal;
    vec4 worldTangent;
    vec3 viewDirection;
    vec4 color; // the mesh's vertex colour, white without one
};

struct SurfaceOutput {
    vec3 albedo;
    vec3 normal;
    float metallic;
    float roughness;
    float occlusion;
    vec3 emissive;
    float alpha;
};

struct VertexInput {
    vec3 position;
    vec3 normal;
    vec2 uv;
    vec4 tangent;
};

#ifdef CUSTOM_FRAGMENT
layout(location = 8) in vec4 vertexColor;

void surface(inout SurfaceInput i, inout SurfaceOutput o);

SurfaceOutput evaluateSurface() {
    vec4 base = texture(albedoTexture, texCoord) * vertexColor * object.baseColor;
    vec3 mr = texture(metallicRoughnessTexture, texCoord).rgb;
    vec3 normal = vec3(0, 0, 1);
    if (object.surface.z > 0.0) {
        vec4 normalMatrix = objects.data[instanceIndex].normalUvMatrix;
        vec2 normalUv = mappingLinear(normalMatrix, texCoord) + objects.data[instanceIndex].uvOffset.zw;
        normal = mappingNormal(decodeSurfaceNormal(texture(normalTexture, normalUv).xyz, NORMAL_BC5),
            objects.data[instanceIndex].uvMatrix, normalMatrix);
        normal.xy *= object.surface.z;
    }
    SurfaceInput i = SurfaceInput(texCoord, worldPosition, normalize(worldNormal), worldTangent,
        viewDirectionFrom(worldPosition), vertexColor);
    SurfaceOutput o = SurfaceOutput(base.rgb, normal, object.surface.x * mr.b, object.surface.y * mr.g,
        mix(1.0, texture(occlusionTexture, texCoord).r, object.emissive.a),
        object.emissive.rgb * texture(emissiveTexture, texCoord).rgb, base.a);
    surface(i, o);
    return o;
}
#else
// User surface functions can refer to these even when compiled with vertexOffset.
layout(set = 1, binding = 0) uniform sampler2D albedoTexture;
layout(set = 1, binding = 1) uniform sampler2D normalTexture;
layout(set = 1, binding = 2) uniform sampler2D metallicRoughnessTexture;
layout(set = 1, binding = 3) uniform sampler2D occlusionTexture;
layout(set = 1, binding = 4) uniform sampler2D emissiveTexture;
#endif
