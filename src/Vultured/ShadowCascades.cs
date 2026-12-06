using System.Numerics;

namespace Vultured;

/// <summary>One shadow cascade: the sun's orthographic view of a slice of the camera frustum.</summary>
/// <param name="View">World to light space. Its translation is a whole number of texels in X and Y.</param>
/// <param name="ViewProjection">World to clip space, in the same Vulkan conventions as the camera's.</param>
/// <param name="TexelSize">World-space size of one shadow-map texel.</param>
internal readonly record struct ShadowCascade(Matrix4x4 View, Matrix4x4 ViewProjection, float TexelSize);

/// <summary>Pure maths for cascaded sun shadows, kept apart from Vulkan so it can be tested.</summary>
internal static class ShadowCascades
{
    public const int Count = 4;

    /// <summary>Blend between logarithmic splits (even texel density) and uniform ones (stable far slices).</summary>
    private const float SplitLambda = 0.5f;

    /// <summary>Far edge of each cascade's slice, as view depth. The last one is exactly <paramref name="far"/>.</summary>
    public static void ComputeSplits(float near, float far, Span<float> splits)
    {
        for (var i = 0; i < splits.Length; i++)
        {
            var t = (i + 1f) / splits.Length;
            var logarithmic = near * MathF.Pow(far / near, t);
            var uniform = near + (far - near) * t;
            splits[i] = SplitLambda * logarithmic + (1 - SplitLambda) * uniform;
        }
        splits[^1] = far;
    }

    /// <summary>The eight corners of the camera frustum between two view depths.</summary>
    public static void SliceCorners(Camera camera, float aspectRatio, float near, float far, Span<Vector3> corners, bool useOrthographicExtents = true)
    {
        var forward = camera.Forward;
        var right = camera.Right;
        var up = Vector3.Cross(right, forward);
        var orthographic = useOrthographicExtents && camera.Projection == ProjectionMode.Orthographic;
        var halfHeight = orthographic ? camera.OrthographicSize : MathF.Tan(camera.FieldOfView / 2);
        var halfWidth = halfHeight * aspectRatio;
        var i = 0;
        foreach (var depth in (ReadOnlySpan<float>)[near, far])
        {
            var center = camera.Position + forward * depth;
            var factor = orthographic ? 1 : depth;
            var x = right * (halfWidth * factor);
            var y = up * (halfHeight * factor);
            corners[i++] = center - x - y;
            corners[i++] = center + x - y;
            corners[i++] = center - x + y;
            corners[i++] = center + x + y;
        }
    }

    /// <summary>
    /// Fits an orthographic sun view around the bounding sphere of a frustum slice. A sphere does not change
    /// size when the camera turns, and snapping its centre to whole texels stops the shadow edges swimming.
    /// </summary>
    /// <param name="casterReach">How far towards the sun to extend the depth range, to catch shadow casters outside the slice.</param>
    public static ShadowCascade Fit(
        Camera camera, float aspectRatio, float near, float far, Vector3 sunDirection, uint mapSize, float casterReach, bool useOrthographicExtents = true)
    {
        Span<Vector3> corners = stackalloc Vector3[8];
        SliceCorners(camera, aspectRatio, near, far, corners, useOrthographicExtents);
        var center = Vector3.Zero;
        foreach (var corner in corners) center += corner;
        center /= corners.Length;
        var radius = 0f;
        foreach (var corner in corners) radius = MathF.Max(radius, Vector3.Distance(center, corner));

        // One texel of margin on each side keeps the sphere inside the map after snapping moves it.
        var texel = 2 * radius / (mapSize - 2);
        var halfExtent = texel * mapSize / 2;

        var up = MathF.Abs(sunDirection.Y) > 0.99f ? Vector3.UnitZ : Vector3.UnitY;
        var rotation = Matrix4x4.CreateLookAt(Vector3.Zero, sunDirection, up);
        var centerInLight = Vector3.Transform(center, rotation);
        var snappedX = MathF.Floor(centerInLight.X / texel) * texel;
        var snappedY = MathF.Floor(centerInLight.Y / texel) * texel;
        var view = rotation * Matrix4x4.CreateTranslation(-snappedX, -snappedY, -centerInLight.Z);

        var projection = Matrix4x4.CreateOrthographicOffCenter(
            -halfExtent, halfExtent, -halfExtent, halfExtent, -(radius + casterReach), radius);
        projection.M22 = -projection.M22; // Same Y flip as the camera, so winding stays the same.
        return new ShadowCascade(view, view * projection, texel);
    }
}
