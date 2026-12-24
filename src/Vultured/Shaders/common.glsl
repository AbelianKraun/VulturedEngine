// Shared by every shader. The layouts here must match FrameUniforms and ObjectConstants in Renderer.cs, and ObjectData in DrawBatching.cs.

#include "wind_source.glsl"

struct Projector {
    mat4 viewProjection;
    vec4 positionFar;
    vec4 forwardOrthographic;
    vec4 colorSoftness;
    float vignette;
    uint receiveMask;
    uint castShadows;
    uint volumetricBeam;
};

// One square of the shadow atlas: a cube face of a point light, or the map of a spot or area light.
struct ShadowTile {
    mat4 viewProjection;
    vec4 rect; // xy = corner and z = size in atlas uv, w = layer
};

// The shadow of one light (LocalShadowPlanner.GpuShadow).
struct LocalShadow {
    vec4 projection; // x = first tile, y = 1 for a point light's six tiles, zw = A and B of depth = A + B / distance
    vec4 filterSize; // x = texels along a tile, y = bias, z = normal bias, w = half-width of the map at one metre
    vec4 sourceX; // xyz = half-width of the light source, w = eye distance where the shadow ends
    vec4 sourceY; // xyz = half-height; w = 1 for a sphere with radius sourceX.x
};

// A picture of the surroundings that surfaces in its volume reflect (GpuReflectionProbe). Lengths are along the axes.
struct ReflectionProbe {
    vec4 axisX, axisY, axisZ; // world to the probe's frame
    vec4 center; // of the volume, w = blend distance
    vec4 extent; // half box, or x = radius and w = 1
    vec4 boxMin; // projection box, w = 1 while used
    vec4 boxMax; // w = intensity
    vec4 picture; // x = cube, y = mip of roughness 0, z = mips from there to roughness 1
};

// Water that throws light patterns (GpuCausticWater in UnderwaterView.cs, used by caustics.glsl).
struct CausticWater {
    vec4 center; // xyz = a point of the still surface, w = outline: 0 none, 1 rectangle, 2 ellipse
    vec4 slope; // xy = rise per metre of x and z, z = depth of the water, w = how much long waves bend the light
    vec4 axes; // rows that turn an xz offset from the centre into -1 to 1 across the outline
    vec4 look; // x = contrast, y = depth it fades over, z = contrast above the surface, w = height that fades over
    vec4 waves[8]; // xy = wave vector, z = amplitude, w = phase; six small ones, then two long ones of the surface
};

struct Underwater {
    vec4 count; // x = waters, y = 1 when the camera is in the first one or crosses its surface
    CausticWater waters[4];
};

// A Weather region: a box or sphere with a weather of its own. CPU counterpart: GpuWeatherRegion.
struct WeatherRegion {
    vec4 axisX, axisY, axisZ; // xyz = axes, w = half size along each; axisY.w < 0 = a sphere with its radius in axisX.w
    vec4 center;              // w = blend distance in metres
    vec4 amounts;             // rain, snow, wetness, snow cover
    vec4 look;                // x = puddles, y = weight
};

layout(set = 0, binding = 0) uniform Frame {
    mat4 viewProjection;
    mat4 inverseViewProjection;
    mat4 lightViewProjection[4]; // One per shadow cascade.
    vec4 cameraPosition;
    vec4 sunDirection;
    vec4 sunColor;
    vec4 skyZenith;
    vec4 skyHorizon;
    vec4 groundColor;
    vec4 cascadeSplits; // View depth where each cascade ends; w is the shadow distance
    vec4 cascadeTexels; // World-space size of one shadow-map texel per cascade
    vec4 lightGrid; // xyz = light cluster tiles x, tiles y, depth slices; w = number of lights
    vec4 lightView; // xy = viewport size in pixels, z = near plane, w = slices / ln(far / near)
    vec4 cloudShape; // x = coverage, y = density, z = slab bottom altitude, w = slab thickness
    vec4 cloudWind; // xy = wind velocity in m/s on the ground plane, z = seconds, w = cumulus mode
    vec4 physicalSun; // xyz = towards the sun, w = aerial perspective range in km (zero disables atmosphere)
    vec4 physicalMoon; // xyz = towards the moon
    vec4 physicalSunColor; // rgb = attenuated solar irradiance, w = observer altitude in km
    vec4 fogGrid; // x = depth slices (0 when disabled), y = ln(far / near)
    vec4 screenSpace; // x = GTAO strength, y = SSR enabled, z = SSR roughness cutoff
    mat4 previousViewProjection;
    vec4 motionHistory; // x = valid previous view
    mat4 weatherProjection;
    vec4 weather; // rain, snow, wetness, snow cover
    vec4 weatherVolume; // map top Y and depth range
    vec4 lightning; // strike position, flash intensity
    vec4 weatherDrift; // xy = integrated wind, z = cloud noise scale (0 when inactive), w = cloud darkness
    vec4 shadowViewDepth; // Plane equation for the main camera's forward depth in reflected views
    vec4 reflectionClipPlane; // World plane, positive in the reflected scene
    vec4 reflectionDepth; // Dot with NDC gives 1/depth (perspective) or depth (orthographic)
    vec4 rayEffects; // x = ray shadows, y = DDGI, z = RT reflection roughness cutoff
    vec4 probeOriginSpacing; // xyz = first probe, w = spacing
    vec4 probeCountsDistance; // xyz = probe dimensions, w = ray distance
    vec4 rayShadowLights; // xyz = clustered light indices, w = number of selected lights
    vec4 orthographicViewDepth; // View depth plane of an orthographic camera (xyz = forward), zero for a perspective one
    vec4 decalView; // x = visible decals, y = terrain receiver mask bits
    vec4 projectorView; // x = visible projectors, y = terrain receiver mask bits
    Projector projectors[4];
    vec4 softShadows; // x = blocker samples, y = filter samples
    ShadowTile shadowTiles[40];
    LocalShadow localShadows[20];
    vec4 reflectionProbeCount; // x = reflection probes this view can read
    ReflectionProbe reflectionProbes[16];
    WindField wind;
    uvec4 lightMasks; // light channels: x = the sun's, y = of terrain, vegetation and water, z = of the fog, w = those that cast the sun's shadows
    Underwater underwater;
    vec4 cloudShadow; // x = strength (0 when off), y = metres that map to half of an axis, zw = map centre on the cloud base
    vec4 cloudShadowSun; // xy = metres towards the sun per metre up, z = softness in metres, w = share of the sun the weather lets through
    vec4 weatherLook; // rgb = sky tint, w = puddles
    vec4 weatherRegionCount; // x = weather regions this view can read
    WeatherRegion weatherRegions[8];
    vec4 groundMarks; // x = 1 / metres the map repeats after, y = metres of a texel, z = range in metres, w = 0 off, 1 the terrain follows the marks, 2 it only shades them
    vec4 groundSnow; // x = metres of snow at full cover, yz = centre of the range, w = 1 while a terrain layer is soft
    vec4 groundLayers[4]; // metres each terrain layer gives way
} frame;

bool orthographicView() { return any(notEqual(frame.orthographicViewDepth.xyz, vec3(0.0))); }

// Towards the eye. An orthographic camera sees every point along the same direction.
vec3 viewDirectionFrom(vec3 position) {
    return orthographicView() ? -frame.orthographicViewDepth.xyz : normalize(frame.cameraPosition.xyz - position);
}

mat4 shadowPassProjection(int pass) {
    if (pass < 0) return frame.weatherProjection;
    if (pass < 4) return frame.lightViewProjection[pass];
    if (pass < 8) return frame.projectors[pass - 4].viewProjection;
    return frame.shadowTiles[pass - 8].viewProjection;
}

vec2 screenVelocity(vec4 currentClip, vec4 previousClip) {
    if (frame.motionHistory.x == 0.0 || currentClip.w <= 1e-5 || previousClip.w <= 1e-5)
        return vec2(0.0);
    return clamp(0.5 * (currentClip.xy / currentClip.w - previousClip.xy / previousClip.w), -2.0, 2.0);
}

// Texture mapping, shared by the raster and ray-traced surfaces. A matrix holds its rows in xy and zw.
vec2 mappingLinear(vec4 matrix, vec2 uv) {
    return vec2(dot(matrix.xy, uv), dot(matrix.zw, uv));
}

vec3 mappingUnit(vec3 v) {
    return v * inversesqrt(max(dot(v, v), 1e-20));
}

// A normal map's xy point towards +U and -V of the coordinates it was sampled at, which are relative * base * uv. This
// turns them into the frame of uv: the mesh's tangent frame, or the right and up of a triplanar plane.
vec3 mappingNormal(vec3 mapped, vec4 base, vec4 relative) {
    vec4 rows = vec4(relative.x * base.xy + relative.y * base.zw, relative.z * base.xy + relative.w * base.zw);
    vec2 u = vec2(rows.x, -rows.y), v = vec2(-rows.z, rows.w);
    u *= inversesqrt(max(dot(u, u), 1e-20));
    v *= inversesqrt(max(dot(v, v), 1e-20));
    return vec3(u * mapped.x + v * mapped.y, mapped.z);
}

// The three planes of a triplanar projection, X, Y and Z, each seen from the side the surface faces so that no side
// shows its texture mirrored. right and up are the plane's directions towards +U and -V.
struct MappingPlanes {
    vec3 right[3];
    vec3 up[3];
    vec3 axis[3];
    vec2 uv[3];
    vec3 weight;
};

vec2 mappingPlaneUv(MappingPlanes planes, int i, vec3 v) {
    return vec2(dot(v, planes.right[i]), -dot(v, planes.up[i]));
}

// settings = ObjectData.triplanar. Object axes keep metres under a scaled node: only its rotation and position count.
MappingPlanes mappingPlanes(vec3 position, vec3 normal, mat4x3 model, vec4 settings, vec4 matrix, vec2 offset) {
    mat3 axes = mat3(1.0);
    if (settings.x == 2.0) {
        axes = mat3(mappingUnit(model[0]), mappingUnit(model[1]), mappingUnit(model[2]));
        position -= model[3];
    }
    vec3 facing = normal * axes;
    vec3 side = mix(vec3(-1.0), vec3(1.0), greaterThanEqual(facing, vec3(0.0)));
    MappingPlanes planes;
    planes.right = vec3[](-side.x * axes[2], side.y * axes[0], side.z * axes[0]);
    planes.up = vec3[](axes[1], -axes[2], axes[1]);
    planes.axis = vec3[](side.x * axes[0], side.y * axes[1], side.z * axes[2]);
    for (int i = 0; i < 3; ++i)
        planes.uv[i] = mappingLinear(matrix, mappingPlaneUv(planes, i, position) * settings.y) + offset;
    vec3 weight = abs(facing);
    weight = pow(weight / max(max(weight.x, max(weight.y, weight.z)), 1e-6), vec3(settings.z));
    weight = max(weight - 0.004, 0.0); // A plane that adds nothing visible is not sampled.
    planes.weight = weight / max(weight.x + weight.y + weight.z, 1e-6);
    return planes;
}

#ifndef FRAME_ONLY
// Per-instance data, indexed by gl_InstanceIndex (the draw's firstInstance plus the instance).
struct ObjectData {
    mat4 model;
    // Inverse-transpose of model's 3x3, stored so they read as the columns of a mat3.
    // w: 1 with a lightmap, 1 with dynamic layers, the light channel bits.
    vec4 normalRows[3];
    mat4 previousModel;
    vec4 displacement; // scale in metres, neutral height, maximum factor, effective mode
    vec4 previousDisplacement;
    // The material's texture mapping (TextureMapping.cs).
    vec4 uvMatrix; // rows of the 2x2 matrix for the mesh's or the projection's uv
    vec4 uvOffset; // xy = offset after that matrix, zw = offset of the normal map's uv after normalUvMatrix
    vec4 normalUvMatrix; // rows of the 2x2 matrix from the transformed uv to the normal map's
    vec4 triplanar; // projection (0 mesh uv, 1 world axes, 2 object axes), tiles per metre, blend sharpness, 1 without the mesh's vertex colours + 2 where ground marks show
    // The material's values, or the object's own (SurfaceConstants in DrawBatching.cs).
    vec4 baseColor;
    vec4 surface; // x = metallic, y = roughness, z = normal map strength, w = alpha cutoff (0 = none)
    vec4 emissive; // rgb = emissive colour, a = occlusion strength
};

layout(std430, set = 0, binding = 2) readonly buffer Objects {
    ObjectData data[];
} objects;

mat3 objectNormalMatrix(ObjectData o) {
    return mat3(o.normalRows[0].xyz, o.normalRows[1].xyz, o.normalRows[2].xyz);
}

vec2 materialUv(ObjectData o, vec2 uv) {
    return mappingLinear(o.uvMatrix, uv) + o.uvOffset.xy;
}

// darkening = the attribute at location 6, one minus the colour (Vertex.Color).
vec4 meshColor(ObjectData o, vec4 darkening) {
    return mod(o.triplanar.w, 2.0) == 0.0 ? 1.0 - darkening : vec4(1.0);
}

// Per draw: what a batch of instances shares.
#if !defined(CLOUD_PASS_CONSTANTS) && !defined(VULTURED_CUSTOM_PUSH_CONSTANTS) && !defined(TESSELLATION_STAGE)
layout(push_constant) uniform Object {
    // Meshes read these three per instance from ObjectData; a custom shader's draw holds one value of each.
    vec4 baseColor;
    vec4 surface;
    vec4 emissive;
    int shadowCascade; // Shadow pass only: the cascade being drawn
    uint features;
#ifdef MATERIAL_LAYERS
    uint attenuation;
    uint refraction;
    vec3 coat;
    uint layeredReceiverMask;
    vec4 sheen;
    vec4 transport;
    vec4 film;
#elif defined(VULTURED_TOON_CONSTANTS)
    uint receiverMask;
    vec4 toon; // ramp selector, sun visibility threshold, specular strength, rim strength
    vec4 outline; // linear RGB and hull width in pixels
#ifdef PLANAR_MIRROR
    vec4 mirrorTint; // linear RGB, reflectivity at normal incidence
    vec4 mirrorFallback; // linear RGB, distortion in normalized target coordinates
#endif
#endif
} object;

// The third byte holds the level of detail plus one, or 0 for a mesh without levels. In the debug views of textures the
// fourth holds the finest mip level in memory of a streamed base texture plus one, or 0 for one that stays whole.
const uint SURFACE_FEATURES = 0xFFFFu;
const uint SKIP_DECALS = 2048u;
const uint NORMAL_BC5 = 512u;
const uint COAT_NORMAL_BC5 = 1024u;

vec3 decodeSurfaceNormal(vec3 texel, uint flag) {
    vec3 n = texel * 2.0 - 1.0;
    if ((object.features & flag) != 0u)
        n.z = sqrt(max(0.0, 1.0 - dot(n.xy, n.xy)));
    return n;
}

mat4 depthPassProjection() {
    return shadowPassProjection(object.shadowCascade);
}

#endif
#endif

// Radiance arriving from a direction: a gradient sky above the horizon, flat ground below.
vec3 skyRadiance(vec3 direction) {
    vec3 sky = mix(frame.skyHorizon.rgb, frame.skyZenith.rgb, pow(max(direction.y, 0.0), 0.5));
    return mix(frame.groundColor.rgb, sky, smoothstep(-0.08, 0.02, direction.y));
}


#ifdef WEATHER_DEPTH
layout(set = 0, binding = 22) uniform sampler2D precipitationDepth;

// An integer hash (lowbias32): exact on every GPU, unlike fract(sin(x) * k), whose large arguments round
// differently from one evaluation to the next.
uint weatherHash(uint x) {
    x ^= x >> 16;
    x *= 0x7feb352du;
    x ^= x >> 15;
    x *= 0x846ca68bu;
    return x ^ (x >> 16);
}

float weatherRegionWeight(WeatherRegion region, vec3 p) {
    vec3 offset = p - region.center.xyz;
    float outside = region.axisY.w < 0.0 ? length(offset) - region.axisX.w
        : length(max(abs(vec3(dot(offset, region.axisX.xyz), dot(offset, region.axisY.xyz), dot(offset, region.axisZ.xyz)))
            - vec3(region.axisX.w, region.axisY.w, region.axisZ.w), 0.0));
    return outside <= 0.0 ? region.look.y : outside < region.center.w ? region.look.y * (1.0 - outside / region.center.w) : 0.0;
}

// Rain, snow, wetness and snow cover at a point: the scene's, with the regions there blended over it.
vec4 weatherAt(vec3 p, out float puddles) {
    vec4 amounts = frame.weather;
    puddles = frame.weatherLook.w;
    for (int i = 0; i < int(frame.weatherRegionCount.x); i++) {
        float weight = weatherRegionWeight(frame.weatherRegions[i], p);
        if (weight <= 0.0) continue;
        amounts = mix(amounts, frame.weatherRegions[i].amounts, weight);
        puddles = mix(puddles, frame.weatherRegions[i].look.x, weight);
    }
    return amounts;
}

vec4 weatherAt(vec3 p) {
    float puddles;
    return weatherAt(p, puddles);
}

vec3 weatherCoordinates(vec3 world) {
    vec3 clip = (frame.weatherProjection * vec4(world, 1.0)).xyz;
    return vec3(clip.xy * 0.5 + 0.5, clip.z);
}

// How much of the sky reaches a surface with this normal: 0 under a roof, 1 in the open. A single map texel is
// 12.5 cm and an occluder thinner than that (a wire, a pole) fills whole texels or none, so the test averages a 4x4
// texel footprint whose weights slide with the position: texel edges blend instead of stepping and a wire takes a
// small bite. Inside the footprint a sloped surface rises above its own point, so each texel allows for that rise,
// and steep faces look out past themselves so a wall reads the sky in front of it rather than its own roof.
float weatherSkyExposure(vec3 world, vec3 normal) {
    vec2 size = vec2(textureSize(precipitationDepth, 0));
    float texelMetres = 2.0 / (frame.weatherProjection[0][0] * size.x);
    vec3 uvz = weatherCoordinates(world + vec3(normal.x, 0.0, normal.z) * (2.0 * texelMetres));
    if (any(lessThan(uvz, vec3(0.0))) || any(greaterThan(uvz, vec3(1.0)))) return 1.0;
    float tolerance = 0.08 + 0.18 * (1.0 - abs(normal.y));
    // Metres the surface falls per texel along the map's u (world +X) and v (world +Z).
    vec2 fall = normal.xz / max(abs(normal.y), 0.5) * texelMetres;
    float depth = uvz.z * frame.weatherVolume.y;
    vec2 t = uvz.xy * size - 0.5;
    vec2 base = floor(t);
    vec2 f = t - base;
    float wx[4] = float[](1.0 - f.x, 1.0, 1.0, f.x);
    float wy[4] = float[](1.0 - f.y, 1.0, 1.0, f.y);
    float exposed = 0.0;
    for (int b = 0; b < 4; b += 2)
    for (int a = 0; a < 4; a += 2) {
        // Gather order: (a, b+1), (a+1, b+1), (a+1, b), (a, b) within the footprint's texels base-1 .. base+2.
        vec4 blocker = textureGather(precipitationDepth, (base + vec2(a, b)) / size, 0) * frame.weatherVolume.y;
        vec4 u = vec4(a, a + 1, a + 1, a) - 1.0 - f.x;
        vec4 v = vec4(b + 1, b + 1, b, b) - 1.0 - f.y;
        vec4 allowed = tolerance + max(-(fall.x * u + fall.y * v), 0.0);
        vec4 weight = vec4(wx[a] * wy[b + 1], wx[a + 1] * wy[b + 1], wx[a + 1] * wy[b], wx[a] * wy[b]);
        exposed += dot(1.0 - smoothstep(allowed, allowed + 0.10, depth - blocker), weight);
    }
    return exposed / 9.0;
}
#endif
