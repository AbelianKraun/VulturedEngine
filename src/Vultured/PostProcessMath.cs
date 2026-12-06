using System.Numerics;

namespace Vultured;

internal static class PostProcessMath
{
    internal const int MotionTileSize = 16;
    internal const float MaxMotionRadius = 48;
    internal const float MaxBokehRadius = 24;
    private const float SensorHeightMeters = 0.024f;

    internal static float Clamp(float value, float min, float max, float fallback) =>
        float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;

    internal static Vector4 Lens(PostProcessSettings settings, uint height)
    {
        var focalLength = Clamp(settings.FocalLength, 1, 300, 50) * 0.001f;
        var aperture = Clamp(settings.Aperture, 0.7f, 64, 2.8f);
        var focus = Clamp(settings.FocusDistance, focalLength + 0.001f, 100000, Math.Max(5, focalLength));
        var radiusScale = (0.5f * height / SensorHeightMeters) * focalLength * focalLength / aperture;
        return new Vector4(focus, focalLength, radiusScale, MaxBokehRadius);
    }

    internal static float CircleOfConfusion(float depth, float focus, in Vector4 lens)
    {
        focus = Math.Max(focus, lens.Y + 0.001f);
        var coc = lens.Z * (1 - focus / Math.Max(depth, 0.001f)) / (focus - lens.Y);
        return Math.Clamp(coc, -lens.W, lens.W);
    }

    internal static Vector4 DepthParameters(in Matrix4x4 projection) =>
        new(projection.M33, projection.M34, projection.M43, projection.M44);

    internal static float ViewDepth(float depth, in Vector4 projection) =>
        (projection.Z - depth * projection.W) / (projection.X - depth * projection.Y);

    /// <summary>
    /// The frame time <see cref="PostProcessSettings.ShutterAngle"/> is measured against: the shutter stays open for
    /// the same time at any frame rate, so a moving object leaves a streak of the same length at 60, 144 or 240 Hz.
    /// </summary>
    internal const float MotionReferenceSeconds = 1f / 60f;

    /// <summary>
    /// Motion blur shader parameters: x turns a screen displacement over <paramref name="frameSeconds"/> into the
    /// half-length of its streak, y is the largest half-length in pixels.
    /// </summary>
    internal static Vector2 ExposureParameters(PostProcessSettings settings, float frameSeconds)
    {
        var seconds = float.IsFinite(frameSeconds) && frameSeconds > 0 ? Math.Max(frameSeconds, 1e-4f) : MotionReferenceSeconds;
        var openSeconds = Clamp(settings.ShutterAngle, 0, 360, 180) / 360f * MotionReferenceSeconds;
        return new(0.5f * openSeconds / seconds, Clamp(settings.MotionBlurMaxRadius, 0, MaxMotionRadius, 16));
    }
}
