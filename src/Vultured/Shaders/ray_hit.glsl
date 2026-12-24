#include "lights.glsl"
#include "cloud_shadow.glsl"

layout(buffer_reference, std430, buffer_reference_align = 4) readonly buffer VertexAddress { float values[]; };
layout(buffer_reference, std430, buffer_reference_align = 4) readonly buffer IndexAddress { uint values[]; };
struct HitMaterial {
    vec4 color;
    vec4 emissionMetallic;
    vec4 surface;
    uvec4 textures; // w = light channels
    vec4 uvMatrix; // the texture mapping of ObjectData (common.glsl)
    vec4 uvOffset;
    vec4 triplanar;
    VertexAddress vertices;
    IndexAddress indices;
};
layout(std430, set = 2, binding = 0) readonly buffer HitMaterials { HitMaterial hitMaterials[]; };
layout(set = 2, binding = 1) uniform sampler2D hitTextures[64];

struct RayHit {
    vec3 position;
    vec3 normal;
    vec3 albedo;
    vec3 emission;
    float distance;
    float metallic;
    bool back;
    uint channels;
};

vec3 rayVertexPosition(VertexAddress vertices, uint index) {
    uint i = index * 13u;
    return vec3(vertices.values[i], vertices.values[i + 1u], vertices.values[i + 2u]);
}

vec2 rayVertexUv(VertexAddress vertices, uint index) {
    uint i = index * 13u + 6u;
    return vec2(vertices.values[i], vertices.values[i + 1u]);
}

vec3 rayVertexNormal(VertexAddress vertices, uint index) {
    uint i = index * 13u + 3u;
    return vec3(vertices.values[i], vertices.values[i + 1u], vertices.values[i + 2u]);
}

// Whether light with these shadow channels gets through. Objects outside them let it pass, which costs a look at each hit.
float rayLightVisibility(vec3 position, vec3 direction, float distance, uint mask, uint channels) {
    if (channels == 0xffffffffu) return rayVisibility(position, direction, distance, mask);
    rayQueryEXT query;
    rayQueryInitializeEXT(query, rayScene, gl_RayFlagsNoOpaqueEXT, mask, position, 0.001, direction, max(0.001, distance));
    while (rayQueryProceedEXT(query))
        if ((hitMaterials[rayQueryGetIntersectionInstanceCustomIndexEXT(query, false)].textures.w & channels) != 0u) return 0.0;
    return 1.0;
}

vec4 rayVertexColor(VertexAddress vertices, uint index) {
    return 1.0 - unpackUnorm4x8(IndexAddress(vertices).values[index * 13u + 12u]);
}

vec3 raySurfaceTexel(uint map, MappingPlanes planes) {
    vec3 sum = vec3(0);
    for (int i = 0; i < 3; ++i)
        if (planes.weight[i] > 0.0) sum += planes.weight[i] * textureLod(hitTextures[nonuniformEXT(map)], planes.uv[i], 0).rgb;
    return sum;
}

bool raySurfaceHit(vec3 origin, vec3 direction, float maximum, uint mask, out RayHit hit) {
    rayQueryEXT query;
    rayQueryInitializeEXT(query, rayScene, gl_RayFlagsOpaqueEXT, mask, origin, 0.002, direction, maximum);
    while (rayQueryProceedEXT(query)) {}
    if (rayQueryGetIntersectionTypeEXT(query, true) != gl_RayQueryCommittedIntersectionTriangleEXT) return false;

    HitMaterial material = hitMaterials[rayQueryGetIntersectionInstanceCustomIndexEXT(query, true)];
    uint primitive = 3u * uint(rayQueryGetIntersectionPrimitiveIndexEXT(query, true));
    uint a = material.indices.values[primitive];
    uint b = material.indices.values[primitive + 1u];
    uint c = material.indices.values[primitive + 2u];
    vec2 bary = rayQueryGetIntersectionBarycentricsEXT(query, true);
    vec2 uv = rayVertexUv(material.vertices, a) * (1.0 - bary.x - bary.y)
        + rayVertexUv(material.vertices, b) * bary.x + rayVertexUv(material.vertices, c) * bary.y;
    vec3 pa = rayVertexPosition(material.vertices, a);
    vec3 pb = rayVertexPosition(material.vertices, b);
    vec3 pc = rayVertexPosition(material.vertices, c);
    mat4x3 worldToObject = rayQueryGetIntersectionWorldToObjectEXT(query, true);
    vec3 geometric = normalize(transpose(mat3(worldToObject)) * cross(pb - pa, pc - pa));

    hit.channels = material.textures.w;
    hit.distance = rayQueryGetIntersectionTEXT(query, true);
    hit.position = origin + direction * hit.distance;
    hit.back = dot(geometric, direction) > 0.0 && material.surface.y == 0.0;
    hit.normal = faceforward(geometric, direction, geometric);
    MappingPlanes planes;
    if (material.triplanar.x == 0.0) {
        planes.uv[0] = mappingLinear(material.uvMatrix, uv) + material.uvOffset.xy;
        planes.weight = vec3(1, 0, 0);
    } else {
        vec3 smoothNormal = rayVertexNormal(material.vertices, a) * (1.0 - bary.x - bary.y)
            + rayVertexNormal(material.vertices, b) * bary.x + rayVertexNormal(material.vertices, c) * bary.y;
        planes = mappingPlanes(hit.position, normalize(transpose(mat3(worldToObject)) * smoothNormal),
            rayQueryGetIntersectionObjectToWorldEXT(query, true), material.triplanar, material.uvMatrix, material.uvOffset.xy);
    }
    hit.albedo = material.color.rgb * raySurfaceTexel(material.textures.x, planes);
    if (mod(material.triplanar.w, 2.0) == 0.0)
        hit.albedo *= (rayVertexColor(material.vertices, a) * (1.0 - bary.x - bary.y)
            + rayVertexColor(material.vertices, b) * bary.x + rayVertexColor(material.vertices, c) * bary.y).rgb;
    hit.metallic = material.emissionMetallic.w * raySurfaceTexel(material.textures.y, planes).b;
    hit.emission = material.emissionMetallic.rgb * raySurfaceTexel(material.textures.z, planes);
    return true;
}

vec3 rayHitRadiance(RayHit hit, float rayDistance, uint mask) {
    vec3 P = hit.position + 0.012 * hit.normal;
    vec3 sun = normalize(-frame.sunDirection.xyz);
    float cosine = max(dot(hit.normal, sun), 0.0);
    vec3 irradiance = vec3(0);
    if (cosine > 0.0 && (frame.lightMasks.x & hit.channels) != 0u)
        irradiance += frame.sunColor.rgb * cosine * cloudShadow(P) * rayLightVisibility(P, sun, rayDistance, mask, frame.lightMasks.w);
    uint lightCount = min(8u, uint(frame.lightGrid.w));
    for (uint i = 0u; i < lightCount; i++) {
        Light light = lights[i];
        if ((light.masks.x & hit.channels) == 0u) continue;
        vec3 delta = light.positionRange.xyz - P;
        float d2 = dot(delta, delta);
        float distance = sqrt(d2);
        if (distance <= 0.02 || distance >= light.positionRange.w) continue;
        vec3 L = delta / distance;
        float nDotL = max(dot(hit.normal, L), 0.0);
        if (nDotL <= 0.0) continue;
        float ratio = d2 / (light.positionRange.w * light.positionRange.w);
        float window = 1.0 - ratio * ratio;
        float cone = clamp(dot(-L, light.directionScale.xyz) * light.directionScale.w + light.colorOffset.w, 0.0, 1.0);
        if (light.extra.x > 0.5) {
            float emitting = dot(-L, light.directionScale.xyz);
            emitting = light.extra.w > 0.5 ? abs(emitting) : max(emitting, 0.0);
            cone = sqrt(emitting * length(cross(light.axisA.xyz, light.axisB.xyz)));
        } else if (cone > 0.0) cone *= sqrt(lightProfile(light, -L));
        if (cone > 0.0)
            irradiance += light.colorOffset.rgb * (nDotL * window * window * cone * cone / max(d2, 0.02))
                * rayLightVisibility(P, L, distance - 0.02, mask, light.masks.y);
    }
    return hit.emission + hit.albedo * (1.0 - hit.metallic) * irradiance * (1.0 / 3.14159265);
}
