// Clustered point, spot and rectangular lights, bound in the frame set. The layouts here must match ClusteredLights.cs.

#include "lights.glsl"
#include "cloud_shadow.glsl"
#define GROUND_MARK_SURFACE
#include "ground_marks.glsl"
layout(std430, set = 0, binding = 4) readonly buffer ClusterRanges { uvec2 clusterRanges[]; }; // x = offset, y = count
layout(std430, set = 0, binding = 5) readonly buffer ClusterIndices { uint clusterIndices[]; };

// Cookies and area-light images (see LightImages.cs): a 2D array for spot cookies, a cube array for point cookies.
layout(set = 0, binding = 10) uniform sampler2DArray lightImages;
layout(set = 0, binding = 11) uniform samplerCubeArray lightCubes;

layout(set = 0, binding = 34) uniform sampler2DArrayShadow projectorShadowAtlas;
layout(set = 0, binding = 35) uniform sampler2D projectorImage0;
layout(set = 0, binding = 36) uniform sampler2D projectorImage1;
layout(set = 0, binding = 37) uniform sampler2D projectorImage2;
layout(set = 0, binding = 38) uniform sampler2D projectorImage3;

vec4 projectorImage(int index, vec2 uv, vec2 dx, vec2 dy) {
    switch (index) {
        case 0: return textureGrad(projectorImage0, uv, dx, dy);
        case 1: return textureGrad(projectorImage1, uv, dx, dy);
        case 2: return textureGrad(projectorImage2, uv, dx, dy);
        default: return textureGrad(projectorImage3, uv, dx, dy);
    }
}

bool projectorLight(int index, vec3 position, vec3 dx, vec3 dy, out vec3 L, out vec3 radiance) {
    Projector light = frame.projectors[index];
    vec4 clip = light.viewProjection * vec4(position, 1.0);
    if (clip.w <= 0.0 || clip.z < 0.0 || clip.z > clip.w || any(greaterThan(abs(clip.xy), vec2(clip.w))))
        return false;

    vec3 ndc = clip.xyz / clip.w;
    vec2 uv = ndc.xy * 0.5 + 0.5;
    vec2 edge = min(uv, 1.0 - uv);
    float edgeFade = light.colorSoftness.w > 0.0 ? smoothstep(0.0, light.colorSoftness.w, min(edge.x, edge.y)) : 1.0;
    float vignette = 1.0 - light.vignette * dot(ndc.xy, ndc.xy) * 0.5;
    vec3 fromLight = position - light.positionFar.xyz;
    float ratio = dot(fromLight, light.forwardOrthographic.xyz) / light.positionFar.w;
    float ratio2 = ratio * ratio;
    float window = max(1.0 - ratio2 * ratio2, 0.0);
    float distance2 = max(dot(fromLight, fromLight), 1e-4);
    bool parallel = light.forwardOrthographic.w > 0.5;
    L = parallel ? -light.forwardOrthographic.xyz : -fromLight * inversesqrt(distance2);
    float attenuation = window * window * edgeFade * vignette / (parallel ? 1.0 : distance2);

    vec4 gx = light.viewProjection * vec4(dx, 0.0);
    vec4 gy = light.viewProjection * vec4(dy, 0.0);
    vec2 uvDx = (gx.xy - ndc.xy * gx.w) * (0.5 / clip.w);
    vec2 uvDy = (gy.xy - ndc.xy * gy.w) * (0.5 / clip.w);
    vec4 image = projectorImage(index, uv, uvDx, uvDy);
    float visibility = 1.0;
    if (light.castShadows != 0u)
        visibility = textureGrad(projectorShadowAtlas, vec4(uv, float(index), ndc.z - 0.00015), vec2(0), vec2(0));
    radiance = light.colorSoftness.rgb * image.rgb * (image.a * attenuation * visibility);
    return true;
}

// Clip W is constant for an orthographic camera, so its view depth comes from the position.
float surfaceViewDepth(vec3 position, float clipDepth) {
    return orthographicView() ? dot(vec4(position, 1.0), frame.orthographicViewDepth) : clipDepth;
}

// The cluster holding the fragment: screen tile from gl_FragCoord, depth slice from view depth (exponential).
uvec2 lightCluster(vec2 uv, float viewDepth) {
    ivec3 grid = ivec3(frame.lightGrid.xyz);
    ivec2 tile = ivec2(uv * vec2(grid.xy));
    int slice = int(floor(log(max(viewDepth, frame.lightView.z) / frame.lightView.z) * frame.lightView.w));
    ivec3 cell = clamp(ivec3(tile, slice), ivec3(0), grid - 1);
    return clusterRanges[cell.x + grid.x * (cell.y + grid.y * cell.z)];
}

// Radiance scale of light i at a surface point, and the unit direction towards it.
// Inverse-square falloff windowed to reach exactly zero at the range, times the spot cone's smooth edge.
float lightAttenuation(Light light, vec3 position, out vec3 L) {
    vec3 toLight = light.positionRange.xyz - position;
    float distanceSquared = dot(toLight, toLight);
    float range = light.positionRange.w;
    float ratio = distanceSquared / (range * range);
    float window = clamp(1.0 - ratio * ratio, 0.0, 1.0);
    L = toLight * inversesqrt(max(distanceSquared, 1e-8));
    // Point lights have scale 0 and offset 1, so the cone term is 1.
    float cone = clamp(dot(-L, light.directionScale.xyz) * light.directionScale.w + light.colorOffset.w, 0.0, 1.0);
    if (window * cone <= 0.0) return 0.0;
    return window * window * cone * cone * lightProfile(light, -L) / max(distanceSquared, 1e-4);
}

// The light channels of the surface being shaded: the object's own, or those of terrain, vegetation, water and sprites.
uint lightReceiver() {
#ifdef VOLUMETRIC_FOG_COMPUTE
    return frame.lightMasks.z;
#elif defined(VULTURED_TOON_CONSTANTS) || defined(MATERIAL_LAYERS)
    return floatBitsToUint(objects.data[instanceIndex].normalRows[2].w);
#else
    return frame.lightMasks.y;
#endif
}

// The sun's colour, black where its channels leave the surface out.
vec3 sunLight() {
    return (frame.lightMasks.x & lightReceiver()) != 0u ? frame.sunColor.rgb : vec3(0.0);
}

// Spot cookie coordinates for a point: the image is projected through the cone as by a camera with a field of view of
// twice the outer angle, so the cone's circle is inscribed in the image. Row 0 of the image is the top.
vec2 spotCookieUv(Light light, vec3 position) {
    vec3 fromLight = position - light.positionRange.xyz;
    float depth = max(dot(fromLight, light.directionScale.xyz), 1e-4);
    vec2 p = vec2(dot(fromLight, light.axisA.xyz), dot(fromLight, light.axisB.xyz)) / depth;
    return vec2(0.5 + 0.5 * p.x, 0.5 - 0.5 * p.y);
}

#ifdef VOLUMETRIC_FOG_COMPUTE
vec3 sampleFogCookie(Light light, vec3 position) {
    if (light.extra.y >= 0.0)
        return textureLod(lightImages, vec3(spotCookieUv(light, position), light.extra.y), 0.0).rgb;
    if (light.extra.z >= 0.0)
        return textureLod(lightCubes, vec4(position - light.positionRange.xyz, light.extra.z), 0.0).rgb;
    return vec3(1.0);
}
#else
// Colour a cookie multiplies the light by at a point. The derivatives are those of the world position, taken by the
// caller outside the light loop because the loop's trip count differs between pixels.
vec3 lightCookie(Light light, vec3 position, vec3 dPdx, vec3 dPdy) {
    if (light.extra.y >= 0.0) {
        vec2 uv = spotCookieUv(light, position);
        vec2 ddx = spotCookieUv(light, position + dPdx) - uv;
        vec2 ddy = spotCookieUv(light, position + dPdy) - uv;
        return textureGrad(lightImages, vec3(uv, light.extra.y), ddx, ddy).rgb;
    }
    if (light.extra.z >= 0.0) {
        vec3 fromLight = position - light.positionRange.xyz;
        return textureGrad(lightCubes, vec4(fromLight, light.extra.z), dPdx, dPdy).rgb;
    }
    return vec3(1.0);
}

#endif

layout(set = 0, binding = 1) uniform sampler2DArrayShadow shadowMap;

// Filtered sun visibility from one cascade's shadow map.
float cascadeVisibility(int cascade, vec3 worldPosition, vec3 N) {
    // Offset along the normal by a couple of texels so the surface doesn't shadow itself at any cascade.
    vec4 clip = frame.lightViewProjection[cascade] * vec4(worldPosition + N * frame.cascadeTexels[cascade] * 2.0, 1.0);
    vec3 ndc = clip.xyz / clip.w;
    if (ndc.z > 1.0) return 1.0;

    vec2 uv = ndc.xy * 0.5 + 0.5;
#ifdef VOLUMETRIC_FOG_COMPUTE
    return textureGrad(shadowMap, vec4(uv, float(cascade), ndc.z), vec2(0.0), vec2(0.0));
#elif defined(VULTURED_GRASS_LIGHTING)
    return texture(shadowMap, vec4(uv, float(cascade), ndc.z));
#else
    vec2 texel = 1.0 / vec2(textureSize(shadowMap, 0).xy);
    float sum = 0.0;
    for (int x = -1; x <= 1; x++)
        for (int y = -1; y <= 1; y++)
            sum += texture(shadowMap, vec4(uv + vec2(x, y) * texel, float(cascade), ndc.z));
    return sum / 9.0;
#endif
}

int shadowCascade(float viewDepth) {
    int cascade = 0;
    for (int i = 0; i < 3; i++)
        if (viewDepth > frame.cascadeSplits[i]) cascade++;
    return cascade;
}

// Fraction of sunlight reaching the point, from 0 (shadowed) to 1.
// The cascade is chosen by view depth and blended into the next one over the last tenth of its range,
// and shadows fade out towards the shadow distance. Those of the clouds reach everywhere.
#ifndef RELIEF_SUN_VISIBILITY
#define RELIEF_SUN_VISIBILITY 1.0
#endif
float sunVisibility(vec3 worldPosition, vec3 N, float viewDepth) {
    if (dot(frame.shadowViewDepth.xyz, frame.shadowViewDepth.xyz) > 0.0)
        viewDepth = dot(frame.shadowViewDepth, vec4(worldPosition, 1.0));
    float clouds = cloudShadow(worldPosition);
    float shadowDistance = frame.cascadeSplits.w;
    if (viewDepth >= shadowDistance) return clouds;

    int cascade = shadowCascade(viewDepth);
    float visibility = cascadeVisibility(cascade, worldPosition, N);
    if (cascade < 3) {
        float end = frame.cascadeSplits[cascade];
        float start = cascade == 0 ? 0.0 : frame.cascadeSplits[cascade - 1];
        float blend = smoothstep(end - 0.1 * (end - start), end, viewDepth);
        if (blend > 0.0) visibility = mix(visibility, cascadeVisibility(cascade + 1, worldPosition, N), blend);
    }
    float fade = 1.0 - smoothstep(0.85 * shadowDistance, shadowDistance, viewDepth);
    return clouds * mix(1.0, visibility, fade);
}

// Shadow maps of point, spot and area lights. Every map is a square tile of one atlas; LocalShadowPlanner.cs decides
// which lights have one and Renderer.LocalShadows.cs draws them.
layout(set = 0, binding = 29) uniform sampler2DArrayShadow localShadowAtlas;

// A point light has six consecutive 90 degree views in +X, -X, +Y, -Y, +Z, -Z order.
int pointShadowFace(vec3 direction) {
    vec3 a = abs(direction);
    if (a.x >= max(a.y, a.z)) return direction.x >= 0.0 ? 0 : 1;
    if (a.y >= a.z) return direction.y >= 0.0 ? 2 : 3;
    return direction.z >= 0.0 ? 4 : 5;
}

int localShadowTile(LocalShadow shadow, vec3 direction) {
    return int(shadow.projection.x) + (shadow.projection.y > 0.5 ? pointShadowFace(direction) : 0);
}

// How much of its shadow a light keeps at a point: less towards the shadow distance and towards the edge of a cone's map.
// clip = the point in the map.
float localShadowStrength(LocalShadow shadow, vec4 clip, float eyeDistance) {
    if (clip.w <= 0.0) return 0.0; // Behind a spot or area light.
    float strength = 1.0 - smoothstep(0.8 * shadow.sourceX.w, shadow.sourceX.w, eyeDistance);
    if (shadow.projection.y < 0.5) {
        vec2 edge = abs(clip.xy) / clip.w;
        strength *= 1.0 - smoothstep(0.95, 1.0, max(edge.x, edge.y));
    }
    return strength;
}

#ifdef VOLUMETRIC_FOG_COMPUTE
// Share of a light that reaches a point in the air, which needs no bias. The light has a shadow map.
float airShadowVisibility(Light light, vec3 position) {
    LocalShadow shadow = frame.localShadows[int(light.axisB.w) - 1];
    vec3 fromLight = position - light.positionRange.xyz;
    ShadowTile tile = frame.shadowTiles[localShadowTile(shadow, fromLight)];
    vec4 clip = tile.viewProjection * vec4(fromLight, 0.0);
    float strength = localShadowStrength(shadow, clip, length(position - frame.cameraPosition.xyz));
    if (strength <= 0.0) return 1.0;
    // Bilinear reads stay inside the tile.
    float inset = 0.5 / shadow.filterSize.x;
    vec2 uv = clamp(clip.xy / clip.w * 0.5 + 0.5, inset, 1.0 - inset);
    float depth = shadow.projection.z + shadow.projection.w / clip.w;
    float lit = textureGrad(localShadowAtlas, vec4(tile.rect.xy + uv * tile.rect.z, tile.rect.w, min(depth, 1.0)), vec2(0), vec2(0));
    return mix(1.0, lit, strength);
}
#endif

#ifndef VOLUMETRIC_FOG_COMPUTE
// Surface lighting shared by mesh, terrain, grass and vegetation.
// Cook-Torrance BRDF, split-sum image-based lighting, the shadowed sun and the clustered point, spot and rectangular
// lights (with cookies and area-light images), all as functions of a world-space position so any fragment shader can
// light its surface.

// Soft shadows follow percentage-closer soft shadows: find how far the occluders near the line to the light are, derive
// the width of the penumbra from that distance and the size of the light, and filter over that width. Every sample is
// compared with the plane of the receiver, so wide filters do not make a tilted surface shadow itself.

layout(set = 0, binding = 39) uniform sampler2DArray localShadowDepth;

// The search assumes no occluder nearer the light than 40% of the way; closer ones get this softness too.
const float SHADOW_SEARCH = 1.5;
// Widest search and penumbra, as a fraction of the half-width of a map.
const float SHADOW_MAX_WIDTH = 0.3;

// The rays from a light around the receiver, ray + x * axisX + y * axisY, projected into its map once: the clip
// coordinates (x, y, w) and the facing of the receiver's plane are linear in the offset. Only a point light, whose rays
// can cross to another face, projects every ray on its own.
struct ShadowRays {
    LocalShadow shadow;
    vec3 ray, axisX, axisY;
    vec3 clip, clipX, clipY;
    vec4 rect;
    vec3 facing; // dot with (1, x, y) gives dot(normal, direction)
    float planeDistance;
    float receiver;
    bool cube;
};

ShadowRays shadowRays(LocalShadow shadow, vec3 ray, vec3 axisX, vec3 axisY, vec3 normal, float planeDistance, float receiver) {
    ShadowTile tile = frame.shadowTiles[localShadowTile(shadow, ray)];
    mat4 view = tile.viewProjection;
    return ShadowRays(shadow, ray, axisX, axisY, (view * vec4(ray, 0.0)).xyw, (view * vec4(axisX, 0.0)).xyw,
        (view * vec4(axisY, 0.0)).xyw, tile.rect, vec3(dot(normal, ray), dot(normal, axisX), dot(normal, axisY)),
        planeDistance, receiver, shadow.projection.y > 0.5);
}

// Where a ray lands in the atlas. `axis` is its length along the map's axis.
vec3 localShadowUv(ShadowRays rays, vec2 offset, out float axis) {
    vec3 clip = rays.clip + offset.x * rays.clipX + offset.y * rays.clipY;
    vec4 rect = rays.rect;
    if (rays.cube) {
        vec3 direction = rays.ray + offset.x * rays.axisX + offset.y * rays.axisY;
        ShadowTile tile = frame.shadowTiles[localShadowTile(rays.shadow, direction)];
        clip = (tile.viewProjection * vec4(direction, 0.0)).xyw;
        rect = tile.rect;
    }
    axis = max(clip.z, 1e-5);
    // Bilinear reads stay inside the tile.
    float inset = 0.5 / rays.shadow.filterSize.x;
    vec2 uv = clamp(clip.xy / axis * 0.5 + 0.5, inset, 1.0 - inset);
    return vec3(rect.xy + uv * rect.z, rect.w);
}

// Length at which a ray from the light reaches the plane of the receiver. Occluders beyond the receiver cannot shade
// it, so the length never exceeds the receiver's own.
float receiverLength(ShadowRays rays, vec2 offset) {
    float facing = dot(rays.facing, vec3(1.0, offset));
    float hit = abs(facing) > 1e-4 ? rays.planeDistance / facing : rays.receiver;
    return hit > 0.0 ? min(hit, rays.receiver) : rays.receiver;
}

float localShadowTap(ShadowRays rays, vec2 offset) {
    float axis;
    vec3 uv = localShadowUv(rays, offset, axis);
    float depth = rays.shadow.projection.z + rays.shadow.projection.w / (receiverLength(rays, offset) * axis);
    return textureGrad(localShadowAtlas, vec4(uv, min(depth, 1.0)), vec2(0), vec2(0));
}

vec3 anyPerpendicular(vec3 v) {
    return normalize(cross(v, abs(v.y) < 0.9 ? vec3(0, 1, 0) : vec3(1, 0, 0)));
}

vec2 shadowDisk(int index, int count, float rotation) {
    float angle = float(index) * 2.39996323 + rotation;
    return sqrt((float(index) + 0.5) / float(count)) * vec2(cos(angle), sin(angle));
}

float localShadowVisibility(Light light, vec3 position, vec3 normal, vec3 toLight) {
    int slot = int(light.axisB.w) - 1;
    if (slot < 0) return 1.0;
    LocalShadow shadow = frame.localShadows[slot];
    float eyeDistance = length(position - frame.cameraPosition.xyz);
    if (eyeDistance >= shadow.sourceX.w) return 1.0;

    vec3 lightPosition = light.positionRange.xyz;
    vec3 fromLight = position - lightPosition;
    mat4 view = frame.shadowTiles[localShadowTile(shadow, fromLight)].viewProjection;
    vec4 clip = view * vec4(fromLight, 0.0);
    float strength = localShadowStrength(shadow, clip, eyeDistance);
    if (strength <= 0.0) return 1.0;

    // Move the receiver off its surface. Both offsets are in world units and stay bounded at grazing angles.
    float texelWorld = 2.0 * clip.w * shadow.filterSize.w / shadow.filterSize.x;
    float cosine = clamp(dot(normal, toLight), -1.0, 1.0);
    float slope = sqrt(max(1.0 - cosine * cosine, 0.0));
    vec3 receiverPosition = position + texelWorld
        * (normal * ((cosine < 0.0 ? -1.0 : 1.0) * shadow.filterSize.z * (0.25 + 0.75 * slope))
           + toLight * (shadow.filterSize.y * (0.25 + 0.5 * slope)));
    vec3 ray = receiverPosition - lightPosition;
    float receiver = max(length(ray), 1e-4);
    float planeDistance = dot(normal, ray);
    ray /= receiver;
    float texel = texelWorld / receiver;

    bool sphere = shadow.sourceY.w > 0.5;
    if (sphere ? shadow.sourceX.x <= 0.0 : dot(shadow.sourceX.xyz, shadow.sourceX.xyz) <= 0.0) {
        vec3 right = normalize(vec3(view[0].x, view[1].x, view[2].x));
        vec3 down = normalize(vec3(view[0].y, view[1].y, view[2].y));
        ShadowRays rays = shadowRays(shadow, ray, right, down, normal, planeDistance, receiver);
        float sum = 0.0;
        for (int x = -1; x <= 1; x++)
            for (int y = -1; y <= 1; y++) sum += localShadowTap(rays, vec2(x, y) * texel);
        return mix(1.0, sum / 9.0, strength);
    }

    // The two half-axes of the light as the receiver sees them.
    vec3 axisX, axisY;
    float sizeX, sizeY;
    if (sphere) {
        axisX = anyPerpendicular(ray);
        axisY = cross(ray, axisX);
        sizeX = sizeY = shadow.sourceX.x;
    } else {
        axisX = shadow.sourceX.xyz - ray * dot(shadow.sourceX.xyz, ray);
        axisY = shadow.sourceY.xyz - ray * dot(shadow.sourceY.xyz, ray);
        sizeX = length(axisX);
        sizeY = length(axisY);
        axisX = sizeX > 1e-5 ? axisX / sizeX : anyPerpendicular(ray);
        axisY = sizeY > 1e-5 ? axisY / sizeY : cross(ray, axisX);
    }

    ShadowRays rays = shadowRays(shadow, ray, axisX, axisY, normal, planeDistance, receiver);
    // An occluder at distance d blurs by size * (1/d - 1/receiver) around the ray.
    float search = min(SHADOW_SEARCH / receiver, SHADOW_MAX_WIDTH * shadow.filterSize.w / max(sizeX, sizeY));
    int searchCount = int(frame.softShadows.x);
    int filterCount = int(frame.softShadows.y);
    // Interleaved gradient noise turns the disk at every pixel, which trades bands for fine grain.
    float rotation = 6.28318531 * fract(52.9829189 * fract(dot(floor(gl_FragCoord.xy), vec2(0.06711056, 0.00583715))));
    vec2 searchSize = max(vec2(sizeX, sizeY) * search, vec2(texel));
    float inverseDistance = 0.0;
    float blockers = 0.0;
    for (int i = 0; i < searchCount; i++) {
        // Denser towards the centre: a small occluder on the line to the light must not be missed.
        vec2 offset = shadowDisk(i, searchCount, rotation) * sqrt((float(i) + 0.5) / float(searchCount)) * searchSize;
        float axis;
        vec3 uv = localShadowUv(rays, offset, axis);
        float occluder = shadow.projection.w / ((textureLod(localShadowDepth, uv, 0.0).r - shadow.projection.z) * axis);
        if (occluder < receiverLength(rays, offset)) {
            inverseDistance += 1.0 / occluder;
            blockers += 1.0;
        }
    }
    if (blockers == 0.0) return 1.0;
    // The filter is never wider than the search, so a search that found only occluders is in full shadow.
    if (blockers == float(searchCount)) return 1.0 - strength;

    float width = clamp(inverseDistance / blockers - 1.0 / receiver, 0.0, search);
    vec2 filterSize = max(vec2(sizeX, sizeY) * width, vec2(1.5 * texel));
    float sum = 0.0;
    for (int i = 0; i < filterCount; i++) {
        vec2 offset = shadowDisk(i, filterCount, rotation) * filterSize;
        sum += localShadowTap(rays, offset);
    }
    return mix(1.0, sum / float(filterCount), strength);
}

#ifdef WEATHER_DEPTH
// A value in [0, 1) per integer cell. Adjacent cells must agree on their shared corners, so the hash works on the
// integer coordinates: a float hash can disagree between the two evaluations and cut the noise along cell edges.
float weatherNoiseHash(ivec2 cell) {
    return float(weatherHash(uint(cell.x) ^ weatherHash(uint(cell.y))) >> 8) * (1.0 / 16777216.0);
}

float weatherNoise(vec2 p) {
    ivec2 cell = ivec2(floor(p));
    vec2 f = fract(p);
    f = f * f * (3.0 - 2.0 * f);
    return mix(mix(weatherNoiseHash(cell), weatherNoiseHash(cell + ivec2(1, 0)), f.x),
        mix(weatherNoiseHash(cell + ivec2(0, 1)), weatherNoiseHash(cell + 1), f.x), f.y);
}

void weatherSurface(vec3 position, vec3 geometricNormal, inout vec3 N, inout vec3 albedo,
        inout float metallic, inout float roughness) {
    float standing;
    vec4 weather = weatherAt(position, standing);
    if (weather.z <= 0.0 && weather.w <= 0.0) return;
    float exposed = weatherSkyExposure(position, geometricNormal);
    if (exposed <= 0.0) return;
    vec2 p = position.xz;
    float grain = weatherNoise(p * 1.43) * 0.74 + weatherNoise(p * 5.2) * 0.26;
    float wet = weather.z * exposed * smoothstep(-0.15, 0.58, geometricNormal.y);
    float puddle = wet * smoothstep(0.982, 0.999, geometricNormal.y) * smoothstep(0.52, 0.73, grain) * standing;
    albedo *= 1.0 - 0.36 * wet - 0.24 * puddle;
    roughness = mix(roughness, max(0.09, roughness * 0.42), wet);
    roughness = mix(roughness, 0.055, puddle);
    if (puddle > 0.0 && weather.x > 0.0) {
        ivec2 tile = ivec2(floor(p * 2.5));
        float seed = weatherNoiseHash(tile);
        vec2 local = fract(p * 2.5) - 0.5 - vec2(seed - 0.5, weatherNoiseHash(tile + 2) - 0.5) * 0.36;
        float radius = length(local);
        float age = fract(frame.cloudWind.z * (0.8 + seed) + seed * 13.0);
        float ring = sin((radius - age * 0.57) * 44.0) * (1.0 - smoothstep(0.0, 0.16, abs(radius - age * 0.57)));
        float ripple = ring * (1.0 - age) * (1.0 - smoothstep(0.25, 0.5, length(fract(p * 2.5) - 0.5)));
        N = normalize(mix(N, geometricNormal, puddle * 0.8) +
            vec3(local.x, 0, local.y) / max(radius, 0.01) * (0.09 * ripple * puddle * weather.x));
    }

    float snow = weather.w * exposed * smoothstep(0.48, 0.87, geometricNormal.y)
        * smoothstep(0.10, 0.67, grain + weather.w * 0.24);
    albedo = mix(albedo, vec3(0.78, 0.86, 0.95), snow);
    metallic = mix(metallic, 0.0, snow);
    roughness = mix(roughness, 0.82, snow);
    N = normalize(mix(N, geometricNormal, snow * 0.75));
}

#endif

const float PI = 3.14159265359;

// A horizontal strip stores one RGB multiplier per band. Fetch level zero so filtering cannot soften the steps.
#ifdef MESH_TOON
layout(set = 1, binding = 15) uniform sampler2D toonRamp;
#endif
vec3 toonDiffuse(float cosine, float bands) {
    float x = clamp(cosine, 0.0, 1.0);
#ifdef MESH_TOON
    if (bands == 0.0) {
        int width = textureSize(toonRamp, 0).x;
        return texelFetch(toonRamp, ivec2(min(int(x * float(width)), width - 1), 0), 0).rgb;
    }
#endif
    return vec3(min(floor(x * bands), bands - 1.0) / (bands - 1.0));
}

vec3 shadeToon(vec3 albedo, float metallic, float roughness, vec3 N, vec3 V, vec3 L, vec3 radiance, vec4 toon) {
    float cosine = dot(N, L);
    if (cosine <= 0.0) return vec3(0.0);
    vec3 halfVector = V + L;
    halfVector *= inversesqrt(max(dot(halfVector, halfVector), 1e-8));
    float highlight = step(mix(0.995, 0.70, roughness), dot(N, halfVector));
    vec3 specular = mix(vec3(1.0), albedo, metallic) * highlight * toon.z;
    return (albedo * toonDiffuse(cosine, toon.x) / PI + specular) * radiance;
}

vec4 packScreenSurface(float roughness, vec3 normal) {
    return vec4(roughness, normalize(normal) * 0.5 + 0.5);
}

vec3 fresnel(vec3 F0, float cosTheta) {
    return F0 + (1.0 - F0) * pow(1.0 - cosTheta, 5.0);
}

// Cook-Torrance BRDF with GGX distribution, Smith-Schlick geometry and Schlick Fresnel.
vec3 shade(vec3 albedo, float metallic, float roughness, vec3 N, vec3 V, vec3 L, vec3 radiance, out vec3 diffuseLight) {
    diffuseLight = vec3(0.0);
    float NdotL = max(dot(N, L), 0.0);
    if (NdotL <= 0.0) return vec3(0.0);

    vec3 H = normalize(V + L);
    float NdotV = max(dot(N, V), 1e-4);
    float NdotH = max(dot(N, H), 0.0);

    float a = roughness * roughness;
    float a2 = a * a;
    float denom = NdotH * NdotH * (a2 - 1.0) + 1.0;
    float D = a2 / (PI * denom * denom);

    float k = (roughness + 1.0) * (roughness + 1.0) / 8.0;
    float G = (NdotV / (NdotV * (1.0 - k) + k)) * (NdotL / (NdotL * (1.0 - k) + k));

    vec3 F = fresnel(mix(vec3(0.04), albedo, metallic), max(dot(H, V), 0.0));

    vec3 specular = D * G * F / (4.0 * NdotV * NdotL + 1e-4);
    vec3 diffuse = (1.0 - F) * (1.0 - metallic) * albedo / PI;
    diffuseLight = diffuse * radiance * NdotL;
    return (diffuse + specular) * radiance * NdotL;
}

// Image-based lighting maps, generated by IblMaps (set 0, after the shadow map).
layout(set = 0, binding = 7) uniform samplerCube prefilteredMap; // GGX-filtered radiance, roughness per mip
layout(set = 0, binding = 8) uniform samplerCube irradianceMap;  // Cosine-weighted radiance / pi
layout(set = 0, binding = 9) uniform sampler2D brdfLut;          // Split-sum scale (x) and bias (y)
#include "reflection_probes.glsl"
#include "caustics.glsl"

// The reflection probes at a position over the sky.
vec3 reflectedSurroundings(vec3 position, vec3 direction, float roughness) {
    float maxMip = float(textureQueryLevels(prefilteredMap) - 1);
    return reflectedEnvironment(position, direction, roughness, textureLod(prefilteredMap, direction, roughness * maxMip).rgb);
}

layout(set = 0, binding = 20) uniform sampler2D screenAo;
layout(set = 0, binding = 21) uniform sampler2D screenReflection;
layout(constant_id = 0) const int surfacePass = 0; // 0: opaque, 1: prepass, 2: transparent

// The debug views of a surface (DebugView.cs). debugView is a specialization constant: the pipelines of the lit picture
// leave it at 0, so the compiler removes everything here, and Renderer.DebugViews.cs builds variants for the other values.
layout(constant_id = 1) const int debugView = 0;

const int DEBUG_UNLIT = 1;
const int DEBUG_WIREFRAME = 2;
const int DEBUG_LIT_WIREFRAME = 3;
const int DEBUG_NORMALS = 4;
const int DEBUG_ROUGHNESS = 5;
const int DEBUG_METALLIC = 6;
const int DEBUG_AMBIENT_OCCLUSION = 7;
const int DEBUG_DEPTH = 8;
const int DEBUG_LIGHTING_ONLY = 10;
const int DEBUG_SHADOW_CASCADES = 11;
const int DEBUG_OVERDRAW = 12;
const int DEBUG_MIP_LEVEL = 13;
const int DEBUG_TEXEL_DENSITY = 14;
const int DEBUG_LIGHTMAP_DENSITY = 15;
const int DEBUG_LIGHT_COMPLEXITY = 16;
const int DEBUG_GROUND_MARKS = 17;
const int DEBUG_MESH_LOD = 18;
const int DEBUG_TEXTURE_STREAMING = 19;

// What applySurfaceAtmosphere returns in place of the lit colour, linear.
vec3 debugPicture = vec3(0.0);
// Set by debugTexture; negative where the surface has no texture.
float debugMip = -1.0;
float debugTexels = -1.0;
// Set by the shaders of meshes; negative for what has no levels of detail.
int debugLod = -1;
// Set by the shaders of meshes: the mip level that the base texture starts at in memory; negative for one that does not stream.
int debugStreamed = -1;

// Unpacks what object.features (common.glsl) holds for the debug views.
void debugObject(uint features) {
    debugLod = int(bitfieldExtract(features, 16, 8)) - 1;
    debugStreamed = int(bitfieldExtract(features, 24, 8)) - 1;
}

// The values are written for an sRGB target, so a value of 0.5 reads 128 in a screenshot.
vec3 debugDisplay(vec3 value) {
    value = clamp(value, 0.0, 1.0);
    return mix(value / 12.92, pow((value + 0.055) / 1.055, vec3(2.4)), greaterThan(value, vec3(0.04045)));
}

// Blue, cyan, green, yellow, red from 0 to 1.
vec3 debugRamp(float t) {
    t = clamp(t, 0.0, 1.0) * 4.0;
    vec3 color = mix(vec3(0.10, 0.18, 0.75), vec3(0.05, 0.70, 0.90), clamp(t, 0.0, 1.0));
    color = mix(color, vec3(0.15, 0.75, 0.25), clamp(t - 1.0, 0.0, 1.0));
    color = mix(color, vec3(0.98, 0.82, 0.12), clamp(t - 2.0, 0.0, 1.0));
    return mix(color, vec3(0.90, 0.12, 0.10), clamp(t - 3.0, 0.0, 1.0));
}

float debugDensity(vec2 dx, vec2 dy, vec2 size, vec3 position) {
    float world = length(cross(dFdx(position), dFdy(position)));
    return sqrt(abs(dx.x * dy.y - dx.y * dy.x) * size.x * size.y / max(world, 1e-12));
}

// Records the mip and the texels per metre of the base texture. dx and dy are the derivatives of its coordinate.
void debugTextureSize(vec2 size, int levels, vec2 dx, vec2 dy, vec3 position) {
    if (debugView != DEBUG_MIP_LEVEL && debugView != DEBUG_TEXEL_DENSITY && debugView != DEBUG_TEXTURE_STREAMING) return;
    if (max(size.x, size.y) <= 1.0) return; // The white texel of a material without a texture.
    int missing = max(debugStreamed, 0);
    size *= float(1 << missing); // Of the whole texture.
    levels += missing;
    float x = length(dx * size), y = length(dy * size);
    // Anisotropic filtering picks the mip of the shorter axis, up to 16 samples along the longer one.
    float footprint = max(min(x, y), max(x, y) / 16.0);
    debugMip = clamp(log2(max(footprint, 1e-6)), 0.0, float(levels - 1));
    debugTexels = debugDensity(dx, dy, size, position);
}

void debugTexture(sampler2D map, vec2 dx, vec2 dy, vec3 position) {
    debugTextureSize(vec2(textureSize(map, 0)), textureQueryLevels(map), dx, dy, position);
}

layout(set = 0, binding = 23) uniform sampler2D rayShadowVisibility;
layout(set = 0, binding = 24) uniform sampler2D rayPrepassDepth;

bool matchesRayPrepass(vec3 position) {
#ifdef SCREEN_PREPASS
    return false;
#else
    if (surfacePass != 0 && surfacePass != 3) return false;
    ivec2 pixel = ivec2(gl_FragCoord.xy);
    float depth = texelFetch(rayPrepassDepth, pixel, 0).r;
    vec4 projected = frame.viewProjection * vec4(position, 1.0);
    return depth < 1.0 && abs(depth - projected.z / projected.w) < max(0.00015, 0.001 / projected.w);
#endif
}

float surfaceSunVisibility(vec3 position, vec3 normal, float viewDepth, bool rayShadows) {
#ifndef SCREEN_PREPASS
    // Traced shadows see every object, so a sun that leaves some out reads its shadow map.
    if (rayShadows && frame.lightMasks.w == 0xffffffffu) {
        float visibility = texelFetch(rayShadowVisibility, ivec2(gl_FragCoord.xy), 0).r;
        return cloudShadow(position) * mix(visibility, 1.0, smoothstep(0.85 * frame.cascadeSplits.w, frame.cascadeSplits.w, viewDepth));
    }
#endif
    return sunVisibility(position, normal, viewDepth);
}

int rayShadowChannel(uint index) {
    for (int i = 0; i < int(frame.rayShadowLights.w); i++)
        if (float(index) == frame.rayShadowLights[i]) return i + 1;
    return 0;
}

float localSurfaceVisibility(uint index, Light light, vec3 position, vec3 normal, vec3 toLight, bool rayShadows) {
#ifndef SCREEN_PREPASS
    int channel = rayShadowChannel(index);
    if (rayShadows && channel != 0) {
        float visibility = texelFetch(rayShadowVisibility, ivec2(gl_FragCoord.xy), 0)[channel];
        if (light.axisB.w > 0.0) {
            float distance = frame.localShadows[int(light.axisB.w) - 1].sourceX.w;
            float eyeDistance = length(position - frame.cameraPosition.xyz);
            return mix(visibility, 1.0, smoothstep(0.8 * distance, distance, eyeDistance));
        }
        return visibility;
    }
#endif
    return localShadowVisibility(light, position, normal, toLight);
}

layout(set = 0, binding = 28) uniform sampler2D rayReflection;
vec3 blendRayReflection(vec3 position, float roughness, vec3 fallback) {
#ifndef SCREEN_PREPASS
    if (frame.rayEffects.z > roughness && matchesRayPrepass(position)) {
        vec4 rt = texelFetch(rayReflection, ivec2(gl_FragCoord.xy), 0);
        return rt.rgb + fallback * (1.0 - rt.a);
    }
#endif
    return fallback;
}

layout(set = 0, binding = 25) uniform sampler2D probeIrradiance;
layout(set = 0, binding = 26) uniform sampler2D probeDistance;
layout(set = 0, binding = 27) uniform sampler2D probeState;

vec2 probeOctahedral(vec3 direction) {
    vec3 n = direction / (abs(direction.x) + abs(direction.y) + abs(direction.z));
    if (n.z < 0.0) n.xy = (1.0 - abs(n.yx)) * mix(vec2(-1), vec2(1), greaterThanEqual(n.xy, vec2(0)));
    return n.xy * 0.5 + 0.5;
}

vec3 diffuseEnvironment(vec3 position, vec3 N) {
    vec3 ambient = texture(irradianceMap, N).rgb;
#ifndef SCREEN_PREPASS
    if (frame.rayEffects.y > 0.0) {
        float spacing = frame.probeOriginSpacing.w;
        vec3 origin = frame.probeOriginSpacing.xyz;
        ivec3 count = ivec3(frame.probeCountsDistance.xyz);
        float maximumDistance = frame.probeCountsDistance.w;
        vec3 biased = position + N * (0.12 * spacing);
        vec3 coordinates = (biased - origin) / spacing;
        vec3 bounded = clamp(coordinates, vec3(0), vec3(count - 1));
        float edge = 1.0 - smoothstep(0.35, 1.0, length(coordinates - bounded));
        if (edge <= 0.0) return ambient;
        ivec3 cell = min(ivec3(bounded), count - 2);
        vec3 fraction = bounded - vec3(cell);
        vec2 atlasSize = vec2(textureSize(probeIrradiance, 0));
        vec2 normalOct = clamp(probeOctahedral(N) * 8.0, 0.5, 7.5);
        vec3 sum = vec3(0.0);
        float total = 0.0;
        for (int i = 0; i < 8; i++) {
            ivec3 corner = ivec3(i & 1, (i >> 1) & 1, i >> 2);
            ivec3 probe = cell + corner;
            ivec2 tile = ivec2(probe.x, probe.y + count.y * probe.z);
            vec4 state = texelFetch(probeState, tile, 0);
            if (state.w <= 0.0) continue;
            vec3 towardPoint = biased - (origin + (vec3(probe) + state.xyz) * spacing);
            float distance = length(towardPoint);
            vec3 direction = distance > 1e-4 ? towardPoint / distance : -N;
            vec2 tileCorner = vec2(tile * 8);
            vec2 distanceOct = clamp(probeOctahedral(direction) * 8.0, 0.5, 7.5);
            vec2 moments = textureLod(probeDistance, (tileCorner + distanceOct) / atlasSize, 0).rg;
            float variance = max(0.00002, moments.y - moments.x * moments.x);
            float excess = max(0.0, distance / maximumDistance - moments.x);
            float chebyshev = variance / (variance + excess * excess);
            float facing = 0.5 - 0.5 * dot(direction, N);
            float weight = chebyshev * chebyshev * chebyshev * (0.05 + facing * facing);
            vec3 tri = mix(1.0 - fraction, fraction, vec3(corner));
            weight *= tri.x * tri.y * tri.z;
            sum += weight * textureLod(probeIrradiance, (tileCorner + normalOct) / atlasSize, 0).rgb;
            total += weight;
        }
        return mix(ambient, sum / max(total, 0.012), edge);
    }
#endif
    return ambient;
}

#ifdef MESH_LIGHTMAP
layout(location = 6) in vec2 lightmapUv;
layout(set = 1, binding = 17) uniform sampler2D bakedLightmap;
#endif

bool hasBakedDiffuse() {
#ifdef MESH_LIGHTMAP
    return lightmapUv.x > 0.0;
#else
    return false;
#endif
}

vec3 bakedDiffuse(vec3 albedo, float metallic) {
#ifdef MESH_LIGHTMAP
    return textureLod(bakedLightmap, lightmapUv, 0.0).rgb * albedo * (1.0 - metallic);
#else
    return vec3(0.0);
#endif
}

// Split-sum image-based lighting from the sky and clouds.
vec3 environment(vec3 position, vec3 albedo, float metallic, float roughness, vec3 N, vec3 V, out vec3 diffuseLight) {
    float NdotV = max(dot(N, V), 1e-4);
    vec3 F0 = mix(vec3(0.04), albedo, metallic);
    vec3 F = F0 + (max(vec3(1.0 - roughness), F0) - F0) * pow(1.0 - NdotV, 5.0);

    vec3 diffuse = hasBakedDiffuse() ? vec3(0.0) : (1.0 - F) * (1.0 - metallic) * albedo * diffuseEnvironment(position, N);

    vec3 prefiltered = reflectedSurroundings(position, reflect(-V, N), roughness);
    vec2 brdf = texture(brdfLut, vec2(NdotV, roughness)).rg;
    vec2 uv = gl_FragCoord.xy / frame.lightView.xy;
    bool opaque = surfacePass == 0 || surfacePass == 3;
    float ao = opaque && frame.screenSpace.x > 0.0 ? mix(1.0, texture(screenAo, uv).r, frame.screenSpace.x) : 1.0;
    vec3 bounced = max(vec3(ao), ((2.0404 * albedo - 0.3324) * ao + (-4.7951 * albedo + 0.6417)) * ao * ao + (2.7552 * albedo + 0.6903) * ao);
    float specularOcclusion = clamp(pow(NdotV + ao, exp2(-16.0 * roughness - 1.0)) - 1.0 + ao, 0.0, 1.0);
    vec4 ssr = opaque && frame.screenSpace.y > 0.0 && roughness < frame.screenSpace.z ? texture(screenReflection, uv) : vec4(0.0);
    diffuseLight = diffuse * min(bounced, 1.0);
    vec3 reflected = blendRayReflection(position, roughness, prefiltered * (1.0 - ssr.a) + ssr.rgb);
    return diffuseLight + reflected * (F * brdf.x + brdf.y) * specularOcclusion;
}

// Rectangular area lights shaded with linearly transformed cosines (Heitz, Dupuy, Hill, Neubelt 2016).
// A GGX lobe is approximated by a cosine distribution warped by a 3x3 matrix; integrating a polygon against a cosine
// has a closed form, so the rectangle is warped by the inverse matrix and integrated analytically.
// The tables are fitted offline by src/LtcBake; Ltc.cs holds the CPU reference this mirrors.

layout(set = 0, binding = 12) uniform sampler2DArray ltcTable; // layer 0: inverse matrix (a, b, c, d); layer 1: (albedo, fresnel)

const float LTC_SIZE = 64.0;

// Table coordinates: x is sqrt(1 - cos(view angle)), y is roughness.
vec2 ltcCoords(float roughness, float NdotV) {
    vec2 uv = vec2(sqrt(1.0 - clamp(NdotV, 0.0, 1.0)), clamp(roughness, 0.0, 1.0));
    return uv * ((LTC_SIZE - 1.0) / LTC_SIZE) + 0.5 / LTC_SIZE;
}

// Integral of the cosine around z over the great-circle arc between two unit vectors, up to the 1/(2 pi) factor.
float ltcEdge(vec3 v1, vec3 v2) {
    float x = clamp(dot(v1, v2), -1.0, 1.0);
    float s = sqrt(1.0 - x * x);
    float factor = s < 1e-4 ? 1.0 : acos(x) / s;
    return cross(v1, v2).z * factor;
}

// Vector form of ltcEdge: its z is the scalar edge term, and the sum over a polygon points at its centre of mass.
vec3 ltcEdgeVector(vec3 v1, vec3 v2) {
    float x = clamp(dot(v1, v2), -1.0, 1.0);
    float s = sqrt(1.0 - x * x);
    float factor = s < 1e-4 ? 1.0 : acos(x) / s;
    return cross(v1, v2) * factor;
}

// Fraction of a cosine lobe around +z that the quad covers: 1 for the whole upper hemisphere.
// The quad is in lobe space (already multiplied by the lobe's inverse matrix), counter-clockwise seen from its front.
// Corners above the horizon plane z = 0 are kept (Sutherland-Hodgman clip), so the result is the lit part only.
// meanDirection is the unit direction towards the clipped quad's centre of mass, zero when nothing is covered.
float ltcIntegrate(vec3 quad[4], bool twoSided, out vec3 meanDirection) {
    vec3 clipped[5];
    int count = 0;
    for (int i = 0; i < 4; i++) {
        vec3 a = quad[i];
        vec3 b = quad[(i + 1) & 3];
        if (a.z >= 0.0) clipped[count++] = a;
        if ((a.z >= 0.0) != (b.z >= 0.0)) clipped[count++] = mix(a, b, a.z / (a.z - b.z));
    }
    meanDirection = vec3(0.0);
    if (count < 3) return 0.0;

    vec3 sum = vec3(0.0);
    for (int i = 0; i < count; i++) {
        vec3 a = normalize(clipped[i]);
        vec3 b = normalize(clipped[i + 1 == count ? 0 : i + 1]);
        sum += ltcEdgeVector(a, b);
    }
    // The edge sum is positive for corners that wind clockwise seen from the shading point, i.e. a back face.
    sum = -sum / (2.0 * PI);
    float form = twoSided ? abs(sum.z) : max(sum.z, 0.0);
    float len = length(sum);
    if (len > 1e-6) meanDirection = (twoSided && sum.z < 0.0 ? -sum : sum) / len;
    return form;
}

// Colour of the light's image as a lobe sees it (the "texture-filtered polygon"): read where the lobe's mean direction meets
// the rectangle, at a mip that grows with the distance to the rectangle's plane relative to its size, so far or wide
// lobes see a blurrier picture. quad is the rectangle in lobe space: bottom-left, bottom-right, top-right, top-left.
vec3 ltcImage(float layer, vec3 quad[4], vec3 meanDirection) {
    vec3 v1 = quad[1] - quad[0];
    vec3 v2 = quad[3] - quad[0];
    vec3 normal = cross(v1, v2);
    float area = length(normal);
    float planeDistance = dot(normal, quad[0]);
    float denominator = dot(normal, meanDirection);
    float size = float(textureSize(lightImages, 0).x);
    if (area < 1e-8 || abs(denominator) < 1e-8) return textureLod(lightImages, vec3(0.5, 0.5, layer), log2(size)).rgb;

    vec3 hit = meanDirection * (planeDistance / denominator) - quad[0];
    float a = dot(v1, v1), b = dot(v1, v2), c = dot(v2, v2);
    float e = dot(hit, v1), f = dot(hit, v2);
    float det = a * c - b * b;
    vec2 st = vec2(e * c - f * b, f * a - e * b) / det;
    float lod = log2(max(size * abs(planeDistance) / (area * sqrt(area)), 1.0));
    return textureLod(lightImages, vec3(clamp(st.x, 0.0, 1.0), clamp(1.0 - st.y, 0.0, 1.0), layer), lod).rgb;
}

// Reflected radiance from one rectangular light at world position P, as a multiple of the light's own radiance.
vec3 rectLight(Light light, vec3 P, vec3 N, vec3 V, vec3 albedo, float metallic, float roughness, vec4 toon, out vec3 diffuseLight) {
    diffuseLight = vec3(0.0);
    vec3 center = light.positionRange.xyz;
    vec3 right = light.axisA.xyz;
    vec3 up = light.axisB.xyz;
    bool twoSided = light.extra.w > 0.5;

    // Fall to zero at the range, measured from the rectangle's nearest point.
    vec3 offset = P - center;
    vec2 inPlane = clamp(vec2(dot(offset, right) / dot(right, right), dot(offset, up) / dot(up, up)), -1.0, 1.0);
    float gap = length(offset - right * inPlane.x - up * inPlane.y);
    float ratio = gap / light.positionRange.w;
    float window = clamp(1.0 - ratio * ratio * ratio * ratio, 0.0, 1.0);
    if (window <= 0.0) return vec3(0.0);
    window *= window;

    float NdotV = clamp(dot(N, V), 1e-4, 1.0);
    vec2 uv = ltcCoords(roughness, NdotV);
    vec4 table = textureLod(ltcTable, vec3(uv, 0.0), 0.0);
    vec2 magnitude = textureLod(ltcTable, vec3(uv, 1.0), 0.0).xy;
    mat3 lobeMatrix = mat3(vec3(table.x, 0.0, table.z), vec3(0.0, 1.0, 0.0), vec3(table.y, 0.0, table.w));

    // Frame with the view direction in the xz plane, as the table was fitted.
    vec3 T1 = V - N * dot(V, N);
    T1 = dot(T1, T1) > 1e-8 ? normalize(T1) : normalize(cross(N, abs(N.x) < 0.9 ? vec3(1.0, 0.0, 0.0) : vec3(0.0, 1.0, 0.0)));
    mat3 toLocal = transpose(mat3(T1, cross(N, T1), N));

    vec3 corner[4];
    corner[0] = center - right - up - P;
    corner[1] = center + right - up - P;
    corner[2] = center + right + up - P;
    corner[3] = center - right + up - P;

    vec3 local[4];
    vec3 lobe[4];
    mat3 toLobe = lobeMatrix * toLocal;
    for (int i = 0; i < 4; i++) {
        local[i] = toLocal * corner[i];
        lobe[i] = toLobe * corner[i];
    }

    vec3 specularDirection;
    vec3 diffuseDirection;
    float specularForm = ltcIntegrate(lobe, twoSided, specularDirection);
    float diffuseForm = ltcIntegrate(local, twoSided, diffuseDirection);

    vec3 specularTint = vec3(1.0);
    vec3 diffuseTint = vec3(1.0);
    if (light.extra.y >= 0.0) {
        if (specularForm > 0.0) specularTint = ltcImage(light.extra.y, lobe, specularDirection);
        if (diffuseForm > 0.0) diffuseTint = ltcImage(light.extra.y, local, diffuseDirection);
    }

    if (toon.x >= 0.0) {
        // Keep the LTC footprint and image tint, including lights straddling the horizon.
        vec3 toCenter = center - P;
        float cosine = dot(N, toCenter) * inversesqrt(max(dot(toCenter, toCenter), 1e-8));
        vec3 diffuse = albedo * mix(vec3(0.45), vec3(1.35), toonDiffuse(cosine, toon.x)) * diffuseForm * diffuseTint;
        vec3 highlight = mix(vec3(1.0), albedo, metallic) * step(0.15, specularForm) * toon.z * specularTint;
        return light.colorOffset.rgb * window * (diffuse + highlight);
    }

    vec3 F0 = mix(vec3(0.04), albedo, metallic);
    vec3 specular = (F0 * magnitude.x + (1.0 - F0) * magnitude.y) * specularForm * specularTint;
    vec3 F = F0 + (1.0 - F0) * pow(1.0 - NdotV, 5.0);
    vec3 diffuse = (1.0 - F) * (1.0 - metallic) * albedo * diffuseForm * diffuseTint;
    diffuseLight = light.colorOffset.rgb * window * diffuse;
    return light.colorOffset.rgb * window * (specular + diffuse);
}

uint projectorReceiver() {
#ifdef VULTURED_TOON_CONSTANTS
    return object.receiverMask;
#elif defined(MATERIAL_LAYERS)
    return object.layeredReceiverMask;
#else
    return floatBitsToUint(frame.projectorView.y);
#endif
}

// Diffuse light, before the albedo, that water below the point mirrors up from the sun.
vec3 mirroredCaustics(vec3 worldPosition, vec3 N, vec3 sun, float viewDepth) {
    vec3 mirror;
    float light = causticReflection(worldPosition, N, sun, mirror);
    if (light <= 0.0) return vec3(0.0);
    return sunLight() * (light * sunVisibility(mirror, vec3(0.0, 1.0, 0.0), viewDepth) / 3.14159265);
}

// The shadowed sun plus the clustered point, spot and rectangular lights at a surface point. N shades the surface;
// shadowNormal (the geometric normal) offsets the shadow lookup.
vec3 directLighting(vec3 worldPosition, vec3 N, vec3 shadowNormal, vec3 V, vec3 albedo, float metallic, float roughness, vec4 toon, out vec3 diffuseLight) {
    // Derivatives need uniform control flow, so they come before the loop; cookies use them to pick a mip.
    vec3 dPdx = dFdx(worldPosition);
    vec3 dPdy = dFdy(worldPosition);

    float viewDepth = surfaceViewDepth(worldPosition, (frame.viewProjection * vec4(worldPosition, 1.0)).w);
    bool stylized = toon.x >= 0.0;
    vec3 diffuse;
    bool rayShadows = frame.rayEffects.x > 0.0 && matchesRayPrepass(worldPosition);
    float visibility = surfaceSunVisibility(worldPosition, shadowNormal, viewDepth, rayShadows) * RELIEF_SUN_VISIBILITY;
    vec3 sun = normalize(-frame.sunDirection.xyz);
    diffuseLight = vec3(0.0);
    vec3 sunlight = sunLight() * causticSunlight(worldPosition, sun);
    vec3 color;
    if (stylized) {
        color = shadeToon(albedo, metallic, roughness, N, V, sun, sunlight, toon) * step(toon.y, visibility);
    } else {
        color = shade(albedo, metallic, roughness, N, V, sun, sunlight, diffuse) * visibility;
        diffuseLight = diffuse * visibility;
    }
    color += mirroredCaustics(worldPosition, N, sun, viewDepth) * albedo * (1.0 - metallic);

    // Only the lights of this fragment's cluster.
    uint channels = lightReceiver();
    uvec2 cluster = lightCluster(gl_FragCoord.xy / frame.lightView.xy, viewDepth);
    for (uint i = 0u; i < cluster.y; i++) {
        uint index = clusterIndices[cluster.x + i];
        Light light = lights[index];
        if ((light.masks.x & channels) == 0u) continue;
        if (light.extra.x > 0.5) {
            vec3 reflected = rectLight(light, worldPosition, N, V, albedo, metallic, roughness, toon, diffuse);
            if (all(lessThanEqual(reflected, vec3(0.0)))) continue;
            float visibilityLocal = localSurfaceVisibility(index, light, worldPosition, shadowNormal,
                normalize(light.positionRange.xyz - worldPosition), rayShadows);
            color += reflected * visibilityLocal;
            diffuseLight += diffuse * visibilityLocal;
            continue;
        }
        vec3 L;
        float attenuation = lightAttenuation(light, worldPosition, L);
        if (attenuation <= 0.0) continue;
        vec3 radiance = light.colorOffset.rgb * attenuation * lightCookie(light, worldPosition, dPdx, dPdy)
            * localSurfaceVisibility(index, light, worldPosition, shadowNormal, L, rayShadows);
        if (stylized) {
            color += shadeToon(albedo, metallic, roughness, N, V, L, radiance, toon);
        } else {
            color += shade(albedo, metallic, roughness, N, V, L, radiance, diffuse);
            diffuseLight += diffuse;
        }
    }
    uint receiver = projectorReceiver();
    for (int i = 0; i < int(frame.projectorView.x); i++) {
        if ((receiver & frame.projectors[i].receiveMask) == 0u) continue;
        vec3 L, radiance;
        if (!projectorLight(i, worldPosition, dPdx, dPdy, L, radiance)) continue;
        if (stylized) color += shadeToon(albedo, metallic, roughness, N, V, L, radiance, toon);
        else {
            color += shade(albedo, metallic, roughness, N, V, L, radiance, diffuse);
            diffuseLight += diffuse;
        }
    }
    return color;
}

#ifdef VULTURED_WATER_LIGHTING
float waterSpecular(vec3 n, vec3 v, vec3 l, float roughness) {
    float nv = max(dot(n, v), 0.0);
    float nl = max(dot(n, l), 0.0);
    if (nv == 0.0 || nl == 0.0) return 0.0;
    vec3 h = normalize(v + l);
    float nh = max(dot(n, h), 0.0);
    float a2 = pow(roughness, 4.0);
    float d = nh * nh * (a2 - 1.0) + 1.0;
    float distribution = a2 / (3.14159265 * d * d);
    float visibility = 0.5 / (nl * sqrt(nv * nv * (1.0 - a2) + a2)
                            + nv * sqrt(nl * nl * (1.0 - a2) + a2));
    float fresnel = 0.0204 + 0.9796 * pow(1.0 - clamp(dot(v, h), 0.0, 1.0), 5.0);
    return distribution * visibility * fresnel * nl;
}
vec3 waterPointHighlights(vec3 position, vec3 normal, vec3 view, float roughness, bool stylized) {
    vec3 dx = dFdx(position);
    vec3 dy = dFdy(position);
    float depth = surfaceViewDepth(position, (frame.viewProjection * vec4(position, 1.0)).w);
    uvec2 cluster = lightCluster(gl_FragCoord.xy / frame.lightView.xy, depth);
    vec3 color = vec3(0);
    for (uint i = 0u; i < cluster.y; i++) {
        Light light = lights[clusterIndices[cluster.x + i]];
        if (light.extra.x != 0.0 || light.directionScale.w != 0.0 || (light.masks.x & lightReceiver()) == 0u) continue;
        vec3 L;
        float attenuation = lightAttenuation(light, position, L);
        if (attenuation <= 0.0 || dot(normal, L) <= 0.0) continue;
        float highlight = stylized
            ? 0.35 * step(0.97, dot(normal, normalize(L + view)))
            : waterSpecular(normal, view, L, roughness);
        color += light.colorOffset.rgb * attenuation * lightCookie(light, position, dx, dy) * highlight
            * localShadowVisibility(light, position, normal, L);
    }
    return color;
}
#endif

layout(set = 0, binding = 17) uniform sampler3D aerialRadiance;
layout(set = 0, binding = 18) uniform sampler3D aerialTransmittance;

vec3 applyAerialPerspective(vec3 color, vec3 worldPosition) {
    if (frame.physicalSun.w <= 0.0) return color;
    float distanceKm = length(worldPosition - frame.cameraPosition.xyz) * 0.001;
    float slice = sqrt(clamp(distanceKm / frame.physicalSun.w, 0.0, 1.0));
    float slices = float(textureSize(aerialRadiance, 0).z);
    vec3 uvw = vec3(gl_FragCoord.xy / frame.lightView.xy, (0.5 + slice * (slices - 1.0)) / slices);
    return color * textureLod(aerialTransmittance, uvw, 0.0).rgb + textureLod(aerialRadiance, uvw, 0.0).rgb;
}

// Point, spot and area lights and projectors that reach a point, whether or not they are in shadow there.
int debugLightCount(vec3 position, float viewDepth) {
    int count = 0;
    uvec2 cluster = lightCluster(gl_FragCoord.xy / frame.lightView.xy, viewDepth);
    for (uint i = 0u; i < cluster.y; i++) {
        Light light = lights[clusterIndices[cluster.x + i]];
        if ((light.masks.x & lightReceiver()) == 0u) continue;
        vec3 L;
        if (light.extra.x > 0.5) {
            vec3 offset = position - light.positionRange.xyz;
            vec3 right = light.axisA.xyz, up = light.axisB.xyz;
            vec2 inPlane = clamp(vec2(dot(offset, right) / dot(right, right), dot(offset, up) / dot(up, up)), -1.0, 1.0);
            if (length(offset - right * inPlane.x - up * inPlane.y) < light.positionRange.w) count++;
        } else if (lightAttenuation(light, position, L) > 0.0) count++;
    }
    vec3 L, radiance;
    for (int i = 0; i < int(frame.projectorView.x); i++)
        if ((projectorReceiver() & frame.projectors[i].receiveMask) != 0u
            && projectorLight(i, position, vec3(0.0), vec3(0.0), L, radiance)) count++;
    return count;
}

vec3 debugSurface(vec3 position, vec3 N, vec3 shadowNormal, float metallic, float roughness, float occlusion, bool localLights) {
    const vec3 none = debugDisplay(vec3(0.3));
    if (debugView == DEBUG_WIREFRAME) return debugDisplay(vec3(0.80, 0.86, 0.92));
    if (debugView == DEBUG_LIT_WIREFRAME) return vec3(0.02, 0.55, 0.48) * frame.screenSpace.w; // Undoes the exposure.
    if (debugView == DEBUG_OVERDRAW) return vec3(0.10, 0.045, 0.018); // Blended additively.
    if (debugView == DEBUG_NORMALS) return debugDisplay(N * 0.5 + 0.5);
    if (debugView == DEBUG_ROUGHNESS) return debugDisplay(vec3(roughness));
    if (debugView == DEBUG_METALLIC) return debugDisplay(vec3(metallic));
    if (debugView == DEBUG_AMBIENT_OCCLUSION) {
        bool screen = (surfacePass == 0 || surfacePass == 3) && frame.screenSpace.x > 0.0;
        float ao = screen ? mix(1.0, texture(screenAo, gl_FragCoord.xy / frame.lightView.xy).r, frame.screenSpace.x) : 1.0;
        return debugDisplay(vec3(ao * occlusion));
    }
    if (debugView == DEBUG_MIP_LEVEL) return debugMip < 0.0 ? none : debugDisplay(debugRamp(max(debugMip, float(debugStreamed)) / 8.0));
    if (debugView == DEBUG_TEXTURE_STREAMING) {
        if (debugMip < 0.0 || debugStreamed < 0) return none;
        float blur = float(debugStreamed) - floor(debugMip); // Levels; a filtered pixel reads the one above its own too.
        return debugDisplay(debugRamp(blur > 0.0 ? 0.625 + blur / 8.0 : 0.5 + min(blur + 1.0, 0.0) / 8.0));
    }
    if (debugView == DEBUG_TEXEL_DENSITY) return debugTexels < 0.0 ? none : debugDisplay(debugRamp((log2(max(debugTexels, 1e-6)) - 4.0) / 8.0));
    if (debugView == DEBUG_MESH_LOD) return debugLod < 0 ? none : debugDisplay(debugRamp(float(debugLod) / 4.0));
    if (debugView == DEBUG_LIGHTMAP_DENSITY) {
#ifdef MESH_LIGHTMAP
        float texels = debugDensity(dFdx(lightmapUv), dFdy(lightmapUv), vec2(textureSize(bakedLightmap, 0)), position);
        if (hasBakedDiffuse()) return debugDisplay(debugRamp(log2(max(texels, 1.0)) / 7.0));
#endif
        return none;
    }

    if (debugView == DEBUG_GROUND_MARKS) { // Blue to red with the depth of a mark up to 15 cm, white on a raised rim.
        float light = 0.35 + 0.65 * max(N.y, 0.0);
        float height = takesGroundMarks ? textureGrad(groundMarkMap, position.xz * frame.groundMarks.x,
            dFdx(position.xz) * frame.groundMarks.x, dFdy(position.xz) * frame.groundMarks.x).r * groundMarkFade(position.xz) : 0.0;
        if (height < -0.001) return debugDisplay(debugRamp(-height / 0.15) * light);
        return debugDisplay(mix(vec3(0.16), vec3(1.0), clamp(height / 0.04, 0.0, 1.0)) * light);
    }

    float viewDepth = surfaceViewDepth(position, (frame.viewProjection * vec4(position, 1.0)).w);
    if (debugView == DEBUG_DEPTH) // Logarithmic from the near plane (black) to the far plane (white).
        return debugDisplay(vec3(log(max(viewDepth / frame.lightView.z, 1.0)) * frame.lightView.w / frame.lightGrid.z));
    if (debugView == DEBUG_LIGHT_COMPLEXITY) {
        int count = localLights ? debugLightCount(position, viewDepth) : 0;
        return count == 0 ? debugDisplay(vec3(0.08, 0.09, 0.12)) : debugDisplay(debugRamp(float(count - 1) / 7.0));
    }
    if (debugView == DEBUG_SHADOW_CASCADES) {
        float depth = dot(frame.shadowViewDepth.xyz, frame.shadowViewDepth.xyz) > 0.0
            ? dot(frame.shadowViewDepth, vec4(position, 1.0)) : viewDepth;
        if (depth >= frame.cascadeSplits.w) return none;
        const vec3 tints[4] = vec3[](vec3(0.95, 0.35, 0.30), vec3(0.35, 0.85, 0.40), vec3(0.35, 0.55, 1.00), vec3(0.95, 0.85, 0.30));
        return debugDisplay(tints[shadowCascade(depth)] * mix(0.35, 1.0, sunVisibility(position, shadowNormal, viewDepth)));
    }
    return none;
}

// Everything above for one surface point: sky light dimmed by occlusion, plus the direct lights.
vec3 lightSurface(vec3 worldPosition, vec3 N, vec3 shadowNormal, vec3 albedo, float metallic, float roughness,
                  float occlusion, vec4 toon) {
    if (debugView == DEBUG_UNLIT) return albedo;
    if (debugView == DEBUG_LIGHTING_ONLY) {
        albedo = vec3(0.5);
        metallic = 0.0;
    } else if (debugView != 0) {
        debugPicture = debugSurface(worldPosition, N, shadowNormal, metallic, roughness, occlusion, true);
        return debugPicture;
    }
    vec3 V = viewDirectionFrom(worldPosition);
    vec3 diffuse;
    vec3 ambient;
    if (toon.x >= 0.0) {
        float ao = surfacePass == 0 && frame.screenSpace.x > 0.0
            ? mix(1.0, texture(screenAo, gl_FragCoord.xy / frame.lightView.xy).r, frame.screenSpace.x) : 1.0;
        ambient = albedo * diffuseEnvironment(worldPosition, frame.rayEffects.y > 0.0 ? N : vec3(0.0, 1.0, 0.0)) * (ao * occlusion);
        float rim = smoothstep(0.68, 0.74, 1.0 - max(dot(N, V), 0.0));
        ambient += mix(vec3(1.0), albedo, 0.35) * (rim * toon.w);
    } else {
        ambient = environment(worldPosition, albedo, metallic, roughness, N, V, diffuse) * occlusion;
    }
    vec3 direct = directLighting(worldPosition, N, shadowNormal, V, albedo, metallic, roughness, toon, diffuse);
    vec3 color = hasBakedDiffuse() ? ambient + direct - diffuse + bakedDiffuse(albedo, metallic) : ambient + direct;
    debugPicture = color; // The lighting-only view leaves out what is added after this.
    return color;
}

vec3 lightSurface(vec3 P, vec3 N, vec3 shadowNormal, vec3 albedo, float metallic, float roughness, float occlusion) {
    return lightSurface(P, N, shadowNormal, albedo, metallic, roughness, occlusion, vec4(-1.0));
}

#ifdef VULTURED_GRASS_LIGHTING
vec3 lightGrassSurface(vec3 position, vec3 normal, vec3 albedo, float occlusion) {
    if (debugView == DEBUG_UNLIT) return albedo;
    if (debugView == DEBUG_LIGHTING_ONLY) albedo = vec3(0.5);
    else if (debugView != 0) {
        debugPicture = debugSurface(position, normal, vec3(0, 1, 0), 0.0, 0.8, occlusion, false);
        return debugPicture;
    }
    const vec3 up = vec3(0, 1, 0);
    float depth = surfaceViewDepth(position, (frame.viewProjection * vec4(position, 1.0)).w);
    vec3 sky = diffuseEnvironment(position, up) * occlusion;
    float facing = dot(normal, -frame.sunDirection.xyz);
    float wrapped = clamp((facing + 0.35) / 1.35, 0.0, 1.0);
    bool rayShadows = frame.rayEffects.x > 0.0 && matchesRayPrepass(position);
    float shadow = surfaceSunVisibility(position, up, depth, rayShadows);
    vec3 direct = sunLight() * (wrapped * shadow * causticSunlight(position, -frame.sunDirection.xyz) * (1.0 / 3.14159265));
    debugPicture = albedo * (sky + direct);
    return debugPicture;
}
#endif

#ifdef PLANAR_MIRROR
layout(set = 3, binding = 0) uniform Reflection { mat4 viewProjection; } reflection;
layout(set = 3, binding = 1) uniform sampler2D mirrorTexture;

vec3 planarMirror(vec3 pbr, vec3 worldPosition, vec3 normal, vec2 perturbation) {
    vec4 clip = reflection.viewProjection * vec4(worldPosition, 1.0);
    if (clip.w <= 1e-5) return object.mirrorFallback.rgb;
    vec2 uv = clip.xy / clip.w * 0.5 + 0.5;
    if (objects.data[instanceIndex].surface.z > 0.0 && object.mirrorFallback.w > 0.0)
        uv += perturbation * (objects.data[instanceIndex].surface.z * object.mirrorFallback.w);
    if (any(lessThan(uv, vec2(0.0))) || any(greaterThan(uv, vec2(1.0))))
        return object.mirrorFallback.rgb;
    float lod = object.outline.w * float(textureQueryLevels(mirrorTexture) - 1);
    vec3 reflected = textureLod(mirrorTexture, uv, lod).rgb * object.mirrorTint.rgb;
    vec3 viewDirection = viewDirectionFrom(worldPosition);
    float cosine = clamp(dot(normal, viewDirection), 0.0, 1.0);
    return mix(pbr, reflected, fresnel(vec3(object.mirrorTint.w), cosine));
}
#endif

vec3 applySurfaceAtmosphere(vec3 color, vec3 worldPosition) {
    if (debugView == DEBUG_UNLIT) return color;
    if (debugView != 0) return debugPicture;
#ifdef DISPLACEMENT_DEPTH
    float depth = surfaceViewDepth(worldPosition, (frame.viewProjection * vec4(worldPosition, 1.0)).w);
#else
    float depth = surfaceViewDepth(worldPosition, 1.0 / gl_FragCoord.w);
#endif
    return applyFog(applyAerialPerspective(color, worldPosition), depth);
}
#endif

#ifdef MATERIAL_LAYERS
#ifndef DISPLACEMENT_FRAGMENT
layout(location = 0) in vec3 surfacePosition;
layout(location = 1) in vec3 surfaceGeometricNormal;
layout(location = 2) in vec2 surfaceUv;
#endif
layout(location = 3) in vec4 worldTangent;
layout(location = 0) out vec4 outColor;
#ifdef WEIGHTED_TRANSPARENCY
#include "weighted_transparency.glsl"
#endif

layout(set = 1, binding = 0) uniform sampler2D albedoTexture;
layout(set = 1, binding = 1) uniform sampler2D normalTexture;
layout(set = 1, binding = 2) uniform sampler2D metallicRoughnessTexture;
layout(set = 1, binding = 3) uniform sampler2D occlusionTexture;
layout(set = 1, binding = 4) uniform sampler2D emissiveTexture;
layout(set = 1, binding = 5) uniform sampler2D coatTexture;
layout(set = 1, binding = 6) uniform sampler2D coatRoughnessTexture;
layout(set = 1, binding = 7) uniform sampler2D coatNormalTexture;
layout(set = 1, binding = 8) uniform sampler2D sheenColorTexture;
layout(set = 1, binding = 9) uniform sampler2D sheenRoughnessTexture;
layout(set = 1, binding = 10) uniform sampler2D anisotropyTexture;
layout(set = 1, binding = 11) uniform sampler2D transmissionTexture;
layout(set = 1, binding = 12) uniform sampler2D thicknessTexture;
layout(set = 1, binding = 13) uniform sampler2D iridescenceTexture;
layout(set = 1, binding = 14) uniform sampler2D filmThicknessTexture;
#ifdef MATERIAL_REFRACTION
layout(set = 0, binding = 6) uniform sampler2D opaqueColor;
#endif

struct LayeredSurface {
    vec3 n, v, t, b;
    vec3 albedo, f0;
    float metallic, roughness;
    vec3 coatNormal;
    float coat, coatRoughness;
    vec3 sheen;
    float sheenRoughness, sheenEnergy;
    float anisotropy;
    float transmission, thickness, ior, attenuationDistance;
    vec3 attenuationColor;
    float film, filmIor, filmThickness;
};

struct SurfaceLight {
    vec3 diffuse;
    vec3 specular;
};

float maxChannel(vec3 value) {
    return max(value.r, max(value.g, value.b));
}

float fresnelWeight(float cosine) {
    return pow(1.0 - clamp(cosine, 0.0, 1.0), 5.0);
}

float iorReflectance(float from, float to) {
    float reflectance = (from - to) / (from + to);
    return reflectance * reflectance;
}

// Fourier coefficients of the Airy series are integrated against a Gaussian fit of XYZ colour sensitivity.
vec3 filmSensitivity(float opticalPath, vec3 phaseShift) {
    float phase = 2.0 * PI * opticalPath * 1e-9;
    vec3 amplitude = vec3(5.4856e-13, 4.4201e-13, 5.2481e-13);
    vec3 frequency = vec3(1.6810e6, 1.7953e6, 2.2084e6);
    vec3 variance = vec3(4.3278e9, 9.3046e9, 6.6121e9);
    vec3 xyz = amplitude * sqrt(2.0 * PI * variance)
        * cos(frequency * phase + phaseShift) * exp(-variance * phase * phase);
    xyz.x += 9.7470e-14 * sqrt(2.0 * PI * 4.5282e9)
        * cos(2.2399e6 * phase + phaseShift.x) * exp(-4.5282e9 * phase * phase);
    return mat3(3.2404542, -0.9692660, 0.0556434,
               -1.5371385, 1.8760108, -0.2040259,
               -0.4985314, 0.0415560, 1.0572252) * (xyz / 1.0685e-7);
}

// Belcour & Barla, two interference orders. The substrate IOR is recovered from RGB F0.
vec3 filmFresnel(LayeredSurface s, float cosine) {
    vec3 base = fresnel(s.f0, cosine);
    if (s.film <= 0.0 || s.filmThickness <= 0.0) return base;
    float filmIor = mix(1.0, s.filmIor, smoothstep(0.0, 0.03, s.filmThickness));
    float cosFilm = sqrt(max(1.0 - (1.0 - cosine * cosine) / (filmIor * filmIor), 0.0));
    float r01 = mix(iorReflectance(1.0, filmIor), 1.0, fresnelWeight(cosine));
    vec3 root = sqrt(clamp(s.f0, 0.0, 0.999));
    vec3 substrate = (1.0 + root) / (1.0 - root);
    vec3 r12 = (filmIor - substrate) / (filmIor + substrate);
    r12 = mix(r12 * r12, vec3(1.0), fresnelWeight(cosFilm));
    vec3 phaseShift = mix(vec3(PI), vec3(0.0), lessThan(substrate, vec3(filmIor)));
    float opd = 2.0 * filmIor * s.filmThickness * cosFilm;
    vec3 product = clamp(r01 * r12, 1e-5, 0.9999);
    vec3 series = (1.0 - r01) * (1.0 - r01) * r12 / (1.0 - product);
    vec3 reflectance = r01 + series;
    vec3 coefficient = series - (1.0 - r01);
    vec3 ratio = sqrt(product);
    for (int order = 1; order <= 2; order++) {
        coefficient *= ratio;
        reflectance += 2.0 * coefficient * filmSensitivity(opd * float(order), phaseShift * float(order));
    }
    return mix(base, clamp(reflectance, 0.0, 1.0), s.film);
}

LayeredSurface readLayers(vec3 albedo, float metallic, float roughness) {
    LayeredSurface s;
    vec3 geometricNormal = normalize(surfaceGeometricNormal);
    if (!gl_FrontFacing) geometricNormal = -geometricNormal;
    mat3 basis;
    if (objects.data[instanceIndex].surface.z > 0.0 || object.coat.z > 0.0 || (object.features & 4u) != 0u) {
        vec3 tangent = worldTangent.xyz - geometricNormal * dot(geometricNormal, worldTangent.xyz);
        if (dot(tangent, tangent) < 1e-8)
            tangent = cross(geometricNormal, abs(geometricNormal.y) < 0.9 ? vec3(0, 1, 0) : vec3(1, 0, 0));
        tangent = normalize(tangent);
        basis = mat3(tangent, cross(geometricNormal, tangent) * worldTangent.w, geometricNormal);
    }
    s.n = objects.data[instanceIndex].surface.z > 0.0
        ? mappedNormal(normalTexture, basis, objects.data[instanceIndex].surface.z, NORMAL_BC5, true) : geometricNormal;
    vec3 clipW = vec3(frame.viewProjection[0].w, frame.viewProjection[1].w, frame.viewProjection[2].w);
    s.v = dot(clipW, clipW) > 0.0 ? normalize(frame.cameraPosition.xyz - surfacePosition)
        : normalize(-frame.inverseViewProjection[2].xyz);
    if ((object.features & SKIP_DECALS) == 0u) applyDecals(surfacePosition, geometricNormal, object.layeredReceiverMask, s.n, albedo, metallic, roughness);
    weatherSurface(surfacePosition, geometricNormal, s.n, albedo, metallic, roughness);
    s.albedo = albedo;
    s.metallic = metallic;
    s.roughness = roughness;

    vec2 refraction = unpackHalf2x16(object.refraction);
    s.ior = refraction.x;
    s.attenuationDistance = exp2(refraction.y);
    s.f0 = mix(vec3(iorReflectance(1.0, s.ior)), albedo, metallic);
    s.attenuationColor = vec3(uvec3(object.attenuation, object.attenuation >> 10u, object.attenuation >> 20u) & 1023u) / 1023.0;

    s.coat = 0.0;
    if ((object.features & 1u) != 0u) {
        s.coat = clamp(object.coat.x * sampleSurface(coatTexture).r, 0.0, 1.0);
        s.coatRoughness = clamp(object.coat.y * sampleSurface(coatRoughnessTexture).g, 0.045, 1.0);
        s.coatNormal = object.coat.z > 0.0
            ? mappedNormal(coatNormalTexture, basis, object.coat.z, COAT_NORMAL_BC5, false) : geometricNormal;
    }

    s.sheen = vec3(0.0);
    s.sheenEnergy = 0.0;
    if ((object.features & 2u) != 0u) {
        s.sheen = clamp(object.sheen.rgb * sampleSurface(sheenColorTexture).rgb, 0.0, 1.0);
        s.sheenRoughness = clamp(object.sheen.a * sampleSurface(sheenRoughnessTexture).a, 0.07, 1.0);
        s.sheenEnergy = texture(brdfLut, vec2(max(dot(s.n, s.v), 0.0), s.sheenRoughness)).b;
    }

    s.anisotropy = 0.0;
    if ((object.features & 4u) != 0u) {
        vec3 sampleValue = (object.features & 64u) != 0u
            ? sampleSurface(anisotropyTexture).rgb : vec3(1.0, 0.5, 1.0);
        float angle = object.transport.y;
        vec2 direction = sampleValue.rg * 2.0 - 1.0;
        direction = mat2(cos(angle), sin(angle), -sin(angle), cos(angle)) * direction;
        vec3 axis = basis[0] * direction.x + basis[1] * direction.y;
        axis -= s.n * dot(s.n, axis);
        if (dot(axis, axis) > 1e-6) {
            s.t = normalize(axis);
            s.b = cross(s.n, s.t);
            s.anisotropy = clamp(object.transport.x * sampleValue.b, -0.99, 0.99);
        }
    }

    s.transmission = 0.0;
    s.thickness = 0.0;
    if ((object.features & 8u) != 0u) {
        s.transmission = clamp(object.transport.z * sampleSurface(transmissionTexture).r, 0.0, 1.0);
        s.thickness = max(object.transport.w * sampleSurface(thicknessTexture).g, 0.0);
        if ((object.features & 256u) != 0u) s.thickness /= max(length(surfaceGeometricNormal), 1e-4);
    }

    s.film = 0.0;
    if ((object.features & 16u) != 0u) {
        s.film = clamp(object.film.x * sampleSurface(iridescenceTexture).r, 0.0, 1.0);
        s.filmIor = max(object.film.y, 1.0);
        s.filmThickness = max(mix(object.film.z, object.film.w, sampleSurface(filmThicknessTexture).g), 0.0);
    }
    return s;
}

vec3 volumeAttenuation(LayeredSurface s, float pathLength) {
    if (pathLength <= 0.0 || isinf(s.attenuationDistance)) return vec3(1.0);
    return pow(s.attenuationColor, vec3(pathLength / s.attenuationDistance));
}

float ggxDistribution(float nh, float alpha) {
    float a2 = alpha * alpha;
    float denominator = (1.0 - nh * nh) + nh * nh * a2;
    return a2 / (PI * denominator * denominator);
}

float anisotropicGgx(LayeredSurface s, vec3 L, vec3 H, float nv, float nl, float nh) {
    float alpha = s.roughness * s.roughness;
    vec2 axes = max(alpha * vec2(1.0 + s.anisotropy, 1.0 - s.anisotropy), vec2(0.002));
    vec3 h = vec3(vec2(dot(s.t, H), dot(s.b, H)) / axes, nh);
    float h2 = dot(h, h);
    float distribution = 1.0 / (PI * axes.x * axes.y * h2 * h2);
    float lambdaV = nl * length(vec3(vec2(dot(s.t, s.v), dot(s.b, s.v)) * axes, nv));
    float lambdaL = nv * length(vec3(vec2(dot(s.t, L), dot(s.b, L)) * axes, nl));
    return distribution * 0.5 / max(lambdaV + lambdaL, 1e-5);
}

SurfaceLight layeredDirect(LayeredSurface s, vec3 L, vec3 radiance) {
    SurfaceLight result = SurfaceLight(vec3(0.0), vec3(0.0));
    float facing = dot(s.n, L);
    float nl = max(facing, 0.0);
    float nv = max(dot(s.n, s.v), 1e-4);
    vec3 halfVector = s.v + L;
    vec3 H = halfVector * inversesqrt(max(dot(halfVector, halfVector), 1e-8));
    float vh = max(dot(s.v, H), 0.0);
    if (nl > 0.0) {
        float nh = max(dot(s.n, H), 0.0);
        vec3 F = filmFresnel(s, vh);
        float k = (s.roughness + 1.0) * (s.roughness + 1.0) / 8.0;
        float brdf = s.anisotropy != 0.0 ? anisotropicGgx(s, L, H, nv, nl, nh)
            : ggxDistribution(nh, s.roughness * s.roughness)
                * (nv / mix(nv, 1.0, k)) * (nl / mix(nl, 1.0, k)) / (4.0 * nv * nl + 1e-4);
        result.diffuse = (1.0 - F) * (1.0 - s.metallic) * s.albedo * (1.0 - s.transmission) * nl / PI;
        result.specular = F * brdf * nl;

        if (maxChannel(s.sheen) > 0.0) {
            float alpha = s.sheenRoughness * s.sheenRoughness;
            float charlie = (2.0 + 1.0 / alpha) * pow(max(1.0 - nh * nh, 0.0), 0.5 / alpha) / (2.0 * PI);
            float visibility = 1.0 / max(4.0 * (nv + nl - nv * nl), 1e-4);
            float energy = textureLod(brdfLut, vec2(nl, s.sheenRoughness), 0.0).b;
            float baseScale = 1.0 - maxChannel(s.sheen) * max(energy, s.sheenEnergy);
            result.diffuse *= baseScale;
            result.specular = result.specular * baseScale + s.sheen * (charlie * visibility * nl);
        }
    } else if (s.transmission > 0.0 && (object.features & 32u) != 0u) {
        float back = max(-facing, 0.0);
        result.diffuse = s.albedo * (s.transmission * (1.0 - s.metallic) * back / PI)
            * (1.0 - filmFresnel(s, nv)) * volumeAttenuation(s, s.thickness / max(back, 0.15));
    }

    if (s.coat > 0.0) {
        float cl = max(dot(s.coatNormal, L), 0.0);
        float ch = max(dot(s.coatNormal, H), 0.0);
        float Fc = s.coat * mix(0.04, 1.0, fresnelWeight(vh));
        result.diffuse *= 1.0 - Fc;
        result.specular *= (1.0 - Fc) * (1.0 - Fc);
        // Filament's Kelemen visibility for the isotropic top lobe.
        result.specular += Fc * ggxDistribution(ch, s.coatRoughness * s.coatRoughness)
            * cl / max(4.0 * vh * vh, 1e-4);
    }
    return SurfaceLight(result.diffuse * radiance, result.specular * radiance);
}

vec3 environmentLobe(vec3 direction, float roughness) {
    return reflectedSurroundings(surfacePosition, direction, roughness);
}

SurfaceLight layeredEnvironment(LayeredSurface s, float occlusion) {
    float nv = max(dot(s.n, s.v), 1e-4);
    vec3 F = filmFresnel(s, nv);
    vec3 f0 = s.f0;
    if (s.film > 0.0)
        f0 = clamp((F - fresnelWeight(nv)) / max(1.0 - fresnelWeight(nv), 1e-4), 0.0, 1.0);
    vec2 uv = gl_FragCoord.xy / frame.lightView.xy;
    bool useScreen = surfacePass != 2;
    float ao = useScreen && frame.screenSpace.x > 0.0 ? mix(1.0, texture(screenAo, uv).r, frame.screenSpace.x) : 1.0;
    vec3 bounced = max(vec3(ao), ((2.0404 * s.albedo - 0.3324) * ao + (-4.7951 * s.albedo + 0.6417)) * ao * ao + (2.7552 * s.albedo + 0.6903) * ao);
    float specularOcclusion = clamp(pow(nv + ao, exp2(-16.0 * s.roughness - 1.0)) - 1.0 + ao, 0.0, 1.0);
    vec3 reflectionNormal = s.n;
    if (s.anisotropy != 0.0) {
        vec3 axis = s.anisotropy > 0.0 ? s.b : s.t;
        vec3 bent = cross(axis, cross(s.v, axis));
        if (dot(bent, bent) > 1e-6)
            reflectionNormal = normalize(mix(s.n, normalize(bent), abs(s.anisotropy) * s.roughness));
    }
    vec3 prefiltered = environmentLobe(reflect(-s.v, reflectionNormal), s.roughness);
    vec2 dfg = texture(brdfLut, vec2(nv, s.roughness)).rg;
    vec4 ssr = useScreen && frame.screenSpace.y > 0.0 && s.roughness < frame.screenSpace.z
        ? texture(screenReflection, uv) : vec4(0.0);
    SurfaceLight light;
    light.diffuse = hasBakedDiffuse() ? vec3(0.0) : (1.0 - F) * (1.0 - s.metallic) * s.albedo * diffuseEnvironment(surfacePosition, s.n)
        * (1.0 - s.transmission) * min(bounced, 1.0);
    light.specular = blendRayReflection(surfacePosition, s.roughness, prefiltered * (1.0 - ssr.a) + ssr.rgb)
        * (f0 * dfg.x + dfg.y);

    if (s.transmission > 0.0 && (object.features & 32u) != 0u)
        light.diffuse += (1.0 - F) * (1.0 - s.metallic) * s.albedo * s.transmission
            * diffuseEnvironment(surfacePosition, -s.n) * volumeAttenuation(s, s.thickness);
    if (maxChannel(s.sheen) > 0.0) {
        float energy = 1.0 - maxChannel(s.sheen) * s.sheenEnergy;
        light.diffuse *= energy;
        vec3 sheenLight = environmentLobe(reflect(-s.v, s.n), mix(0.55, 1.0, s.sheenRoughness));
        light.specular = light.specular * energy + sheenLight * s.sheen * s.sheenEnergy;
    }
    if (s.coat > 0.0) {
        float cv = max(dot(s.coatNormal, s.v), 0.0);
        vec2 coatDfg = texture(brdfLut, vec2(cv, s.coatRoughness)).rg;
        float coatEnergy = s.coat * (coatDfg.x * 0.04 + coatDfg.y);
        light.diffuse *= 1.0 - coatEnergy;
        light.specular = light.specular * (1.0 - coatEnergy) * (1.0 - coatEnergy)
            + environmentLobe(reflect(-s.v, s.coatNormal), s.coatRoughness) * coatEnergy;
    }
    return SurfaceLight(light.diffuse * occlusion, light.specular * (occlusion * specularOcclusion));
}

SurfaceLight lightLayeredSurface(LayeredSurface s, float occlusion) {
    vec3 dPdx = dFdx(surfacePosition);
    vec3 dPdy = dFdy(surfacePosition);
    float viewDepth = surfaceViewDepth(surfacePosition, 1.0 / gl_FragCoord.w);
    vec3 sun = normalize(-frame.sunDirection.xyz);
    SurfaceLight total = layeredEnvironment(s, occlusion);
    // Offset towards the side receiving the light, including for transmitted sunlight.
    vec3 normal = normalize(surfaceGeometricNormal);
    normal *= dot(normal, sun) < 0.0 ? -1.0 : 1.0;
    bool rayShadows = frame.rayEffects.x > 0.0 && matchesRayPrepass(surfacePosition);
    SurfaceLight direct = layeredDirect(s, sun, sunLight() * causticSunlight(surfacePosition, sun) * surfaceSunVisibility(surfacePosition, normal, viewDepth, rayShadows) * RELIEF_SUN_VISIBILITY);
    total.diffuse += direct.diffuse;
    total.specular += direct.specular;

    uint channels = lightReceiver();
    uvec2 cluster = lightCluster(gl_FragCoord.xy / frame.lightView.xy, viewDepth);
    for (uint i = 0u; i < cluster.y; i++) {
        uint index = clusterIndices[cluster.x + i];
        Light light = lights[index];
        if ((light.masks.x & channels) == 0u) continue;
        if (light.extra.x > 0.5) {
            float visibilityLocal = localSurfaceVisibility(index, light, surfacePosition, normal,
                normalize(light.positionRange.xyz - surfacePosition), rayShadows);
            // Quadrature across the emitter so all active lobes see the same directions.
            float area = 4.0 * length(cross(light.axisA.xyz, light.axisB.xyz));
            for (int corner = 0; corner < 4; corner++) {
                vec2 offset = vec2((corner & 1) != 0 ? 1.0 : -1.0, (corner & 2) != 0 ? 1.0 : -1.0) * 0.57735;
                vec3 delta = light.positionRange.xyz + light.axisA.xyz * offset.x + light.axisB.xyz * offset.y - surfacePosition;
                float d2 = max(dot(delta, delta), 1e-4);
                vec3 L = delta * inversesqrt(d2);
                float emitting = dot(-L, light.directionScale.xyz);
                emitting = light.extra.w > 0.5 ? abs(emitting) : max(emitting, 0.0);
                float ratio = d2 / (light.positionRange.w * light.positionRange.w);
                float window = max(1.0 - ratio * ratio, 0.0);
                vec3 tint = light.extra.y >= 0.0
                    ? textureLod(lightImages, vec3(vec2(offset.x, -offset.y) * 0.5 + 0.5, light.extra.y), 0.0).rgb : vec3(1.0);
                direct = layeredDirect(s, L, tint * light.colorOffset.rgb * emitting * window * window * area * visibilityLocal / (4.0 * d2));
                total.diffuse += direct.diffuse;
                total.specular += direct.specular;
            }
        } else {
            vec3 L;
            float attenuation = lightAttenuation(light, surfacePosition, L);
            if (attenuation <= 0.0) continue;
            vec3 radiance = light.colorOffset.rgb * attenuation * lightCookie(light, surfacePosition, dPdx, dPdy)
                * localSurfaceVisibility(index, light, surfacePosition, normal, L, rayShadows);
            direct = layeredDirect(s, L, radiance);
            total.diffuse += direct.diffuse;
            total.specular += direct.specular;
        }
    }
    for (int i = 0; i < int(frame.projectorView.x); i++) {
        if ((object.layeredReceiverMask & frame.projectors[i].receiveMask) == 0u) continue;
        vec3 L, radiance;
        if (!projectorLight(i, surfacePosition, dPdx, dPdy, L, radiance)) continue;
        direct = layeredDirect(s, L, radiance);
        total.diffuse += direct.diffuse;
        total.specular += direct.specular;
    }
    return total;
}

#ifdef MATERIAL_REFRACTION
vec3 refractedScene(LayeredSurface s) {
    vec3 direction = refract(-s.v, s.n, 1.0 / s.ior);
    vec3 ray = direction * s.thickness;
    vec4 clip = frame.viewProjection * vec4(surfacePosition + ray, 1.0);
    vec2 uv = clip.xy / max(clip.w, 1e-4) * 0.5 + 0.5;
    float edge = min(min(uv.x, uv.y), min(1.0 - uv.x, 1.0 - uv.y));
    float screenWeight = smoothstep(0.0, 0.04, edge);
    vec2 stepUv = (s.roughness * s.roughness * 16.0) / frame.lightView.xy;
    vec3 scene = textureLod(opaqueColor, uv, 0.0).rgb * 0.4;
    scene += 0.15 * (textureLod(opaqueColor, uv + vec2(stepUv.x, 0), 0.0).rgb
                   + textureLod(opaqueColor, uv - vec2(stepUv.x, 0), 0.0).rgb
                   + textureLod(opaqueColor, uv + vec2(0, stepUv.y), 0.0).rgb
                   + textureLod(opaqueColor, uv - vec2(0, stepUv.y), 0.0).rgb);
    scene = mix(environmentLobe(direction, s.roughness), scene, screenWeight);
    vec3 F = filmFresnel(s, max(dot(s.n, s.v), 0.0));
    float layers = 1.0 - maxChannel(s.sheen) * s.sheenEnergy;
    if (s.coat > 0.0) layers *= 1.0 - s.coat * mix(0.04, 1.0, fresnelWeight(dot(s.coatNormal, s.v)));
    return scene * (1.0 - F) * (1.0 - s.metallic) * s.albedo * (s.transmission * layers)
        * volumeAttenuation(s, length(ray));
}
#endif

void main() {
#ifdef DISPLACEMENT_FRAGMENT
    evaluateDisplacement();
#else
    mapSurface(surfacePosition, surfaceGeometricNormal, surfaceUv);
#endif
    vec4 base = baseSurface(albedoTexture);
    if (base.a < objects.data[instanceIndex].surface.w) discard;
    vec3 mr = sampleSurface(metallicRoughnessTexture).rgb;
    vec3 surfaceAlbedo = base.rgb;
    float surfaceMetallic = objects.data[instanceIndex].surface.x * mr.b;
    float surfaceRoughness = max(objects.data[instanceIndex].surface.y * mr.g, 0.045);
#if defined(MESH_DYNAMIC_LAYERS) && !defined(DISPLACEMENT_FRAGMENT)
    float layerCover = applyDynamicLayers(surfaceAlbedo, surfaceMetallic, surfaceRoughness);
#endif
    LayeredSurface s = readLayers(surfaceAlbedo, surfaceMetallic, surfaceRoughness);
#if defined(MESH_DYNAMIC_LAYERS) && !defined(DISPLACEMENT_FRAGMENT)
    s.coat *= 1.0 - layerCover; // Dynamic layers lie on top of the clear coat.
#endif
    float occlusion = mix(1.0, sampleSurface(occlusionTexture).r, objects.data[instanceIndex].emissive.a);
    if (debugView != 0) {
        vec2 dx, dy;
        mappedGradients(dx, dy);
        debugObject(object.features);
        debugTexture(albedoTexture, dx, dy, surfacePosition);
        vec3 color = lightSurface(surfacePosition, s.n, normalize(surfaceGeometricNormal), s.albedo, s.metallic, s.roughness, occlusion);
        color += objects.data[instanceIndex].emissive.rgb * sampleSurface(emissiveTexture).rgb;
        outColor = vec4(applySurfaceAtmosphere(color, surfacePosition), base.a);
        return;
    }
    SurfaceLight light;
    if (surfacePass == 3 && (object.features & SURFACE_FEATURES) == 0u && s.ior == 1.5) {
        vec3 ambientDiffuse, directDiffuse;
        environment(surfacePosition, s.albedo, s.metallic, s.roughness, s.n, s.v, ambientDiffuse);
        directLighting(surfacePosition, s.n, normalize(surfaceGeometricNormal), s.v, s.albedo, s.metallic, s.roughness, vec4(-1.0), directDiffuse);
        light.diffuse = ambientDiffuse * occlusion + directDiffuse;
    } else {
        light = lightLayeredSurface(s, occlusion);
    }
    if (hasBakedDiffuse()) light.diffuse = bakedDiffuse(s.albedo, s.metallic);
    if (surfacePass == 3) {
        // Atmospheric in-scattering cancels in the difference, leaving only attenuated diffuse light.
        vec3 diffuse = applySurfaceAtmosphere(light.diffuse, surfacePosition) - applySurfaceAtmosphere(vec3(0.0), surfacePosition);
        bool orthographic = all(equal(vec3(frame.viewProjection[0].w, frame.viewProjection[1].w, frame.viewProjection[2].w), vec3(0.0)));
        outColor = vec4(diffuse, orthographic ? max(gl_FragCoord.z, 1e-5) : gl_FragCoord.w);
        return;
    }
    vec3 color = light.diffuse + light.specular + objects.data[instanceIndex].emissive.rgb * sampleSurface(emissiveTexture).rgb;
    color = applySurfaceAtmosphere(color, surfacePosition);
#ifdef MATERIAL_REFRACTION
    // The copy already contains fog and aerial perspective along the background ray.
    color += refractedScene(s);
#endif
    outColor = vec4(color, base.a);
#ifdef WEIGHTED_TRANSPARENCY
    weightTransparency(surfacePosition);
#endif
}
#endif
