layout(location = 0) in vec3 worldPosition;
layout(location = 1) in vec2 restPosition;
layout(location = 2) in vec3 riverNormal;
layout(location = 3) in vec2 texCoord;
layout(location = 4) in vec3 riverPosition;
layout(location = 0) out vec4 outColor;

layout(set = 1, binding = 0) uniform sampler2D opaqueColor;
layout(set = 1, binding = 1) uniform sampler2D opaqueDepth;
layout(set = 2, binding = 3) uniform sampler2D flowMap;
layout(set = 2, binding = 4) uniform sampler2D waterNormalMap;

#include "underwater.glsl"
#include "water_underside.glsl"

vec3 riverSurfaceNormal() {
    vec3 dpdx = dFdx(riverPosition);
    vec3 dpdy = dFdy(riverPosition);
    vec3 face = cross(dpdx, dpdy);
    vec3 n = dot(riverNormal, riverNormal) > 1e-6 ? normalize(riverNormal)
        : normalize(face.y < 0.0 ? -face : face);
    vec2 duvdx = dFdx(texCoord);
    vec2 duvdy = dFdy(texCoord);
    float det = duvdx.x * duvdy.y - duvdx.y * duvdy.x;
    if (abs(det) < 1e-12) return n;
    vec3 tangent = (dpdx * duvdy.y - dpdy * duvdx.y) * sign(det);
    vec3 bitangent = (dpdx * duvdy.x - dpdy * duvdx.x) * sign(det);
    tangent = normalize(tangent - n * dot(n, tangent));
    bitangent = normalize(cross(n, tangent)) * sign(dot(cross(n, tangent), bitangent));

    vec2 velocity = (texture(flowMap, texCoord).rg * 2.0 - 1.0) * water.deepColor.w;
    vec2 detailUv = texCoord * water.absorption.w;
    vec3 a = texture(waterNormalMap, detailUv - velocity * water.flow.x).xyz * 2.0 - 1.0;
    vec3 b = texture(waterNormalMap, detailUv - velocity * water.flow.y + vec2(0.37, 0.19)).xyz * 2.0 - 1.0;
    vec3 detail = mix(a, b, water.flow.z);
    return normalize(mat3(tangent, bitangent, n) * detail);
}

vec3 oceanSurfaceNormal(out float foam, out float crest) {
    vec3 tangentX = vec3(1, 0, 0);
    vec3 tangentZ = vec3(0, 0, 1);
    crest = 0;
    for (int i = 0; i < ocean.waves.length(); ++i) {
        vec4 wave = ocean.waves[i];
        float phase = wavePhase(wave, restPosition);
        float height = wave.z * sin(phase);
        vec2 lateral = -choppiness * height * normalize(wave.xy);
        vec3 derivative = vec3(lateral.x, wave.z * cos(phase), lateral.y);
        tangentX += derivative * wave.x;
        tangentZ += derivative * wave.y;
        crest += height;
    }
    float jacobian = tangentX.x * tangentZ.z - tangentX.z * tangentZ.x;
    foam = 1.0 - smoothstep(0.24, 0.60, jacobian);
    return normalize(cross(tangentZ, tangentX));
}

vec3 opaquePosition(vec2 uv, float depth) {
    vec4 hit = frame.inverseViewProjection * vec4(uv * 2.0 - 1.0, depth, 1);
    return hit.xyz / hit.w;
}

float thicknessAt(vec2 uv, vec3 ray, float depth) {
    if (depth >= 1.0) return 80.0;
    return clamp(dot(opaquePosition(uv, depth) - worldPosition, ray), 0.0, 80.0);
}

vec3 rainHash(vec2 cell) {
    vec3 n = fract(vec3(cell.xyx) * vec3(0.1031, 0.1030, 0.0973));
    n += dot(n, n.yxz + 33.33);
    return fract((n.xxy + n.yzz) * n.zyx);
}

// Height slope of the rings raindrops leave on calm water: one drop per cell of a jittered grid, each ring widening and
// fading over its life, so rings overlap without a visible grid.
vec2 rainRingSlope(vec2 position, float seconds) {
    const float spacing = 0.46;
    vec2 grid = position / spacing;
    vec2 baseCell = floor(grid - 0.5);
    vec2 slope = vec2(0);
    for (int z = 0; z < 2; ++z) {
        for (int x = 0; x < 2; ++x) {
            vec2 cell = baseCell + vec2(x, z);
            vec3 seed = rainHash(cell + 17.0);
            float age = fract(seconds * (1.29 + 0.64 * seed.x) + 7.3 * seed.z);
            vec2 delta = (grid - cell - mix(vec2(0.22), vec2(0.78), seed.xy)) * spacing;
            float radius = length(delta);
            float wave = radius - age * (0.18 + 0.043 * seed.y);
            float window = 1.0 - smoothstep(0.005, 0.041, abs(wave));
            float life = smoothstep(0.0, 0.13, age) * (1.0 - smoothstep(0.35, 0.97, age));
            slope += delta / max(0.006, radius) * (cos(wave * 225.0) * window * life);
        }
    }
    return slope * 0.21;
}

// The material SSR pass traced this surface flat from the screen prepass, and holds its reflection premultiplied by the
// confidence. Ripples bend that image: they turn the reflected ray from flat to rippled, which moves the mirrored point
// as if it lay as far beyond the surface as the eye is in front of it. The bent read stays on pixels under the water.
vec4 screenSpaceReflection(vec2 uv, vec3 flatNormal, vec3 normal, vec3 view) {
    vec4 still = texture(screenReflection, uv);
    vec3 rippled = reflect(-view, normal);
    rippled = normalize(vec3(rippled.x, max(rippled.y, 0.02), rippled.z));
    vec3 image = rippled - 2.0 * dot(rippled, flatNormal) * flatNormal;
    float reach = length(frame.cameraPosition.xyz - worldPosition);
    vec4 clip = frame.viewProjection * vec4(worldPosition + image * reach, 1.0);
    if (clip.w <= 1e-4) return still;
    vec2 bentUv = clamp(clip.xy / clip.w * 0.5 + 0.5, vec2(0), vec2(1));
    float depth = texture(opaqueDepth, bentUv).r;
    if (depth >= 1.0 || dot(opaquePosition(bentUv, depth) - worldPosition, flatNormal) > 0.0) return still;
    return texture(screenReflection, bentUv);
}

#ifdef REALISTIC_OCEAN
vec3 spectralNormal(out float foam, out float crest) {
    vec3 tangentX = vec3(1, 0, 0);
    vec3 tangentZ = vec3(0, 0, 1);
    float clearWater = 1.0;
    crest = 0.0;
    for (int cascade = 0; cascade < 3; ++cascade) {
        vec4 displacement = texture(spectralMaps, spectralUv(restPosition, cascade, 0));
        vec4 dz = texture(spectralMaps, spectralUv(restPosition, cascade, 2));
        tangentX += texture(spectralMaps, spectralUv(restPosition, cascade, 1)).xyz;
        tangentZ += dz.xyz;
        crest += displacement.y;
        clearWater *= 1.0 - displacement.w;
    }
    float jacobian = tangentX.x * tangentZ.z - tangentX.z * tangentZ.x;
    foam = max(1.0 - clearWater, 0.20 * (1.0 - smoothstep(0.15, 0.60, jacobian)));
    vec3 n = cross(tangentZ, tangentX);
    return normalize(vec3(n.x, max(n.y, 0.03), n.z));
}
#else
vec3 toonNormal() {
    vec2 slope = vec2(0);
    for (int i = 0; i < ocean.cartoon.length(); ++i) {
        vec4 wave = ocean.cartoon[i];
        slope += wave.xy * wave.z * cos(toonPhase(wave, restPosition));
    }
    return normalize(vec3(-slope.x, 1, -slope.y));
}

vec3 toonWater(vec2 uv, float depth, vec3 normal, vec3 view, vec3 light) {
    float gap = 80.0;
    if (depth < 1.0) {
        vec4 hit = frame.inverseViewProjection * vec4(uv * 2.0 - 1.0, depth, 1);
        gap = max(worldPosition.y - hit.y / hit.w, 0.0);
    }
    vec3 color = water.deepColor.rgb * vec3(0.55, 0.83, 1.35);
    if (gap < 2.2) color = water.deepColor.rgb * vec3(1.8, 1.6, 1.85);
    if (gap < 0.85) color = mix(water.deepColor.rgb, vec3(0.055, 0.57, 0.53), 0.72);
    if (gap < 0.30) color = vec3(0.17, 0.67, 0.57);
    float shine = dot(normal, normalize(light + view));
    color += vec3(0.75, 0.90, 0.95) * (step(0.973, shine) * 0.11 + step(0.991, shine) * 0.48)
        * step(0.0, light.y);
    float wobble = 0.04 * sin(dot(worldPosition.xz, vec2(2.3, 1.7)) - water.originAndTime.w * 2.8);
    float line = 1.0 - smoothstep(0.028, 0.065, abs(gap - 0.11 - wobble));
    float sweep = fract(water.originAndTime.w * 0.65);
    line = max(line, sin(sweep * PI) * (1.0 - smoothstep(0.02, 0.054, abs(gap - 0.15 - 0.45 * sweep + wobble))));
    return mix(color, vec3(0.86, 0.97, 0.94), line * 0.9);
}
#endif

void main() {
    vec3 face = cross(dFdx(worldPosition), dFdy(worldPosition));
    if (face.y < 0.0) face = -face;
    float foam = 0.0;
    float crest = 0.0;
#ifdef REALISTIC_OCEAN
    vec3 normal = spectralNormal(foam, crest);
#else
    // rippleGrid.w: 0 = open ocean, 1 = flowing or still water, 2 = ocean waves inside a shape.
    bool stylized = water.rippleGrid.w != 1.0 && water.flow.w == 2.0;
    vec3 normal = water.rippleGrid.w == 1.0 ? riverSurfaceNormal()
        : stylized ? toonNormal() : oceanSurfaceNormal(foam, crest);
#endif
    float cellSize = 1.0 / water.rippleGrid.z;
    vec2 x = vec2(cellSize, 0);
    vec2 z = x.yx;
    vec2 p = worldPosition.xz;
    vec2 slope = vec2(rippleHeight(p + x) - rippleHeight(p - x),
                      rippleHeight(p + z) - rippleHeight(p - z)) * (0.5 / cellSize);
#ifdef WEATHER_DEPTH
    float rain = water.rippleGrid.w == 1.0 && water.shore.z > 0.0 ? weatherAt(worldPosition).x : 0.0;
    if (rain > 0.0)
        slope += rainRingSlope(p, water.originAndTime.w) * rain * weatherSkyExposure(worldPosition, vec3(0, 1, 0));
#endif
    normal = normalize(normal - vec3(slope.x, 0, slope.y) * max(normal.y, 0.0));

    vec3 view = viewDirectionFrom(worldPosition);
    // The camera is in this water and sees the surface from below.
    if (water.view.x > 0.0 && debugView == 0 && dot(face, view) < 0.0) {
        outColor = vec4(undersideColor(-normal * sign(normal.y), view, normalize(-frame.sunDirection.xyz), foam), 1);
        return;
    }
    if (dot(normal, view) < 0.0) normal = -normal;
    if (debugView != 0) {
        float roughness = water.rippleGrid.w == 1.0 ? water.shore.w : 0.1;
        vec3 surface = lightSurface(worldPosition, normal, vec3(0, 1, 0), water.deepColor.rgb, 0.0, roughness, 1.0);
        outColor = vec4(applySurfaceAtmosphere(surface, worldPosition), 1);
        return;
    }
    vec3 light = normalize(-frame.sunDirection.xyz);
    vec2 uv = gl_FragCoord.xy / frame.lightView.xy;
    float depth = texture(opaqueDepth, uv).r;
#ifndef REALISTIC_OCEAN
    if (stylized) {
        vec3 highlights = waterPointHighlights(worldPosition, normal, view, 0.2, true);
        outColor = vec4(toonWater(uv, depth, normal, view, light) * mix(0.6, 1.0, cloudShadow(worldPosition)) + highlights, 1);
        return;
    }
    bool shaped = water.rippleGrid.w == 1.0;
    float roughness = shaped ? water.shore.w : mix(0.16, 0.42, foam);
#else
    float roughness = mix(0.10, 0.48, foam);
#endif
    float fresnel = 0.0204 + 0.9796 * pow(1.0 - clamp(dot(normal, view), 0.0, 1.0), 5.0);
    vec3 mirrored = reflect(-view, normal);
    vec3 reflected = reflectedSurroundings(worldPosition, mirrored, roughness);
    float sun = cloudShadow(worldPosition);
#ifndef REALISTIC_OCEAN
    vec2 pixelUv = uv;
    if (shaped) {
        sun = sunVisibility(worldPosition, normal, (frame.viewProjection * vec4(worldPosition, 1.0)).w);
        if (water.shore.y > 0.0 && frame.screenSpace.y > 0.0) {
            vec4 scene = screenSpaceReflection(pixelUv,
                dot(riverNormal, riverNormal) > 1e-6 ? normalize(riverNormal) : vec3(0, 1, 0), normal, view);
            reflected = reflected * (1.0 - scene.a) + scene.rgb;
        }
    }
#endif
    float thickness = thicknessAt(uv, -view, depth);
    vec4 distorted = frame.viewProjection * vec4(worldPosition + vec3(normal.x, 0, normal.z)
                        * (0.30 * smoothstep(0.0, 2.0, thickness)), 1.0);
    vec2 refractedUv = distorted.xy / max(distorted.w, 1e-5) * 0.5 + 0.5;
    if (all(greaterThan(refractedUv, vec2(0))) && all(lessThan(refractedUv, vec2(1)))) {
        float refractedDepth = texture(opaqueDepth, refractedUv).r;
        vec4 hit = frame.inverseViewProjection * vec4(refractedUv * 2.0 - 1.0, refractedDepth, 1);
        // Reject displaced samples above the local water plane or in front of the surface.
        if (refractedDepth > gl_FragCoord.z
            && (refractedDepth >= 1.0 || dot(hit.xyz / hit.w - worldPosition, normal) < 0.0)) {
            uv = refractedUv;
            thickness = thicknessAt(uv, -view, refractedDepth);
        }
    }

    vec3 transmission = exp(-max(water.absorption.rgb, vec3(0)) * thickness);
    vec3 deepRadiance = water.deepColor.rgb;
    // The colour of open water stands for light it scatters, most of it the sun's.
#ifndef REALISTIC_OCEAN
    if (!shaped)
#endif
        deepRadiance *= mix(0.55, 1.0, sun);
#ifndef REALISTIC_OCEAN
    if (shaped && frame.physicalSun.w > 0.0) {
        // DeepColor describes the scattered tint. Under a physical sky it must receive light
        // before it can replace the absorbed scene color. Specular reflections are already lit.
        vec3 surfaceUp = dot(riverNormal, riverNormal) > 1e-6 ? normalize(riverNormal) : vec3(0, 1, 0);
        vec3 sky = texture(irradianceMap, surfaceUp).rgb;
        vec3 direct = sunLight() * (sun * max(dot(surfaceUp, light), 0.0) / PI);
        deepRadiance *= sky + direct;
    }
#endif
    vec3 refracted = mix(deepRadiance, texture(opaqueColor, uv).rgb, transmission);
    vec3 color = mix(refracted, reflected, fresnel);
    color += sunLight() * sun * waterSpecular(normal, view, light, roughness);
    color += waterPointHighlights(worldPosition, normal, view, roughness, false);

#ifdef REALISTIC_OCEAN
    float crestHeight = smoothstep(0.12, 0.85, crest);
    float forwardScatter = pow(max(dot(light, -view), 0.0), 5.0) * (0.25 + 0.75 * max(light.y, 0.0));
    vec3 scatter = mix(water.deepColor.rgb, vec3(0.06, 0.46, 0.36), 0.55);
    color += (1.0 - fresnel) * crestHeight * forwardScatter * scatter * (0.55 + 0.2 * sunLight());
#else
    float backlight = pow(max(dot(light, -view), 0.0), 3.0) * max(light.y, 0.0);
    color += (1.0 - fresnel) * smoothstep(0.25, 1.5, crest) * backlight
        * water.deepColor.rgb * (0.55 + 0.2 * sunLight());
#endif
    vec3 foamLight = 0.52 * frame.skyHorizon.rgb + 0.25
        + 0.17 * sunLight() * cloudShadow(worldPosition) * max(dot(normal, light), 0.0);
    color = mix(color, vec3(0.80, 0.91, 0.94) * foamLight, foam * 0.85);
#ifdef REALISTIC_OCEAN
    color = applySurfaceAtmosphere(color, worldPosition);
    float distanceToEye = length(frame.cameraPosition.xyz - worldPosition);
    float haze = 1.0 - exp(-distanceToEye / 520.0);
    vec3 horizon = frame.skyHorizon.rgb;
    if (depth >= 1.0) horizon = texture(opaqueColor, gl_FragCoord.xy / frame.lightView.xy).rgb;
    float grazing = 1.0 - smoothstep(0.002, 0.055, abs(view.y));
    color = mix(color, horizon, max(0.65 * haze, smoothstep(45.0, 520.0, distanceToEye) * grazing));
#else
    // Thin water at the edge lets the ground beneath show through, so the waterline follows the level.
    if (shaped && water.shore.x > 0.0 && depth < 1.0) {
        float gap = worldPosition.y - opaquePosition(pixelUv, depth).y;
        color = mix(texture(opaqueColor, pixelUv).rgb, color, smoothstep(0.0, water.shore.x, gap));
    }
#endif
    outColor = vec4(color, 1);
}
