// Marks in soft ground (GroundMarks/): a map of the heights they add and of how much they darken it, which repeats over the
// world around the camera. Soft ground is drawn as high as it is deep, so that a mark goes down to where the colliders are.
layout(set = 0, binding = 43) uniform sampler2D groundMarkMap; // r = metres, negative where pressed in, g = darkening

const float GROUND_MARK_TEXELS = 64.0; // Of a tile, whose smallest mip is one texel.

bool groundMarksOn() { return frame.groundMarks.w > 0.0; }

// 1 near the camera down to 0 at the end of the range.
float groundMarkFade(vec2 p) {
    return 1.0 - smoothstep(0.9 * frame.groundMarks.z, frame.groundMarks.z, distance(p, frame.groundSnow.yz));
}

#ifdef WEATHER_DEPTH
// Metres of snow on a surface: the weather's where it reaches the sky, on the slopes that hold it.
float groundSnow(vec3 position, vec3 normal) {
    float slope = smoothstep(0.48, 0.87, normal.y);
    if (frame.groundSnow.x <= 0.0 || slope <= 0.0) return 0.0;
    float cover = weatherAt(position).w;
    return cover <= 0.0 ? 0.0 : frame.groundSnow.x * cover * slope * weatherSkyExposure(position, normal);
}
#endif

#ifdef GROUND_MARK_SURFACE
float groundMarkHeight(vec2 p, float soft, vec2 dx, vec2 dy) {
    return max(textureGrad(groundMarkMap, p * frame.groundMarks.x, dx, dy).r, -soft);
}

bool takesGroundMarks = false; // For the debug view.

// Shades what marks do to a surface. soft = metres the ground gives way there; relief = 1 looks into the marks along the
// view, for a surface whose geometry does not follow them.
void groundMarkSurface(vec3 position, vec3 dPdx, vec3 dPdy, float soft, bool relief, inout vec3 N, inout vec3 albedo, inout float occlusion) {
    takesGroundMarks = groundMarksOn();
    if (!takesGroundMarks || soft <= 0.0 || N.y <= 0.05) return;
    vec2 p = position.xz;
    float fade = groundMarkFade(p);
    if (fade <= 0.0) return;
    vec2 dx = dPdx.xz * frame.groundMarks.x, dy = dPdy.xz * frame.groundMarks.x;
    if (textureLod(groundMarkMap, p * frame.groundMarks.x, 4.0).g <= 0.0) return; // Nothing within half a metre.
    if (relief) {
        vec3 view = viewDirectionFrom(position);
        vec2 slope = view.xz / max(view.y, 0.2);
        const int STEPS = 12;
        float layer = min(soft, 0.3) / float(STEPS), before = 0.0, down = 0.0;
        for (int i = 0; i <= STEPS; i++) {
            down = float(i) * layer;
            float gap = -groundMarkHeight(p - slope * down, soft, dx, dy) - down;
            if (gap <= 0.0) {
                if (i > 0) down -= layer * (1.0 - before / max(before - gap, 1e-6));
                break;
            }
            before = gap;
        }
        p -= slope * down;
    }
    vec2 mark = textureGrad(groundMarkMap, p * frame.groundMarks.x, dx, dy).rg;
    float height = max(mark.r, -soft);
    // Differences over a texel, or over the pixel where that is wider.
    float e = max(frame.groundMarks.y, 0.5 * max(length(dPdx.xz), length(dPdy.xz)));
    vec2 rise = vec2(groundMarkHeight(p + vec2(e, 0.0), soft, dx, dy) - groundMarkHeight(p - vec2(e, 0.0), soft, dx, dy),
        groundMarkHeight(p + vec2(0.0, e), soft, dx, dy) - groundMarkHeight(p - vec2(0.0, e), soft, dx, dy)) / (2.0 * e);
    N = normalize(N - vec3(rise.x, 0.0, rise.y) * (fade * N.y));
    // Shallow where the ground has become harder than when it was marked.
    float pressed = fade * (mark.r < 0.0 ? clamp(height / mark.r, 0.0, 1.0) : 0.0);
    albedo *= 1.0 - mark.g * pressed;
    occlusion *= 1.0 - 0.45 * pressed * clamp(-height / 0.12, 0.0, 1.0);
}
#endif
