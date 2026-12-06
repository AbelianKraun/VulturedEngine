using System.Numerics;

namespace Vultured;

/// <summary>Light projected along the node's local -Z axis, with the image top along +Y.</summary>
public sealed record ProjectorSettings
{
    public bool Enabled { get; init; } = true;
    public string? Image { get; init; }
    public ProjectionMode Projection { get; init; }
    public float FieldOfView { get; init; } = 42;
    public float OrthographicSize { get; init; } = 2;
    /// <summary>Width divided by height, or zero to use the source's dimensions.</summary>
    public float Aspect { get; init; }
    public float Near { get; init; } = 0.1f;
    public float Far { get; init; } = 20;
    public Vector3 Color { get; init; } = Vector3.One;
    /// <summary>Peak luminous intensity in candela for perspective, or on-axis illuminance in lux for orthographic.</summary>
    public float Intensity { get; init; } = 80;
    public float EdgeSoftness { get; init; } = 0.04f;
    public float Vignette { get; init; } = 0.15f;
    public bool CastShadows { get; init; } = true;
    public bool VolumetricBeam { get; init; }
    public uint ReceiveMask { get; init; } = uint.MaxValue;
}

public readonly record struct ProjectorProjection(Matrix4x4 ViewProjection, Vector3 Position, Vector3 Forward, Aabb Bounds)
{
    public static bool TryCreate(Matrix4x4 world, ProjectorSettings settings, float sourceAspect,
        out ProjectorProjection result)
    {
        result = default;
        var position = world.Translation;
        var forward = -new Vector3(world.M31, world.M32, world.M33);
        var right = Vector3.Cross(forward, new Vector3(world.M21, world.M22, world.M23));
        if (!float.IsFinite(position.LengthSquared()) || !float.IsFinite(forward.LengthSquared())
            || !float.IsFinite(right.LengthSquared()) || forward.LengthSquared() < 1e-12f
            || right.LengthSquared() < 1e-12f || !ValidOptics(settings)) return false;

        forward = Vector3.Normalize(forward);
        var up = Vector3.Cross(Vector3.Normalize(right), forward);
        var view = Matrix4x4.CreateLookTo(position, forward, up);
        var aspect = settings.Aspect > 0 ? settings.Aspect : sourceAspect;
        if (!float.IsFinite(aspect) || aspect <= 0) aspect = 1;
        var projection = settings.Projection == ProjectionMode.Orthographic
            ? Matrix4x4.CreateOrthographic(2 * settings.OrthographicSize * aspect, 2 * settings.OrthographicSize, settings.Near, settings.Far)
            : Matrix4x4.CreatePerspectiveFieldOfView(settings.FieldOfView * MathF.PI / 180, aspect, settings.Near, settings.Far);
        projection.M22 = -projection.M22;
        var matrix = view * projection;
        if (!Matrix4x4.Invert(matrix, out var inverse)) return false;
        var bounds = Aabb.Empty;
        for (var corner = 0; corner < 8; corner++)
        {
            var point = Vector4.Transform(new Vector4(
                (corner & 1) == 0 ? -1 : 1, (corner & 2) == 0 ? -1 : 1, corner >> 2, 1), inverse);
            bounds = bounds.Encapsulate(new Vector3(point.X, point.Y, point.Z) / point.W);
        }
        if (!float.IsFinite(bounds.Min.LengthSquared()) || !float.IsFinite(bounds.Max.LengthSquared())) return false;
        result = new(matrix, position, forward, bounds);
        return true;
    }

    public static bool ValidOptics(ProjectorSettings settings) =>
        Enum.IsDefined(settings.Projection) && settings.FieldOfView is >= 1 and <= 179
        && float.IsFinite(settings.OrthographicSize) && settings.OrthographicSize >= 0.001f
        && float.IsFinite(settings.Near) && settings.Near >= 0.001f
        && float.IsFinite(settings.Far) && settings.Far > settings.Near
        && float.IsFinite(settings.Aspect) && settings.Aspect >= 0;

    /// <summary>Returns texture UV with top-left origin and Vulkan depth for a point inside the frustum.</summary>
    public bool TryProject(Vector3 worldPoint, out Vector3 uvDepth)
    {
        uvDepth = default;
        var clip = Vector4.Transform(new Vector4(worldPoint, 1), ViewProjection);
        if (clip.W <= 0 || !float.IsFinite(clip.W)) return false;
        var ndc = new Vector3(clip.X, clip.Y, clip.Z) / clip.W;
        if (!(MathF.Abs(ndc.X) <= 1 && MathF.Abs(ndc.Y) <= 1 && ndc.Z is >= 0 and <= 1)) return false;
        uvDepth = new(0.5f + 0.5f * ndc.X, 0.5f + 0.5f * ndc.Y, ndc.Z);
        return true;
    }

    /// <summary>Peak intensity multiplier at a point in the beam, before edge, image and shadow modulation.</summary>
    public float Attenuation(Vector3 worldPoint, ProjectorSettings settings)
    {
        if (!TryProject(worldPoint, out _)) return 0;
        var delta = worldPoint - Position;
        var depthRatio = Vector3.Dot(delta, Forward) / settings.Far;
        var depthRatioSquared = depthRatio * depthRatio;
        var window = Math.Max(0, 1 - depthRatioSquared * depthRatioSquared);
        return window * window / (settings.Projection == ProjectionMode.Orthographic ? 1 : Math.Max(delta.LengthSquared(), 1e-4f));
    }
}
