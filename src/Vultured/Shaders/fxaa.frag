#version 450

// Fast approximate antialiasing on the tone-mapped picture, after the idea in Lottes' FXAA white paper:
// find edges by local contrast in luma, work out which way they run, search along them for their ends,
// and shift the sample across the edge in proportion to where the pixel sits along it.

layout(location = 0) in vec2 uv;
layout(location = 0) out vec4 outColor;

layout(set = 0, binding = 0) uniform sampler2D source;
layout(push_constant) uniform Params {
    vec4 values; // xy = size of one texel in uv
} params;

const float EdgeThreshold = 0.125;     // Skip pixels whose local contrast is below this share of the brightest neighbour.
const float EdgeThresholdMin = 0.0312; // ...or below this absolute contrast, so dark areas are left alone.
const float SubpixelQuality = 0.75;    // How much thin features and isolated pixels are blended.
const int SearchSteps = 12;
const float SearchStep[SearchSteps] = float[](1.0, 1.0, 1.0, 1.0, 1.0, 1.5, 2.0, 2.0, 2.0, 2.0, 4.0, 8.0);

// The source is read as linear light; the square root approximates the perceptual brightness the eye sees edges in.
float lumaOf(vec3 c) {
    return sqrt(max(dot(c, vec3(0.299, 0.587, 0.114)), 0.0));
}

float luma(vec2 at) {
    return lumaOf(texture(source, at).rgb);
}

void main() {
    vec2 px = params.values.xy;
    vec3 centerColor = texture(source, uv).rgb;
    float lM = lumaOf(centerColor);
    float lN = luma(uv + vec2(0.0, -px.y));
    float lS = luma(uv + vec2(0.0, px.y));
    float lW = luma(uv + vec2(-px.x, 0.0));
    float lE = luma(uv + vec2(px.x, 0.0));

    float lMax = max(lM, max(max(lN, lS), max(lW, lE)));
    float lMin = min(lM, min(min(lN, lS), min(lW, lE)));
    float range = lMax - lMin;
    if (range < max(EdgeThresholdMin, lMax * EdgeThreshold)) {
        outColor = vec4(centerColor, 1.0);
        return;
    }

    float lNW = luma(uv + vec2(-px.x, -px.y));
    float lNE = luma(uv + vec2(px.x, -px.y));
    float lSW = luma(uv + vec2(-px.x, px.y));
    float lSE = luma(uv + vec2(px.x, px.y));

    // Which way does the edge run? Compare the luma change across rows with the change across columns.
    float edgeH = abs(lNW + lNE - 2.0 * lN) + 2.0 * abs(lW + lE - 2.0 * lM) + abs(lSW + lSE - 2.0 * lS);
    float edgeV = abs(lNW + lSW - 2.0 * lW) + 2.0 * abs(lN + lS - 2.0 * lM) + abs(lNE + lSE - 2.0 * lE);
    bool horizontal = edgeH >= edgeV;

    // The two neighbours across the edge: the edge lies on the side that contrasts more with this pixel.
    float l1 = horizontal ? lN : lW;
    float l2 = horizontal ? lS : lE;
    float g1 = abs(l1 - lM);
    float g2 = abs(l2 - lM);
    bool firstSide = g1 >= g2;
    float gradient = 0.25 * max(g1, g2);
    float lEdge = 0.5 * ((firstSide ? l1 : l2) + lM);
    float across = horizontal ? px.y : px.x;
    if (firstSide) across = -across;

    vec2 edgeUv = uv;
    if (horizontal) edgeUv.y += 0.5 * across; else edgeUv.x += 0.5 * across;

    // Walk both ways along the edge until the luma stops matching it, which marks where the edge ends.
    vec2 along = horizontal ? vec2(px.x, 0.0) : vec2(0.0, px.y);
    vec2 uvA = edgeUv - along;
    vec2 uvB = edgeUv + along;
    float dA = luma(uvA) - lEdge;
    float dB = luma(uvB) - lEdge;
    bool doneA = abs(dA) >= gradient;
    bool doneB = abs(dB) >= gradient;
    for (int i = 1; i < SearchSteps && !(doneA && doneB); i++) {
        if (!doneA) {
            uvA -= along * SearchStep[i];
            dA = luma(uvA) - lEdge;
            doneA = abs(dA) >= gradient;
        }
        if (!doneB) {
            uvB += along * SearchStep[i];
            dB = luma(uvB) - lEdge;
            doneB = abs(dB) >= gradient;
        }
    }

    float distA = horizontal ? uv.x - uvA.x : uv.y - uvA.y;
    float distB = horizontal ? uvB.x - uv.x : uvB.y - uv.y;
    bool nearA = distA < distB;
    float distNear = min(distA, distB);
    float edgeLength = distA + distB;
    float offset = 0.5 - distNear / edgeLength;

    // Only move when the near end of the edge bends the same way as this pixel's contrast; otherwise the pixel already sits on the right side.
    bool centerDarker = lM < lEdge;
    bool endVaries = (nearA ? dA : dB) < 0.0;
    float edgeOffset = endVaries != centerDarker ? offset : 0.0;

    // Thin lines and isolated pixels have no clean edge: blend them toward their neighbourhood average.
    float lAverage = (2.0 * (lN + lS + lW + lE) + lNW + lNE + lSW + lSE) / 12.0;
    float sub = smoothstep(0.0, 1.0, clamp(abs(lAverage - lM) / range, 0.0, 1.0));
    float subpixelOffset = sub * sub * SubpixelQuality;

    float shift = max(edgeOffset, subpixelOffset) * across;
    vec2 finalUv = uv;
    if (horizontal) finalUv.y += shift; else finalUv.x += shift;
    outColor = vec4(texture(source, finalUv).rgb, 1.0);
}
