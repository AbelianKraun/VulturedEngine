// Shared by every shader. The layouts here must match FrameUniforms and ObjectConstants in Renderer.cs, and ObjectData in DrawBatching.cs.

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
    vec4 cloudWind; // xy = wind velocity in m/s on the ground plane, z = seconds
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
    mat4 pointShadowViewProjection[24]; // Six faces per point shadow slot.
    vec4 shadowViewDepth; // Plane equation for the main camera's forward depth in reflected views
    vec4 reflectionClipPlane; // World plane, positive in the reflected scene
    vec4 reflectionDepth; // Dot with NDC gives 1/depth (perspective) or depth (orthographic)
    vec4 rayEffects; // x = ray shadows, y = DDGI, z = RT reflection roughness cutoff
    vec4 probeOriginSpacing; // xyz = first probe, w = spacing
    vec4 probeCountsDistance; // xyz = probe dimensions, w = ray distance
    vec4 rayShadowLights; // xyz = clustered light indices, w = number of selected lights
    vec4 orthographicViewDepth; // View depth plane for projection-aware orthographic lighting
    vec4 decalView; // x = visible decals, y = terrain receiver mask bits
    vec4 projectorView; // x = visible projectors, y = terrain receiver mask bits
    Projector projectors[4];
} frame;

mat4 shadowPassProjection(int pass) {
    if (pass < 0) return frame.weatherProjection;
    if (pass < 4) return frame.lightViewProjection[pass];
    if (pass < 28) return frame.pointShadowViewProjection[pass - 4];
    return frame.projectors[pass - 28].viewProjection;
}

vec2 screenVelocity(vec4 currentClip, vec4 previousClip) {
    if (frame.motionHistory.x == 0.0 || currentClip.w <= 1e-5 || previousClip.w <= 1e-5)
        return vec2(0.0);
    return clamp(0.5 * (currentClip.xy / currentClip.w - previousClip.xy / previousClip.w), -2.0, 2.0);
}

#ifndef FRAME_ONLY
// Per-instance data, indexed by gl_InstanceIndex (the draw's firstInstance plus the instance).
struct ObjectData {
    mat4 model;
    vec4 normalRows[3]; // Inverse-transpose of model's 3x3, stored so they read as the columns of a mat3
    mat4 previousModel;
    vec4 displacement; // scale in metres, neutral height, maximum factor, effective mode
    vec4 previousDisplacement;
};

layout(std430, set = 0, binding = 2) readonly buffer Objects {
    ObjectData data[];
} objects;

mat3 objectNormalMatrix(ObjectData o) {
    return mat3(o.normalRows[0].xyz, o.normalRows[1].xyz, o.normalRows[2].xyz);
}

// Per draw: what a batch of instances shares.
#if !defined(CLOUD_PASS_CONSTANTS) && !defined(VULTURED_CUSTOM_PUSH_CONSTANTS) && !defined(TESSELLATION_STAGE)
layout(push_constant) uniform Object {
    vec4 baseColor;
    vec4 surface; // x = metallic, y = roughness, z = normal map strength, w = alpha cutoff (0 = none)
    vec4 emissive; // rgb = emissive colour, a = occlusion strength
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

vec3 weatherCoordinates(vec3 world) {
    vec3 clip = (frame.weatherProjection * vec4(world, 1.0)).xyz;
    return vec3(clip.xy * 0.5 + 0.5, clip.z);
}

float weatherSkyExposure(vec3 world, float tolerance) {
    vec3 uvz = weatherCoordinates(world);
    if (any(lessThan(uvz, vec3(0.0))) || any(greaterThan(uvz, vec3(1.0)))) return 1.0;
    float blocker = textureLod(precipitationDepth, uvz.xy, 0.0).r;
    return 1.0 - smoothstep(tolerance, tolerance + 0.10, (uvz.z - blocker) * frame.weatherVolume.y);
}
#endif
