#version 450
#include "common.glsl"
#define WIND frame.wind
#include "wind.glsl"

// One instance per blade: base position and four packed bytes (rotation, height, bladeShade, bend).
layout(location = 0) in vec3 inBase;
layout(location = 1) in uint inPacked;

layout(location = 0) out vec3 worldPosition;
layout(location = 1) out vec3 faceNormal;
layout(location = 2) out float along; // 0 at the root, 1 at the tip
layout(location = 3) out float bladeShade;

// Grass settings ride in the object push constants.
#define fadeStart object.baseColor.x
#define fadeEnd object.baseColor.y
#define bladeWidth object.baseColor.z
#define minHeight object.surface.x
#define heightRange object.surface.y

// The blade is a strip of three tapering quads and a tip: seven vertices, five triangles.
const int strip[15] = int[](0, 1, 2, 1, 3, 2, 2, 3, 4, 3, 5, 4, 4, 5, 6);
const float taper[4] = float[](1.0, 0.8, 0.5, 0.0);

void main() {
    int id = strip[gl_VertexIndex];
    int level = id / 2;
    float side = id >= 6 ? 0.0 : (id % 2 == 0 ? -1.0 : 1.0);
    float t = float(level) / 3.0;

    float rotation = float(inPacked & 255u) / 255.0 * 6.2831853;
    float heightFactor = float((inPacked >> 8) & 255u) / 255.0;
    bladeShade = float((inPacked >> 16) & 255u) / 255.0;
    float bend = float((inPacked >> 24) & 255u) / 255.0;

    float dist = length(inBase - frame.cameraPosition.xyz);
    // Blades shrink into the ground over the last stretch before the draw distance.
    float fade = 1.0 - smoothstep(fadeStart, fadeEnd, dist);
    float height = (minHeight + heightRange * heightFactor) * fade;

    vec3 right = vec3(cos(rotation), 0.0, sin(rotation));
    vec3 forward = vec3(-sin(rotation), 0.0, cos(rotation));

    vec3 offset = right * (side * bladeWidth * 0.5 * taper[level]);
    offset.y = height * t;
    offset += forward * (0.15 + 0.35 * bend) * height * t * t;

    // Wind: a travelling wave along the wind direction plus a faster flutter, strongest at the tip.
    vec2 wind = frame.cloudWind.xy;
    float speed = length(wind);
    vec2 windDirection = speed > 0.001 ? wind / speed : vec2(1.0, 0.0);
    float phase = dot(inBase.xz, windDirection) * 0.18 - frame.cloudWind.z * (1.2 + speed * 0.12);
    float gust = 0.5 + 0.5 * sin(phase) * 0.7 + 0.3 * sin(phase * 2.7 + inBase.x * 0.9);
    float flutter = sin(frame.cloudWind.z * 7.0 + inBase.x * 3.1 + inBase.z * 2.3);
    // The wave above follows the global wind; how far and where a blade bends, the wind it stands in.
    vec2 here = windAt(inBase).xz;
    float hereSpeed = length(here);
    if (hereSpeed > 0.001) windDirection = here / hereSpeed;
    float strength = clamp(hereSpeed / 8.0, 0.3, 1.6);
    float sway = height * 0.35 * strength * t * t;
    offset.xz += windDirection * gust * sway + vec2(-windDirection.y, windDirection.x) * flutter * sway * 0.2;

    worldPosition = inBase + offset;
    faceNormal = forward;
    along = t;
    gl_Position = frame.viewProjection * vec4(worldPosition, 1.0);
}
