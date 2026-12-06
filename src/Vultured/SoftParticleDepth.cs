namespace Vultured;

/// <summary>CPU equivalents of the depth and fade calculations in soft_particles.glsl.</summary>
internal static class SoftParticleDepth
{
    public static float Linearize(float depth, float near, float far) =>
        near / ((1f - depth) + depth * (near / far));

    public static float Fade(float sceneDepth, float particleDepth, float softnessDistance) =>
        softnessDistance > 0f ? Math.Clamp((sceneDepth - particleDepth) / softnessDistance, 0f, 1f) : 1f;
}
