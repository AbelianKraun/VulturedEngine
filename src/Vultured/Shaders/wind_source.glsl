// The wind as WindField in Renderer.Wind.cs lays it out. wind.glsl reads it.
struct WindSource {
    vec4 x, y, z; // takes a world point to the zone's frame, where its volume reaches from -1 to 1
    vec4 flow;    // direction or axis, w = mode: 0 directional, 1 radial, 2 vortex
    vec4 center;  // w = falloff
    vec4 speeds;  // strength, lift, pull, turbulence
    vec4 gusts;   // gustiness, gust phase, turbulence phase
};

struct WindField {
    vec4 mean;  // global velocity without gusts, w = number of zones
    vec4 gusts; // gustiness, gust phase, turbulence, turbulence phase
    WindSource sources[16];
};
