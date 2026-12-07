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

// Finds what the opaque scene shows along a reflected ray: walks it across the screen in strides of a few pixels
// through the opaque depth snapshot (NDC depth and 1/w are affine along the projected line) and refines the first
// crossing. Returns the distance to it and a confidence that fades towards the screen edges and the end of the ray.
// A ray that ends over sky pixels returns its full length; rays that leave the screen or pass behind everything return
// zero confidence, and the caller keeps the sky map.
vec2 traceOpaqueReflection(vec3 origin, vec3 direction) {
    const float reach = 40.0;
    vec4 start = frame.viewProjection * vec4(origin, 1.0);
    float rayLength = reach;
    vec4 end = frame.viewProjection * vec4(origin + direction * rayLength, 1.0);
    if (end.w < 0.05) {
        rayLength *= (start.w - 0.05) / (start.w - end.w);
        end = frame.viewProjection * vec4(origin + direction * rayLength, 1.0);
    }
    vec3 a = vec3(start.xy / start.w * 0.5 + 0.5, start.z / start.w);
    vec3 b = vec3(end.xy / end.w * 0.5 + 0.5, end.z / end.w);
    vec2 inverseW = vec2(1.0 / start.w, 1.0 / end.w);
    vec3 delta = b - a;
    float last = 1.0;
    for (int axis = 0; axis < 2; ++axis) {
        if (delta[axis] > 1e-6) last = min(last, (1.0 - a[axis]) / delta[axis]);
        else if (delta[axis] < -1e-6) last = min(last, -a[axis] / delta[axis]);
    }
    float pixels = length(delta.xy * last * frame.lightView.xy);
    int steps = clamp(int(pixels / 3.0), 4, 128);
    float stride = last / float(steps);
    for (int i = 1; i <= steps; ++i) {
        float t = float(i) * stride;
        vec3 ray = a + delta * t;
        if (ray.z >= 1.0) break;
        float scene = texture(opaqueDepth, ray.xy).r;
        if (scene >= 1.0 || ray.z <= scene) continue;
        // Refine the crossing first, so neighbouring pixels test the same point for thickness.
        float near = t - stride;
        float far = t;
        for (int j = 0; j < 5; ++j) {
            float middle = 0.5 * (near + far);
            vec3 m = a + delta * middle;
            if (m.z > texture(opaqueDepth, m.xy).r) far = middle;
            else near = middle;
        }
        vec3 crossing = a + delta * far;
        float rayW = 1.0 / mix(inverseW.x, inverseW.y, far);
        float sceneW = (frame.viewProjection * vec4(opaquePosition(crossing.xy, texture(opaqueDepth, crossing.xy).r), 1.0)).w;
        // Past the thickness the ray passed behind the surface; fade the hit out instead of cutting it.
        float thickness = 0.8 + 0.06 * rayW;
        float solid = 1.0 - smoothstep(thickness, 2.5 * thickness, rayW - sceneW);
        if (solid <= 0.0) continue;
        vec2 uv = crossing.xy;
        vec2 edge = min(uv, 1.0 - uv);
        float travelled = distance(origin, opaquePosition(uv, texture(opaqueDepth, uv).r));
        // Long screen-space walks through foliage are unreliable, so they hand over to the sky.
        float screenTravel = length(delta.xy * far);
        float confidence = solid * smoothstep(0.0, 0.05, min(edge.x, edge.y)) * (1.0 - smoothstep(0.7, 1.0, travelled / reach))
            * (1.0 - smoothstep(0.5, 0.9, screenTravel));
        return vec2(travelled, confidence);
    }
    // A ray that ends over the sky on screen reflects that sky, as seen through the scene's fog.
    vec2 uv = (a + delta * last).xy;
    if (texture(opaqueDepth, uv).r < 1.0) return vec2(0);
    vec2 edge = min(uv, 1.0 - uv);
    return vec2(rayLength, smoothstep(0.0, 0.05, min(edge.x, edge.y)));
}

// The opaque scene mirrored by the rippled surface: the flat surface's reflection gives the distance to the mirrored
// object, and the rippled ray is read at that distance, so ripples bend the image without breaking it up. Eight taps on
// a disc that widens with the distance soften it as roughness and the water's motion would.
vec4 mirroredOpaque(vec3 flatNormal, vec3 normal, vec3 view, float roughness) {
    vec2 hit = traceOpaqueReflection(worldPosition, reflect(-view, flatNormal));
    if (hit.y <= 0.0) return vec4(0);
    vec3 rippled = reflect(-view, normal);
    vec4 clip = frame.viewProjection * vec4(worldPosition + normalize(vec3(rippled.x, max(rippled.y, 0.02), rippled.z)) * hit.x, 1.0);
    if (clip.w <= 1e-4) return vec4(0);
    vec2 uv = clamp(clip.xy / clip.w * 0.5 + 0.5, vec2(0), vec2(1));
    vec2 radius = (1.0 + min(hit.x, 20.0) * (0.25 + 2.0 * roughness)) / frame.lightView.xy;
    vec3 color = vec3(0);
    for (int i = 0; i < 8; ++i) {
        float angle = float(i) * 2.39996 + 0.4;
        color += texture(opaqueColor, uv + vec2(cos(angle), sin(angle)) * sqrt((float(i) + 0.5) / 8.0) * radius).rgb;
    }
    return vec4(color / 8.0, hit.y);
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
    if (water.rippleGrid.w == 1.0 && water.shore.z > 0.0 && frame.weather.x > 0.0)
        slope += rainRingSlope(p, water.originAndTime.w) * frame.weather.x * weatherSkyExposure(worldPosition, 0.08);
#endif
    normal = normalize(normal - vec3(slope.x, 0, slope.y) * max(normal.y, 0.0));

    vec3 view = normalize(frame.cameraPosition.xyz - worldPosition);
    if (dot(normal, view) < 0.0) normal = -normal;
    vec3 light = normalize(-frame.sunDirection.xyz);
    vec2 uv = gl_FragCoord.xy / frame.lightView.xy;
    float depth = texture(opaqueDepth, uv).r;
#ifndef REALISTIC_OCEAN
    if (stylized) {
        vec3 highlights = waterPointHighlights(worldPosition, normal, view, 0.2, true);
        outColor = vec4(toonWater(uv, depth, normal, view, light) + highlights, 1);
        return;
    }
    bool shaped = water.rippleGrid.w == 1.0;
    float roughness = shaped ? water.shore.w : mix(0.16, 0.42, foam);
#else
    float roughness = mix(0.10, 0.48, foam);
#endif
    float fresnel = 0.0204 + 0.9796 * pow(1.0 - clamp(dot(normal, view), 0.0, 1.0), 5.0);
    float lastMip = float(textureQueryLevels(prefilteredMap) - 1);
    vec3 mirrored = reflect(-view, normal);
    vec3 reflected = textureLod(prefilteredMap, mirrored, roughness * lastMip).rgb;
    float sun = 1.0;
#ifndef REALISTIC_OCEAN
    vec2 pixelUv = uv;
    if (shaped) {
        sun = sunVisibility(worldPosition, normal, (frame.viewProjection * vec4(worldPosition, 1.0)).w);
        if (water.shore.y > 0.0 && frame.screenSpace.y > 0.0) {
            vec4 scene = mirroredOpaque(dot(riverNormal, riverNormal) > 1e-6 ? normalize(riverNormal) : vec3(0, 1, 0), normal, view, roughness);
            reflected = mix(reflected, scene.rgb, scene.a);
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
    vec3 refracted = mix(water.deepColor.rgb, texture(opaqueColor, uv).rgb, transmission);
    vec3 color = mix(refracted, reflected, fresnel);
    color += frame.sunColor.rgb * sun * waterSpecular(normal, view, light, roughness);
    color += waterPointHighlights(worldPosition, normal, view, roughness, false);

#ifdef REALISTIC_OCEAN
    float crestHeight = smoothstep(0.12, 0.85, crest);
    float forwardScatter = pow(max(dot(light, -view), 0.0), 5.0) * (0.25 + 0.75 * max(light.y, 0.0));
    vec3 scatter = mix(water.deepColor.rgb, vec3(0.06, 0.46, 0.36), 0.55);
    color += (1.0 - fresnel) * crestHeight * forwardScatter * scatter * (0.55 + 0.2 * frame.sunColor.rgb);
#else
    float backlight = pow(max(dot(light, -view), 0.0), 3.0) * max(light.y, 0.0);
    color += (1.0 - fresnel) * smoothstep(0.25, 1.5, crest) * backlight
        * water.deepColor.rgb * (0.55 + 0.2 * frame.sunColor.rgb);
#endif
    vec3 foamLight = 0.52 * frame.skyHorizon.rgb + 0.25
        + 0.17 * frame.sunColor.rgb * max(dot(normal, light), 0.0);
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
