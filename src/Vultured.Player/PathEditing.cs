using System.Numerics;
using Vultured.Splines;

namespace Vultured.Player;

internal static class PathEditing
{
    public static void Validate(PathSettings path, ProjectAssets assets)
    {
        if (!Enum.IsDefined(path.Type) || !Enum.IsDefined(path.Geometry) || !Enum.IsDefined(path.Fit))
            throw new ArgumentException("Unknown spline type or geometry mode.");
        if (path.Points is not { Length: >= 2 and <= 256 } || (path.Closed && path.Points.Length < 3))
            throw new ArgumentException("A spline needs 2–256 points and at least three for a closed curve.");
        for (var index = 0; index < path.Points.Length; index++)
        {
            var point = path.Points[index];
            Vector(point.Position, "point position");
            Vector(point.HandleIn, "incoming handle");
            Vector(point.HandleOut, "outgoing handle");
            Range(point.Scale, "point scale", 0.001f, 1000);
            Range(point.Roll, "point roll", -1000, 1000);
            if (index > 0 && Vector3.DistanceSquared(path.Points[index - 1].Position, point.Position) < 1e-8f)
                throw new ArgumentException("Adjacent control points need distinct positions.");
        }
        if (path.Closed && Vector3.DistanceSquared(path.Points[^1].Position, path.Points[0].Position) < 1e-8f)
            throw new ArgumentException("A closed spline must have distinct first and last control points.");
        Range(path.Width, "width", 0.01f, 1000);
        Range(path.MetersPerV, "metersPerV", 0.01f, 1000);
        Range(path.Spacing, "spacing", 0.01f, 10000);
        if (path.Collision && path.Geometry == PathGeometry.None)
            throw new ArgumentException("Spline collision requires generated mesh geometry.");
        if (path.Geometry != PathGeometry.None) _ = BuildMesh(path, assets);
    }

    public static MeshData? BuildMesh(PathSettings path, ProjectAssets assets)
    {
        if (path.Geometry == PathGeometry.None) return null;
        var spline = ScenePaths.Curve(path);
        if (path.Geometry == PathGeometry.Deform)
        {
            if (path.Module is null) throw new ArgumentException("Choose a GLB module to deform.");
            var module = assets.Read(path.Module).Meshes.SelectMany(mesh => mesh.Primitives).FirstOrDefault()?.Data
                ?? throw new ArgumentException("The selected module has no triangle primitive.");
            var extent = module.Vertices.Max(vertex => vertex.Position.X) - module.Vertices.Min(vertex => vertex.Position.X);
            if (extent <= 1e-6f || spline.Length / extent * module.Vertices.Count > 250000)
                throw new ArgumentException("The GLB module has too little X extent for this spline length.");
            return SplineDeformer.Deform(spline, module, new DeformOptions { Fit = path.Fit });
        }
        var profile = path.Geometry switch
        {
            PathGeometry.Strip => ExtrusionProfile.Flat(path.Width),
            PathGeometry.Road => ExtrusionProfile.Road(path.Width),
            PathGeometry.Tube => ExtrusionProfile.Circle(path.Width * 0.5f),
            _ => throw new ArgumentException("Unknown spline geometry."),
        };
        var minimumSpacing = MathF.Min(path.Spacing, MathF.Max(0.1f, path.Spacing * 0.2f));
        if (spline.Length / (path.Adaptive ? minimumSpacing : path.Spacing) * profile.Points.Count > 250000)
            throw new ArgumentException("Increase spacing to keep the generated spline mesh below 250,000 vertices.");
        return SplineExtruder.Extrude(spline, profile, new ExtrudeOptions
        {
            Spacing = path.Spacing, Adaptive = path.Adaptive, MinSpacing = minimumSpacing, MetersPerV = path.MetersPerV,
            CapStart = path.Caps && path.Geometry != PathGeometry.Strip, CapEnd = path.Caps && path.Geometry != PathGeometry.Strip,
        });
    }

    public static void ValidateFollower(Node node, PathFollowerSettings settings)
    {
        _ = ScenePaths.FollowedPath(node, settings);
        if (!Enum.IsDefined(settings.Mode)) throw new ArgumentException("Unknown follow mode.");
        if (node.Components?.Body?.Motion == BodyMotion.Dynamic || node.Components?.Character is not null)
            throw new ArgumentException("A spline follower needs a kinematic body or no body.");
        Range(settings.Speed, "speed", -10000, 10000);
        Range(settings.StartDistance, "startDistance", 0, 100000);
        Vector(settings.Offset, "offset");
    }

    private static void Vector(Vector3 value, string name)
    {
        Range(value.X, name, -100000, 100000);
        Range(value.Y, name, -100000, 100000);
        Range(value.Z, name, -100000, 100000);
    }

    private static void Range(float value, string name, float min, float max)
    {
        if (!float.IsFinite(value) || value < min || value > max)
            throw new ArgumentException($"{name} must be between {min} and {max}.");
    }
}
