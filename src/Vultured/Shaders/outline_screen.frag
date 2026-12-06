#version 450

layout(location = 0) out vec4 outColor;
layout(set = 0, binding = 0) uniform Screen {
    mat4 projection;
    mat4 inverseProjection;
} screen;
layout(set = 0, binding = 1) uniform sampler2D depthImage;
layout(set = 0, binding = 2) uniform sampler2D surfaceImage;
layout(push_constant) uniform Outline {
    vec4 color;
    vec4 parameters; // Sobel radius in pixels, relative depth threshold, normal threshold
} outline;

vec4 surfaceAt(ivec2 pixel) {
    ivec2 limit = textureSize(depthImage, 0) - 1;
    pixel = clamp(pixel, ivec2(0), limit);
    float depth = texelFetch(depthImage, pixel, 0).r;
    vec4 view = screen.inverseProjection * vec4(0.0, 0.0, depth, 1.0);
    // The log makes the depth gradient relative to distance and supports both camera projections.
    float logDistance = log(max(-view.z / max(view.w, 1e-8), 1e-4));
    vec3 normal = depth < 1.0 ? texelFetch(surfaceImage, pixel, 0).gba * 2.0 - 1.0 : vec3(0.0);
    return vec4(normal, logDistance);
}

void main() {
    ivec2 pixel = ivec2(gl_FragCoord.xy);
    int r = int(outline.parameters.x);
    vec4 tl = surfaceAt(pixel + ivec2(-r, -r));
    vec4 t  = surfaceAt(pixel + ivec2( 0, -r));
    vec4 tr = surfaceAt(pixel + ivec2( r, -r));
    vec4 l  = surfaceAt(pixel + ivec2(-r,  0));
    vec4 ri = surfaceAt(pixel + ivec2( r,  0));
    vec4 bl = surfaceAt(pixel + ivec2(-r,  r));
    vec4 b  = surfaceAt(pixel + ivec2( 0,  r));
    vec4 br = surfaceAt(pixel + ivec2( r,  r));
    vec4 gx = (tr - tl + 2.0 * (ri - l) + br - bl) * 0.25;
    vec4 gy = (bl - tl + 2.0 * (b - t) + br - tr) * 0.25;
    float depthEdge = length(vec2(gx.w, gy.w)) / outline.parameters.y;
    float normalEdge = sqrt(dot(gx.xyz, gx.xyz) + dot(gy.xyz, gy.xyz)) / outline.parameters.z;
    float edge = smoothstep(0.8, 1.2, max(depthEdge, normalEdge));
    outColor = vec4(outline.color.rgb, outline.color.a * edge);
}
