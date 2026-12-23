layout(location = 0) in vec3 worldPosition;
layout(location = 1) in vec3 worldNormal;
layout(location = 2) in vec2 splatUv;

layout(location = 0) out vec4 outColor;
#ifdef SCREEN_PREPASS
layout(location = 1) out vec2 outVelocity;
#endif

layout(set = 1, binding = 0) uniform sampler2D splatMap; // Weights of the four layers
layout(set = 1, binding = 1) uniform sampler2D layerTexture0; // rgb = albedo, a = height, for each layer
layout(set = 1, binding = 2) uniform sampler2D layerTexture1;
layout(set = 1, binding = 3) uniform sampler2D layerTexture2;
layout(set = 1, binding = 4) uniform sampler2D layerTexture3;

// Terrain settings ride in the push constant block the other pipelines use for objects.
#define layerTiling object.baseColor
#define layerRoughness object.surface
#define heightSharpness abs(object.emissive.x)
#define alpineMaterials (object.emissive.x < 0.0)

// A second, much larger sample breaks up the visible repetition of the tiling image.
vec4 sampleLayer(sampler2D tex, float tiling) {
    vec2 uv = worldPosition.xz * tiling;
    vec4 near = texture(tex, uv);
    float macro = texture(tex, uv * 0.093 + vec2(0.37, 0.71)).g;
    near.rgb *= 0.75 + 0.5 * macro;
    return near;
}

vec4 sampleAlpineRock(vec3 p, vec3 axes, float distanceToCamera, vec4 detail) {
    // Offset each projection so the broad rock pattern does not line up across adjacent faces.
    vec3 broad = p * 0.19;
    vec4 macro = texture(layerTexture2, broad.zy + vec2(0.13, 0.51)) * axes.x
        + texture(layerTexture2, broad.xz + vec2(0.71, 0.29)) * axes.y
        + texture(layerTexture2, broad.xy + vec2(0.43, 0.91)) * axes.z;
    float distanceBlend = smoothstep(45.0, 1000.0, distanceToCamera);
    vec3 shaded = detail.rgb * mix(0.64, 1.24, macro.a);
    return vec4(mix(shaded, macro.rgb, distanceBlend * 0.62), mix(detail.a, macro.a, distanceBlend));
}

void main() {
    float distanceToCamera = length(frame.cameraPosition.xyz - worldPosition);
    vec4 weights = texture(splatMap, splatUv);
    vec4 s0 = sampleLayer(layerTexture0, layerTiling.x);
    vec4 s1 = sampleLayer(layerTexture1, layerTiling.y);
    vec4 s2 = sampleLayer(layerTexture2, layerTiling.z);
    // Project the rock layer onto the cliff faces. Use the unperturbed normal so bump detail cannot
    // change projections. Flat ground keeps the same top-down mapping as the other three layers.
    vec3 axis = abs(normalize(worldNormal));
    vec3 weights3 = axis * axis;
    weights3 *= weights3;
    weights3 /= max(dot(weights3, vec3(1.0)), 1e-5);
    vec3 rock = worldPosition * layerTiling.z;
    vec4 wallX = texture(layerTexture2, rock.zy);
    vec4 wallZ = texture(layerTexture2, rock.xy);
    s2 = wallX * weights3.x + s2 * weights3.y + wallZ * weights3.z;
    if (alpineMaterials) s2 = sampleAlpineRock(rock, weights3, distanceToCamera, s2);
    vec4 s3 = sampleLayer(layerTexture3, layerTiling.w);

    // Height-based blending: where two layers mix, the one whose texture is higher there wins, so
    // grass pokes through dirt and rock shows between stones instead of a plain cross-fade.
    vec4 heights = vec4(s0.a, s1.a, s2.a, s3.a);
    vec4 claim = weights * (0.3 + heights);
    vec4 blend = max(claim - max(max(claim.x, claim.y), max(claim.z, claim.w)) * heightSharpness, vec4(0.0));
    blend /= max(dot(blend, vec4(1.0)), 1e-4);

    vec3 albedo = s0.rgb * blend.x + s1.rgb * blend.y + s2.rgb * blend.z + s3.rgb * blend.w;
    float roughness = dot(blend, layerRoughness);
    if (alpineMaterials) roughness = clamp(roughness + blend.z * (0.17 * s2.a - 0.07), 0.04, 1.0);
    float height = dot(blend, heights);

    // Bump from the blended height, using screen-space derivatives; faded out with distance.
    vec3 N = normalize(worldNormal);
    float bump = 0.9 * (1.0 - smoothstep(25.0, 90.0, distanceToCamera));
    vec3 dpdx = dFdx(worldPosition);
    vec3 dpdy = dFdy(worldPosition);
    float dhdx = dFdx(height);
    float dhdy = dFdy(height);
    vec3 r1 = cross(dpdy, N);
    vec3 r2 = cross(N, dpdx);
    float det = dot(dpdx, r1);
    vec3 gradient = sign(det) * (dhdx * r1 + dhdy * r2);
    float bumpDepth = bump * 0.02;
    if (alpineMaterials) bumpDepth += blend.z * smoothstep(35.0, 140.0, distanceToCamera)
        * (1.0 - smoothstep(1000.0, 2500.0, distanceToCamera)) * 0.9;
    N = normalize(abs(det) * N - bumpDepth * gradient);

    float metallic = 0.0;
    vec3 geometric = normalize(worldNormal);
    applyDecals(worldPosition, geometric, floatBitsToUint(frame.decalView.y), N, albedo, metallic, roughness);
    weatherSurface(worldPosition, geometric, N, albedo, metallic, roughness);
#ifdef SCREEN_PREPASS
    if (surfacePass == 1) {
        outColor = packScreenSurface(roughness, worldNormal);
        vec4 world = vec4(worldPosition, 1.0);
        outVelocity = screenVelocity(frame.viewProjection * world, frame.previousViewProjection * world);
        return;
    }
#endif

    float occlusion = mix(0.7, 1.0, height);
    debugTexture(layerTexture0, dpdx.xz * layerTiling.x, dpdy.xz * layerTiling.x, worldPosition);
    vec3 color = lightSurface(worldPosition, N, geometric, albedo, metallic, roughness, occlusion);
    outColor = vec4(applySurfaceAtmosphere(color, worldPosition), 1.0);
}
