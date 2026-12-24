// The light patterns water throws: the sun gathered by the waves onto what lies under them, and mirrored onto what
// stands just above. Data from UnderwaterView.cs. Include common.glsl first. mesh.wgsl has the same functions.
//
// Waves bend the ray that enters at p to land at p + f * grad h(p), so the light on a point is one over the area a patch
// of rays shrinks to there, |det(I - f * hessian h)|. The point where the ray that reaches a receiver entered is found by
// two fixed-point steps, which is what draws the net of bright lines.

const float WATER_IOR = 1.333;
const int SMALL_WAVES = 6;

float causticPattern(CausticWater water, vec2 p, float focus) {
    vec2 entry = p;
    vec3 hessian = vec3(0.0); // xx, zz, xz
    for (int i = 0; i < 3; i++) {
        vec2 slope = vec2(0.0);
        hessian = vec3(0.0);
        for (int j = 0; j < SMALL_WAVES; j++) {
            vec4 wave = water.waves[j];
            float phase = dot(wave.xy, entry) + wave.w;
            slope += wave.xy * (wave.z * cos(phase));
            hessian -= vec3(wave.xy * wave.xy, wave.x * wave.y) * (wave.z * sin(phase));
        }
        if (i < 2) entry = p + focus * slope;
    }
    float area = (1.0 - focus * hessian.x) * (1.0 - focus * hessian.y) - focus * focus * hessian.z * hessian.z;
    return inversesqrt(area * area + 0.04);
}

// Metres from a point up to the surface with its long waves, and what those bend a ray by per metre of depth.
float causticDepth(CausticWater water, vec3 position, out vec2 bend) {
    float level = water.center.y + dot(water.slope.xy, position.xz - water.center.xz);
    bend = vec2(0.0);
    for (int i = SMALL_WAVES; i < SMALL_WAVES + 2; i++) {
        vec4 wave = water.waves[i];
        float phase = dot(wave.xy, position.xz) + wave.w;
        level += wave.z * sin(phase);
        bend += wave.xy * (wave.z * cos(phase));
    }
    bend *= water.slope.w;
    return level - position.y;
}

bool causticInside(CausticWater water, vec2 xz) {
    if (water.center.w == 0.0) return true;
    vec2 offset = xz - water.center.xz;
    vec2 unit = vec2(dot(water.axes.xy, offset), dot(water.axes.zw, offset));
    return water.center.w == 2.0 ? dot(unit, unit) <= 1.0 : max(abs(unit.x), abs(unit.y)) <= 1.0;
}

// The factor on the sunlight that reaches a point under water. sun = towards the sun.
float causticSunlight(vec3 position, vec3 sun) {
    float light = 1.0;
    if (sun.y <= 0.02) return light;
    vec2 bent = sun.xz / WATER_IOR;
    vec2 lean = bent / sqrt(max(1.0 - dot(bent, bent), 0.1)); // Metres sideways per metre up the ray in the water.
    for (int i = 0; i < int(frame.underwater.count.x); i++) {
        CausticWater water = frame.underwater.waters[i];
        if (water.look.x <= 0.0) continue;
        vec2 swing;
        float depth = causticDepth(water, position, swing);
        if (depth <= 0.0 || depth > water.slope.z) continue;
        float contrast = water.look.x * exp(-depth / water.look.y) * smoothstep(0.0, 0.12, depth);
        vec2 entry = position.xz + lean * depth;
        if (contrast < 0.003 || !causticInside(water, entry)) continue;
        float pattern = causticPattern(water, entry + swing * min(depth, 8.0), 1.4 * (1.0 - exp(-2.0 * depth)));
        light *= max(1.0 + contrast * (pattern - 1.0), 0.0);
    }
    return light;
}

// The share of sunlight that the surface mirrors onto a point above it, and the place on the surface it comes from.
float causticReflection(vec3 position, vec3 normal, vec3 sun, out vec3 mirror) {
    float light = 0.0;
    mirror = position;
    if (sun.y <= 0.05) return light;
    vec3 towardWater = vec3(sun.x, -sun.y, sun.z);
    float facing = dot(normal, towardWater);
    if (facing <= 0.0) return light;
    for (int i = 0; i < int(frame.underwater.count.x); i++) {
        CausticWater water = frame.underwater.waters[i];
        if (water.look.z <= 0.0) continue;
        vec2 swing;
        float height = -causticDepth(water, position, swing);
        float contrast = water.look.z * exp(-height / water.look.w);
        if (height <= 0.0 || contrast < 0.003) continue;
        vec2 source = position.xz + sun.xz * (height / sun.y);
        if (!causticInside(water, source)) continue;
        float pattern = causticPattern(water, source - swing * min(height, 4.0), 1.4 * (1.0 - exp(-2.0 * height)));
        // Glancing light is mirrored most, as Schlick has it. Flat water gives back too little to see, hence the floor.
        float fresnel = 0.10 + 0.90 * pow(1.0 - sun.y, 5.0);
        light += contrast * fresnel * facing * max(pattern - 0.45, 0.0) * smoothstep(0.0, 0.1, height);
        mirror = vec3(source.x, position.y - height, source.y);
    }
    return light;
}
