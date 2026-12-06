#version 450

layout(push_constant) uniform WorldText {
    mat4 viewProjection;
    vec4 cameraAndSpread;
    vec4 fog;
} text;

layout(location = 0) in vec4 origin;
layout(location = 1) in vec4 across;
layout(location = 2) in vec4 down;
layout(location = 3) in vec4 atlasRect;
layout(location = 4) in vec4 glyphColor;
layout(location = 5) in vec4 glyphOutline;
layout(location = 6) in vec4 glyphShadow;
layout(location = 7) in vec4 glyphStyle;

layout(location = 0) out vec2 uv;
layout(location = 1) out vec3 worldPosition;
layout(location = 2) flat out vec4 rect;
layout(location = 3) flat out vec4 color;
layout(location = 4) flat out vec4 outline;
layout(location = 5) flat out vec4 shadow;
layout(location = 6) flat out vec3 style;

const vec2 corners[6] = vec2[](vec2(0, 0), vec2(0, 1), vec2(1, 0),
                              vec2(1, 0), vec2(0, 1), vec2(1, 1));

void main() {
    vec2 corner = corners[gl_VertexIndex];
    worldPosition = origin.xyz + corner.x * across.xyz + corner.y * down.xyz;
    gl_Position = text.viewProjection * vec4(worldPosition, 1);
    uv = mix(atlasRect.xy, atlasRect.zw, corner);
    rect = atlasRect;
    color = glyphColor;
    outline = glyphOutline;
    shadow = glyphShadow;
    style = glyphStyle.xyz;
}
