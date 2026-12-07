// Screen tile lists are sorted by draw order. Evaluate volumes on rasterized receiver samples
// before lighting, using the surface position and normal directly from the geometry pass.
struct ProjectedDecal {
    mat4 worldToBox;
    vec4 tint;
    vec4 surface;
    vec4 fade;
    vec4 maps;
    uvec4 layers;
};

layout(std430, set = 0, binding = 30) readonly buffer ProjectedDecals {
    ProjectedDecal data[];
} projectedDecals;
layout(std430, set = 0, binding = 31) readonly buffer DecalTiles {
    uint data[];
} decalTiles;
layout(set = 0, binding = 32) uniform sampler2DArray decalAlbedo;
layout(set = 0, binding = 33) uniform sampler2DArray decalNormals;

void applyDecals(vec3 position, vec3 geometric, uint receiver, inout vec3 normal,
                 inout vec3 albedo, inout float metallic, inout float roughness) {
    if (frame.decalView.x == 0.0 || receiver == 0u) return;
    // Take derivatives before entering the tile loop. Neighbouring lanes may test different decals.
    vec3 dpdx = dFdx(position);
    vec3 dpdy = dFdy(position);
    const ivec2 grid = ivec2(32, 18);
    ivec2 tile = clamp(ivec2(gl_FragCoord.xy * vec2(grid) / frame.lightView.xy), ivec2(0), grid - 1);
    uint header = uint(2 * (tile.y * grid.x + tile.x));
    uint end = decalTiles.data[header + 1u];
    for (uint i = decalTiles.data[header]; i < end; i++) {
        ProjectedDecal decal = projectedDecals.data[decalTiles.data[i]];
        if ((receiver & decal.layers.x) == 0u) continue;
        mat4 box = decal.worldToBox;
        vec3 local = (box * vec4(position, 1.0)).xyz;
        if (any(greaterThan(abs(local), vec3(0.5)))) continue;

        vec3 axis = normalize(vec3(box[0].z, box[1].z, box[2].z));
        float weight = smoothstep(decal.fade.x, decal.fade.y, dot(geometric, axis));
        if (decal.fade.w > 0.0)
            weight *= 1.0 - smoothstep(decal.fade.z, decal.fade.w, distance(position, frame.cameraPosition.xyz));
        if (weight <= 0.0) continue;

        if (decal.maps.w > 0.0) {
            // Wet mask (DecalMask): soaked below the box height surface.y, drying out towards the top and the outline.
            vec2 across = abs(local.xy) * 2.0;
            float outline = decal.maps.w > 1.5 ? length(across) : max(across.x, across.y);
            float soak = weight * clamp(decal.surface.x, 0.0, 1.0) * (1.0 - smoothstep(decal.surface.y, 0.5, local.z))
                * (1.0 - smoothstep(0.7, 1.0, outline));
            albedo *= mix(vec3(1.0), decal.tint.rgb, soak);
            if (decal.surface.z >= 0.0) roughness = mix(roughness, clamp(decal.surface.z, 0.045, 1.0), soak);
            normal = normalize(mix(normal, geometric, 0.6 * soak));
            continue;
        }
        vec3 u = vec3(box[0].x, box[1].x, box[2].x);
        vec3 v = -vec3(box[0].y, box[1].y, box[2].y);
        vec2 uv = vec2(0.5 + local.x, 0.5 - local.y);
        vec2 dx = vec2(dot(u, dpdx), dot(v, dpdx));
        vec2 dy = vec2(dot(u, dpdy), dot(v, dpdy));
        vec4 color = decal.tint;
        if (decal.maps.x >= 0.0)
            color *= textureGrad(decalAlbedo, vec3(uv, decal.maps.x), dx, dy);
        weight *= clamp(color.a * decal.surface.x, 0.0, 1.0);
        albedo = mix(albedo, color.rgb, weight * clamp(decal.surface.y, 0.0, 1.0));
        if (decal.surface.z >= 0.0) roughness = mix(roughness, clamp(decal.surface.z, 0.045, 1.0), weight);
        if (decal.surface.w >= 0.0) metallic = mix(metallic, min(decal.surface.w, 1.0), weight);
        if (decal.maps.y >= 0.0 && decal.maps.z > 0.0 && weight > 0.0) {
            // Reconstruct the U/V tangent frame on the receiver, retaining the underlying normal map.
            vec3 tangent = cross(v, geometric);
            tangent *= dot(tangent, u) < 0.0 ? -1.0 : 1.0;
            tangent -= normal * dot(tangent, normal);
            if (dot(tangent, tangent) > 1e-10) {
                tangent = normalize(tangent);
                vec3 bitangent = cross(normal, tangent);
                bitangent *= dot(bitangent, v) < 0.0 ? -1.0 : 1.0;
                vec3 mapped = textureGrad(decalNormals, vec3(uv, decal.maps.y), dx, dy).xyz * 2.0 - 1.0;
                mapped.xy *= decal.maps.z * weight;
                normal = normalize(tangent * mapped.x + bitangent * mapped.y + normal * max(mapped.z, 0.01));
            }
        }
    }
}
