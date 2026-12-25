using System.Numerics;
using Vultured.Splines;

namespace Vultured.Player;

internal static class PathEditing
{
    public static void Validate(PathSettings path, ProjectAssets assets)
    {
        path.Validate();
        if (path.Geometry != PathGeometry.None) _ = BuildMesh(path, assets);
    }

    public static MeshData? BuildMesh(PathSettings path, ProjectAssets assets) =>
        PathMesh.Build(path, key => assets.Read(key).Meshes.SelectMany(mesh => mesh.Primitives).FirstOrDefault()?.Data);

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
