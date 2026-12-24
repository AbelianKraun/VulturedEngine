// The picture of a camera in the water, drawn over the finished scene: the water between the eye and what it sees, the
// sun's shafts, specks, sway, and the waterline of a camera that is half in. Include common.glsl, water.glsl,
// water_waves.glsl, surface_lighting.glsl and underwater.glsl first.
layout(location = 0) in vec2 screenUv;
layout(location = 0) out vec4 outColor;

layout(set = 1, binding = 0) uniform sampler2D sceneColor;
layout(set = 0, binding = 13) uniform sampler2D finalDepth; // With the water surface.

// The surface over an XZ point as the vertex shader draws it.
float drawnHeight(vec2 xz) {
    if (water.rippleGrid.w != 0.0) {
        vec3 p = vec3(xz.x, stillLevel(xz), xz.y);
        if (water.rippleGrid.w == 2.0) addOceanWaves(p, xz, false);
        return p.y + rippleHeight(xz);
    }
    // The open ocean sways sideways: find the place at rest, then the triangle of the half-metre grid it lies in.
    vec2 rest = xz;
    for (int i = 0; i < 4; i++) {
        vec3 moved = vec3(rest.x, 0.0, rest.y);
        addOceanWaves(moved, rest, true);
        rest += xz - moved.xz;
    }
    const float spacing = 0.5;
    vec2 cell = floor(rest / spacing) * spacing;
    vec3 corners[4]; // (0,0) (0,1) (1,0) (1,1)
    for (int i = 0; i < 4; i++) {
        vec2 corner = cell + spacing * vec2(i >> 1, i & 1);
        corners[i] = vec3(corner.x, water.originAndTime.z, corner.y);
        addOceanWaves(corners[i], corner, true);
        corners[i].y += rippleHeight(corners[i].xz);
    }
    vec2 diagonal = corners[2].xz - corners[1].xz;
    vec2 aside = xz - corners[1].xz;
    vec2 first = corners[0].xz - corners[1].xz;
    bool lower = (diagonal.x * aside.y - diagonal.y * aside.x) * (diagonal.x * first.y - diagonal.y * first.x) >= 0.0;
    vec3 a = lower ? corners[0] : corners[3];
    vec2 ab = corners[1].xz - a.xz, ac = corners[2].xz - a.xz, ap = xz - a.xz;
    float area = ab.x * ac.y - ab.y * ac.x;
    float u = (ap.x * ac.y - ap.y * ac.x) / area;
    float v = (ab.x * ap.y - ab.y * ap.x) / area;
    return a.y + u * (corners[1].y - a.y) + v * (corners[2].y - a.y);
}

// How far a ray from inside goes before it leaves the outline.
float outlineExit(vec3 origin, vec3 direction) {
    CausticWater around = frame.underwater.waters[0];
    if (around.center.w == 0.0) return 1e6;
    vec2 offset = origin.xz - around.center.xz;
    vec2 p = vec2(dot(around.axes.xy, offset), dot(around.axes.zw, offset));
    vec2 d = vec2(dot(around.axes.xy, direction.xz), dot(around.axes.zw, direction.xz));
    if (around.center.w == 2.0) {
        float a = dot(d, d), b = dot(p, d), c = dot(p, p) - 1.0;
        return a < 1e-10 ? 1e6 : max((-b + sqrt(max(b * b - a * c, 0.0))) / a, 0.0);
    }
    d = mix(d, vec2(1e-6), lessThan(abs(d), vec2(1e-6)));
    vec2 exits = max((1.0 - p) / d, (-1.0 - p) / d);
    return max(min(exits.x, exits.y), 0.0);
}

float hash13(vec3 p) {
    p = fract(p * 0.1031);
    p += dot(p, p.zyx + 31.32);
    return fract((p.x + p.y) * p.z);
}

float interleavedNoise(vec2 pixel) { return fract(52.9829189 * fract(dot(pixel, vec2(0.06711056, 0.00583715)))); }

float shaftShadow(vec3 position) {
    float viewDepth = (frame.viewProjection * vec4(position, 1.0)).w;
    if (viewDepth >= frame.cascadeSplits.w) return 1.0;
    int cascade = shadowCascade(viewDepth);
    vec4 clip = frame.lightViewProjection[cascade] * vec4(position, 1.0);
    vec3 ndc = clip.xyz / clip.w;
    return ndc.z > 1.0 ? 1.0 : textureGrad(shadowMap, vec4(ndc.xy * 0.5 + 0.5, float(cascade), ndc.z), vec2(0.0), vec2(0.0));
}

// Sunlight gathered by the waves on its way down. Each step reads how bright the surface is where its light came in, from
// a few of the waves that also draw the caustics.
vec3 sunShafts(vec3 origin, vec3 direction, float length) {
    vec3 sun = sunInWater();
    if (-frame.sunDirection.y <= 0.02) return vec3(0.0);
    const int steps = 16;
    float reach = min(length, 28.0);
    float jitter = interleavedNoise(gl_FragCoord.xy);
    vec3 sum = vec3(0.0);
    float walked = 0.0;
    for (int i = 0; i < steps; i++) {
        float t = (float(i) + jitter) / float(steps);
        t *= t * reach;
        float stride = (2.0 * float(i) + 1.0) / float(steps * steps) * reach;
        vec3 p = origin + direction * t;
        float depth = depthUnder(p);
        vec2 entry = p.xz + sun.xz * (depth / sun.y);
        float gathered = 0.0;
        for (int j = 0; j < 4; j++) {
            vec4 wave = frame.underwater.waters[0].waves[j];
            gathered += sin(dot(wave.xy, entry) * 0.6 + wave.w * (j < 2 ? 1.0 : -1.0));
        }
        gathered = clamp(gathered * 0.25 + 0.42, 0.0, 1.0);
        gathered *= gathered * gathered * 3.0;
        if (gathered > 0.01 && causticInside(frame.underwater.waters[0], entry))
            sum += exp(-water.medium.rgb * t) * daylightLeft(depth / sun.y) * (gathered * shaftShadow(p) * stride);
    }
    float forward = 0.12 + 0.88 * pow(max(dot(direction, sun), 0.0), 5.0);
    return sunLight() * water.deepColor.rgb * water.medium.rgb * sum * (3.0 * forward * water.view.y);
}

// Specks that hang in the water and drift: at most one in each cell of a world grid along the ray. Returns their light
// before the water in front, and how much of the background they hide.
vec4 specks(vec3 origin, vec3 direction, float length) {
    const float size = 0.35;
    float time = water.originAndTime.w;
    origin -= vec3(0.05, 0.012, 0.03) * time;
    vec3 start = origin / size;
    vec3 cell = floor(start);
    vec3 safe = mix(direction, vec3(1e-5), lessThan(abs(direction), vec3(1e-5)));
    vec3 toNext = size / abs(safe);
    vec3 side = (step(vec3(0.0), safe) - fract(start)) * sign(safe) * toNext;
    vec4 sum = vec4(0.0);
    float pixel = 1.6 / frame.lightView.y; // Radius of about one pixel at one metre.
    for (int i = 0; i < 18; i++) {
        float seed = hash13(cell);
        if (seed < water.view.w * 0.55) {
            vec3 place = vec3(hash13(cell + 7.1), hash13(cell + 13.7), hash13(cell + 29.3));
            place = 0.2 + 0.6 * place + 0.12 * sin(time * (0.3 + 0.4 * place.yzx) + 40.0 * place.zxy);
            vec3 center = (cell + place) * size - origin;
            float along = dot(center, direction);
            if (along > 0.15 && along < min(length, 5.0)) {
                float radius = mix(0.0006, 0.0022, fract(seed * 91.7));
                float drawn = max(radius, pixel * along); // Never thinner than a pixel, but fainter.
                float off = distance(center, direction * along);
                float cover = (1.0 - smoothstep(0.35 * drawn, drawn, off)) * (radius * radius) / (drawn * drawn);
                cover *= smoothstep(0.15, 0.5, along) * (1.0 - smoothstep(3.0, 5.0, along)) * 0.7;
                sum += vec4(exp(-water.medium.rgb * along), 1.0) * cover;
            }
        }
        float next = min(side.x, min(side.y, side.z));
        if (next > min(length, 5.0)) break;
        vec3 move = step(side, vec3(next));
        side += move * toNext;
        cell += move * sign(safe);
    }
    return min(sum, vec4(1.0));
}

void main() {
    vec2 uv = gl_FragCoord.xy / frame.lightView.xy;
    vec3 scene = textureLod(sceneColor, uv, 0.0).rgb;
    vec3 near = worldAt(uv, 0.0);
    float cover = 1.0; // How much of the pixel is under water.
    float pixels = 1e4; // Pixels below the waterline.
    if (water.view.x == 1.0) {
        float under = drawnHeight(near.xz) - near.y;
        pixels = clamp(under / max(fwidth(under), 1e-7), -1e4, 1e4);
        cover = clamp(pixels + 0.5, 0.0, 1.0);
    }
    // Water climbs the lens a little: a band that bends the picture and has a bright and a dark edge.
    float band = 0.007 * frame.lightView.y;
    float climb = pixels > -band && pixels < band ? cos(pixels / band * 1.5707963) : 0.0;
    if (cover <= 0.0 && climb <= 0.0) {
        outColor = vec4(scene, 1.0);
        return;
    }

    float time = water.originAndTime.w;
    vec2 sway = vec2(sin(uv.y * 17.0 + time * 1.7) + 0.5 * sin(uv.y * 41.0 - uv.x * 9.0 + time * 2.6),
                     sin(uv.x * 15.0 + time * 1.4) + 0.5 * sin(uv.x * 37.0 + uv.y * 11.0 - time * 2.3));
    vec2 seen = uv + sway * (0.0028 * water.view.z * clamp(pixels / 60.0, 0.0, 1.0));
    seen = clamp(seen, 0.5 / frame.lightView.xy, 1.0 - 0.5 / frame.lightView.xy);

    float depth = textureLod(finalDepth, seen, 0.0).r;
    vec3 origin = worldAt(seen, 0.0);
    vec3 hit = worldAt(seen, min(depth, 0.999999));
    vec3 direction = normalize(hit - origin);
    float length = depth >= 1.0 ? 1e5 : distance(hit, origin);
    float leaves = outlineExit(origin, direction);
    if (depth >= 1.0 && direction.y > 1e-4) leaves = min(leaves, depthUnder(origin) / direction.y);
    float hitDepth = depth >= 1.0 || leaves < length ? 0.0 : depthUnder(hit);
    length = min(length, leaves);

    vec3 color = throughWater(textureLod(sceneColor, seen, 0.0).rgb, origin, direction, length, hitDepth);
    if (water.view.y > 0.0) color += sunShafts(origin, direction, length);
    if (water.view.w > 0.0) {
        vec4 drift = specks(origin, direction, length);
        vec3 daylight = texture(irradianceMap, vec3(0, 1, 0)).rgb + sunLight() * (max(-frame.sunDirection.y, 0.0) / 3.14159265);
        color = color * (1.0 - drift.a) + drift.rgb * daylight * daylightLeft(depthUnder(origin)) * 0.45;
    }

    if (climb > 0.0) {
        vec3 bent = textureLod(sceneColor, clamp(uv + vec2(0.0, -climb * 0.03), 0.0, 1.0), 0.0).rgb;
        float edge = pixels / band;
        vec3 lens = mix(bent, color, 0.45) * mix(1.15, 0.55, smoothstep(-1.0, 1.0, edge));
        outColor = vec4(mix(mix(scene, color, cover), lens, climb * 0.85), 1.0);
        return;
    }
    outColor = vec4(mix(scene, color, cover), 1.0);
}
