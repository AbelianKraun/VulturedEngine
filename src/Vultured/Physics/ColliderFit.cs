using System.Numerics;

namespace Vultured.Physics;

/// <summary>Sizes a box, sphere or capsule to a mesh.</summary>
public static class ColliderFit
{
    /// <summary>
    /// <paramref name="settings"/> with the size and offset that enclose <paramref name="mesh"/>. A box keeps its rotation; a
    /// capsule without one also turns along the longest side. Other shapes come back as they are: they follow the mesh anyway.
    /// </summary>
    /// <param name="scale">World scale of the node, which stretches a box but keeps a sphere and a capsule round.</param>
    public static ColliderSettings ToMesh(ColliderSettings settings, MeshData mesh, Vector3? scale = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(mesh);
        if (mesh.Vertices.Count == 0) throw new ArgumentException("The mesh has no vertices.", nameof(mesh));
        if (settings.Shape is not (BodyShape.Box or BodyShape.Sphere or BodyShape.Capsule)) return settings;
        var grown = scale ?? Vector3.One;
        var extent = Vector3.Abs(grown);
        if (extent.X < 1e-6f || extent.Y < 1e-6f || extent.Z < 1e-6f) throw new ArgumentException("The scale cannot be zero.", nameof(scale));
        var rotation = settings.Shape == BodyShape.Sphere ? Quaternion.Identity : Quaternion.Normalize(settings.OffsetRotation);
        var (points, min, max) = Measure();
        if (settings.Shape == BodyShape.Capsule && rotation.IsIdentity && max - min is var sides && sides.Y < MathF.Max(sides.X, sides.Z))
        {
            rotation = sides.X >= sides.Z ? Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2) : Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
            (points, min, max) = Measure();
        }
        var center = (min + max) / 2;
        settings = settings with { Offset = Vector3.Transform(center, rotation) / grown, OffsetRotation = settings.Shape == BodyShape.Sphere ? settings.OffsetRotation : rotation };
        var radiusScale = RadiusScale(settings.Shape, extent);
        switch (settings.Shape)
        {
            case BodyShape.Box:
                return settings with { BoxSize = Vector3.Max((max - min) / extent, new(0.001f)) };
            case BodyShape.Sphere:
                return settings with { Radius = MathF.Max(0.001f, points.Max(point => Vector3.Distance(point, center)) / radiusScale) };
            default:
                var radius = MathF.Max(0.001f * radiusScale, points.Max(point => new Vector2(point.X - center.X, point.Z - center.Z).Length()));
                // Each round end moves out until the last point is under it.
                var half = points.Max(point => MathF.Abs(point.Y - center.Y)
                    - MathF.Sqrt(MathF.Max(0, radius * radius - new Vector2(point.X - center.X, point.Z - center.Z).LengthSquared())));
                return settings with { Radius = radius / radiusScale, Height = MathF.Max(2 * radius / radiusScale, 2 * (MathF.Max(0, half) + radius) / extent.Y) };
        }

        (Vector3[] Points, Vector3 Min, Vector3 Max) Measure()
        {
            var back = Quaternion.Conjugate(rotation);
            var turned = mesh.Vertices.Select(vertex => Vector3.Transform(vertex.Position * grown, back)).ToArray();
            return (turned, turned.Aggregate(Vector3.Min), turned.Aggregate(Vector3.Max));
        }
    }

    /// <summary>What the scale of a node does to the radius of a shape.</summary>
    internal static float RadiusScale(BodyShape shape, Vector3 extent) => shape == BodyShape.Capsule
        ? MathF.Max(extent.X, extent.Z) : MathF.Max(extent.X, MathF.Max(extent.Y, extent.Z));
}
