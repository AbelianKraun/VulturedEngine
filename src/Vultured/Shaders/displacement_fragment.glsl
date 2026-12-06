layout(location = 0) in vec3 basePosition;
layout(location = 1) in vec3 baseNormal;
layout(location = 2) in vec2 baseUv;
layout(location = 5) flat in int instanceIndex;
layout(set = 1, binding = 16) uniform sampler2D heightTexture;

vec3 reliefPosition;
vec3 reliefNormal;
vec2 reliefUv;
vec2 reliefUvDx, reliefUvDy;
float reliefSunVisibility = 1.0;
vec3 reliefPreviousOffset = vec3(0.0);

float heightAt(vec2 uv, vec2 dx, vec2 dy) {
    return textureGrad(heightTexture, uv, dx, dy).r;
}

void evaluateDisplacement() {
    reliefPosition = basePosition;
    reliefNormal = normalize(baseNormal);
    reliefUv = baseUv;
#ifdef DISPLACEMENT_DEPTH
    gl_FragDepth = gl_FragCoord.z;
#endif

    vec3 dpdx = dFdx(basePosition);
    vec3 dpdy = dFdy(basePosition);
    vec2 dx = dFdx(baseUv);
    vec2 dy = dFdy(baseUv);
    reliefUvDx = dx;
    reliefUvDy = dy;
    ObjectData instance = objects.data[instanceIndex];
    vec4 settings = instance.displacement;
    if (settings.w == 3.0) {
        vec3 face = cross(dpdx, dpdy);
        if (dot(face, face) > 1e-16)
            reliefNormal = normalize(face) * (dot(face, reliefNormal) < 0.0 ? -1.0 : 1.0);
        return;
    }
    vec3 n = gl_FrontFacing ? reliefNormal : -reliefNormal;

    // Convert world displacement to UV using the local UV Jacobian. This accounts for tiling,
    // mirrored UVs and non-uniform scale without treating a metre as a fixed fraction of a tile.
    vec3 dualX = cross(dpdy, n);
    vec3 dualY = cross(n, dpdx);
    float uvJacobian = dot(dpdx, dualX);
    if (abs(uvJacobian) < 1e-12 || abs(dx.x * dy.y - dx.y * dy.x) < 1e-12) return;
    vec3 gradU = (dualX * dx.x + dualY * dy.x) / uvJacobian;
    vec3 gradV = (dualX * dx.y + dualY * dy.y) / uvJacobian;

    vec3 viewDelta = frame.cameraPosition.xyz - basePosition;
    float distanceToView = length(viewDelta);
    float strength = 1.0 - smoothstep(25.0, 40.0, distanceToView);
    if (strength <= 0.0) return;
    vec3 viewRay = normalize(viewDelta);
    vec3 clipW = vec3(frame.viewProjection[0].w, frame.viewProjection[1].w, frame.viewProjection[2].w);
    if (dot(clipW, clipW) == 0.0) viewRay = -normalize(frame.inverseViewProjection[2].xyz);
    float cosine = dot(n, viewRay);
    // Fade unreliable tangent rays out instead of displacing them an unbounded distance.
    strength *= smoothstep(0.025, 0.12, cosine);
    float scale = settings.x * strength;
    if (scale <= 0.0) return;
    vec2 viewSlope = vec2(dot(gradU, viewRay), dot(gradV, viewRay)) / cosine * scale;
    float top = 1.0 - settings.y;
    float simpleDepth = 1.0 - heightAt(baseUv, dx, dy);
    float pomWeight = 1.0 - smoothstep(12.0, 25.0, distanceToView);
    float hit = simpleDepth;
    if (pomWeight > 0.0) {
        int steps = int(ceil(mix(32.0, 8.0, clamp(cosine, 0.0, 1.0))));
        float stepSize = 1.0 / float(steps);
        vec2 start = baseUv + viewSlope * top;
        float before = 1.0 - heightAt(start, dx, dy);
        float depth = 0.0;
        for (int i = 1; i <= steps && before > 0.0; ++i) {
            depth = float(i) * stepSize;
            float after = 1.0 - heightAt(start - viewSlope * depth, dx, dy) - depth;
            if (after <= 0.0 || i == steps) {
                depth -= stepSize * (1.0 - clamp(before / max(before - after, 1e-6), 0.0, 1.0));
                break;
            }
            before = after;
        }
        hit = mix(simpleDepth, depth, pomWeight);
#ifndef SCREEN_PREPASS
        vec3 sun = normalize(-frame.sunDirection.xyz);
        float lightCosine = dot(n, sun);
        if (lightCosine > 0.02 && depth > 0.02) {
            vec2 sunSlope = vec2(dot(gradU, sun), dot(gradV, sun)) * scale / lightCosine;
            vec2 hitUv = start - viewSlope * depth;
            float blocker = 0.0;
            for (int i = 1; i <= 12; ++i) {
                float rise = depth * float(i) / 12.0;
                float sampleDepth = 1.0 - heightAt(hitUv + sunSlope * rise, dx, dy);
                blocker = max(blocker, depth - rise - sampleDepth - 0.025);
            }
            reliefSunVisibility = 1.0 - smoothstep(0.0, 0.12, blocker) * pomWeight * strength;
        }
#endif
    }
    reliefUv = baseUv + viewSlope * (top - hit);
#ifdef DISPLACEMENT_DEPTH
    // Move along the view ray so the projected XY remains at the rasterized sample.
    vec3 offset = viewRay * (scale * (top - hit) / cosine);
    vec4 clip = frame.viewProjection * vec4(basePosition + offset, 1.0);
    if (clip.w > 1e-5) {
        reliefPosition += offset;
        gl_FragDepth = clamp(clip.z / clip.w, 0.0, 1.0);
#ifdef SCREEN_PREPASS
        mat3 linear = mat3(instance.model);
        if (abs(determinant(linear)) > 1e-12 && instance.previousDisplacement.w == 2.0) {
            vec4 previous = instance.previousDisplacement;
            vec3 localOffset = inverse(linear) * (offset + n * strength
                * ((1.0 - previous.y - hit) * previous.x - (top - hit) * settings.x));
            reliefPreviousOffset = mat3(instance.previousModel) * localOffset;
        }
#endif
    }
#endif
}

#define surfacePosition reliefPosition
#define surfaceGeometricNormal reliefNormal
#define surfaceUv reliefUv
#define RELIEF_SUN_VISIBILITY reliefSunVisibility

#define SAMPLE_SURFACE(map) textureGrad(map, reliefUv, reliefUvDx, reliefUvDy)
