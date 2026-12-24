// The 2D lights on a lit sprite. Light2DPacker.cs packs them; the web player's mesh.wgsl holds the same functions.
struct Light2D {
    vec4 positionType; // xy = world position, z = height, w = Light2DType
    vec4 colorBlend; // rgb = colour, w = 1 adds the light over the sprite
    vec4 reach; // radius, inner radius, falloff, radius of the source
    vec4 cone; // xy = direction, z = cosine of the outer angle, w = of the inner one
    vec4 shadow; // first row or -1, distance of depth 1, distance of the nearest edge, strength
    vec4 outline; // first edge, edges, image layer, groups of sorting layers as bits
    vec4 cookieU;
    vec4 cookieV;
    vec4 cookieRect;
};

layout(std430, set = 2, binding = 0) readonly buffer Lights2D {
    uvec4 lights2DHeader; // x = lights, y = 1 without the scene's lights, z and w = samples of a soft shadow: the search, then the penumbra
    Light2D lights2D[];
};
layout(std430, set = 2, binding = 1) readonly buffer Outlines2D { vec4 outlines2D[]; };
layout(set = 2, binding = 2) uniform sampler2D shadows2D;

const int SHADOW_DIRECTIONS = 2048;
const float TURN = 6.28318531;

float blockerDistance(int row, float angle, float range) {
    int column = int(floor((angle / TURN + 0.5) * float(SHADOW_DIRECTIONS))) & (SHADOW_DIRECTIONS - 1);
    return texelFetch(shadows2D, ivec2(column, row), 0).r * range;
}

// Where on the source, across its middle, the line from a point at 'far' through a blocker at 'near' and 'angle' away meets it.
float sourceOffset(float near, float angle, float far) {
    return near * sin(angle) * far / max(far - near * cos(angle), 1e-5);
}

float spacing(float u) { return u * mix(abs(u), 1.0, 0.25); }

// The part of the light's source that a point sees. The map says what is nearest in each direction from the middle of the
// source; each direction that is blocked hides the strip of the source that lies behind it as seen from the point.
float lightVisibility(Light2D light, int row, vec2 toPoint) {
    float far = length(toPoint);
    float range = light.shadow.y;
    if (far <= light.shadow.z) return 1.0;
    float middle = atan(toPoint.y, toPoint.x);
    float texel = TURN / float(SHADOW_DIRECTIONS);
    float limit = far - max(far * 0.0004, 1e-5);
    float source = light.reach.w;

    // First the nearest blocker that matters: far from the middle only those close to the source do, and they look wide.
    int search = int(lights2DHeader.z);
    float reach = max(asin(min(source / max(light.shadow.z, 1e-4), 0.95)), 2.0 * texel);
    float nearest = far;
    for (int i = 0; i < search; i++) {
        float u = (float(i) + 0.5) / float(search) * 2.0 - 1.0;
        float angle = reach * u * abs(u);
        float distance = blockerDistance(row, middle + angle, range);
        if (distance < limit && abs(sourceOffset(distance, angle, far)) <= source + 2.0 * texel * distance * far / (far - distance)) nearest = min(nearest, distance);
    }
    if (nearest >= limit) return 1.0;

    // A penumbra narrower than the map's columns blurs over three of them. Behind an edge that leans away from the light the
    // next columns are farther than the point though the edge still covers it, so they count when the middle one does.
    if (source < 1.5 * texel * nearest * far / (far - nearest)) {
        float column = (middle / TURN + 0.5) * float(SHADOW_DIRECTIONS);
        // The inverse of the distance to a straight edge is as good as linear between columns.
        float left = blockerDistance(row, middle - 0.5 * texel, range), right = blockerDistance(row, middle + 0.5 * texel, range);
        float here = 1.0 / mix(1.0 / max(left, 1e-5), 1.0 / max(right, 1e-5), fract(column - 0.5));
        float covered = here < limit ? far * (1.0 + 8.0 * texel) : limit;
        float dark = 0.0;
        for (int i = -2; i <= 2; i++) {
            float at = floor(column) + float(i);
            float weight = clamp(min(at + 1.0, column + 1.5) - max(at, column - 1.5), 0.0, 1.0);
            if (blockerDistance(row, ((at + 0.5) / float(SHADOW_DIRECTIONS) - 0.5) * TURN, range) < covered) dark += weight;
        }
        return 1.0 - dark / 3.0;
    }

    // Then over the directions the nearest blocker can hide, closer together in the middle, which is all that farther ones hide.
    float bend = min(source * (far - nearest) / (nearest * far), 1.0);
    bend = min(source * (far - nearest * sqrt(1.0 - bend * bend)) / (nearest * far), 1.0);
    float window = asin(bend) + texel;
    int samples = int(lights2DHeader.w);
    float jitter = fract(52.9829189 * fract(dot(floor(gl_FragCoord.xy), vec2(0.06711056, 0.00583715)))) - 0.5;
    float hidden = 0.0;
    float start = -window;
    for (int i = 0; i < samples; i++) {
        // Each sample stands for the directions up to the next, and looks at one of them.
        float end = spacing((float(i) + 1.0) / float(samples) * 2.0 - 1.0) * window;
        float distance = blockerDistance(row, middle + mix(start, end, 0.5 + jitter * 0.9), range);
        if (distance < limit)
            hidden += max(min(sourceOffset(distance, end, far), source) - max(sourceOffset(distance, start, far), -source), 0.0);
        start = end;
    }
    return 1.0 - clamp(hidden / (2.0 * source), 0.0, 1.0);
}

// How far a point is from the outline of a freeform light, 0 inside it.
float outlineDistance(int first, int count, vec2 point) {
    float nearest = 1e20;
    bool inside = false;
    for (int i = 0; i < count; i++) {
        vec4 edge = outlines2D[first + i];
        vec2 along = edge.zw - edge.xy, to = point - edge.xy;
        vec2 off = to - along * clamp(dot(to, along) / max(dot(along, along), 1e-12), 0.0, 1.0);
        nearest = min(nearest, dot(off, off));
        if ((edge.y > point.y) != (edge.w > point.y) && point.x < along.x * to.y / along.y + edge.x) inside = !inside;
    }
    return inside ? 0.0 : sqrt(nearest);
}

// The light on a point of a sprite: 'multiplied' lights its colour and 'added' lies over it. normal has its z towards
// the viewer, and code is the sprite's Light2DPacker.LayerCodes.
void lightSprite(vec2 point, vec3 normal, int code, out vec3 multiplied, out vec3 added) {
    multiplied = added = vec3(0.0);
    uint group = 1u << uint(code & 31);
    int shadowRow = (code >> 5) - 1;
    for (uint i = 0u; i < lights2DHeader.x; i++) {
        Light2D light = lights2D[i];
        if ((uint(light.outline.w) & group) == 0u) continue;
        int type = int(light.positionType.w);
        vec2 toPoint = point - light.positionType.xy;
        vec3 color = light.colorBlend.rgb;
        if (type != 2) {
            float away = length(toPoint);
            float strength;
            if (type == 3) {
                strength = 1.0 - outlineDistance(int(light.outline.x), int(light.outline.y), point) / light.reach.x;
            } else if (type == 4) {
                vec3 at = vec3(toPoint, 1.0);
                vec2 uv = vec2(dot(light.cookieU.xyz, at), dot(light.cookieV.xyz, at));
                if (any(lessThan(uv, vec2(0.0))) || any(greaterThan(uv, vec2(1.0))) || light.outline.z < 0.0) continue;
                vec4 image = textureLod(lightImages, vec3(mix(light.cookieRect.xy, light.cookieRect.zw, uv), light.outline.z), 0.0);
                color *= image.rgb * image.a;
                strength = 1.0;
            } else {
                strength = min((light.reach.x - away) / max(light.reach.x - light.reach.y, 1e-4), 1.0);
                if (type == 1 && away > 1e-5)
                    strength *= smoothstep(light.cone.z, light.cone.w, dot(toPoint / away, light.cone.xy));
            }
            if (strength <= 0.0) continue;
            if (type != 4) color *= pow(strength, light.reach.z);
            if (light.shadow.x >= 0.0 && shadowRow >= 0)
                color *= 1.0 - light.shadow.w * (1.0 - lightVisibility(light, int(light.shadow.x) + shadowRow, toPoint));
            // A flat sprite takes the light whole at any height. Relief gains towards the light and loses away from it.
            vec3 to = normalize(vec3(-toPoint, max(light.positionType.z, 1e-3)));
            if (light.colorBlend.w < 0.5) color *= max(dot(normal, to) + 1.0 - to.z, 0.0);
        }
        if (light.colorBlend.w < 0.5) multiplied += color;
        else added += color;
    }
}
