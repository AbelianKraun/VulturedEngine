using System.Numerics;
using System.Text.Json;

namespace Vultured.Editor;

internal sealed record SceneViewPose(Vector3 Position, float Yaw, float Pitch,
    ProjectionMode Projection, float OrthographicSize, float FieldOfView, float Near, float Far, Vector3? Axis)
{
    public static SceneViewPose Read(Camera camera) => new(camera.Position, camera.Yaw, camera.Pitch,
        camera.Projection, camera.OrthographicSize, camera.FieldOfView, camera.Near, camera.Far, camera.ViewBasis is { } basis ? AxisOf(-basis.Forward) : null);

    /// <summary>The axis of an axis view. Any other view, such as one through a camera with some roll, is level from its yaw and pitch.</summary>
    private static Vector3? AxisOf(Vector3 direction)
    {
        var axis = new Vector3(MathF.Round(direction.X), MathF.Round(direction.Y), MathF.Round(direction.Z));
        return Vector3.DistanceSquared(axis, direction) < 1e-8f ? axis : null;
    }

    public void Apply(Camera camera)
    {
        camera.Position = Position;
        camera.Yaw = Yaw;
        camera.Pitch = Pitch;
        camera.Projection = Projection;
        camera.OrthographicSize = OrthographicSize;
        camera.FieldOfView = FieldOfView;
        camera.Near = Near;
        camera.Far = Far;
        camera.ViewBasis = Axis is { } axis ? (-axis, AxisUp(axis)) : null;
    }

    public static void Align(Camera camera, Vector3 axis, Vector3 pivot)
    {
        var distance = MathF.Max(camera.Near * 2, Vector3.Distance(camera.Position, pivot));
        if (camera.Projection == ProjectionMode.Perspective)
            camera.OrthographicSize = camera.FrustumHeightAt(distance) * 0.5f;
        camera.Position = pivot + axis * distance;
        camera.LookAt(pivot);
        if (axis.Y != 0) camera.Yaw = 0;
        camera.ViewBasis = (-axis, AxisUp(axis));
        camera.Projection = ProjectionMode.Orthographic;
    }

    private static Vector3 AxisUp(Vector3 axis) =>
        axis.Y == 0 ? Vector3.UnitY : -Vector3.UnitZ * axis.Y;
}

internal sealed record SceneViewBookmark(SceneViewPose Camera, Vector3 Pivot);

internal static class SceneViewBookmarks
{
    public const int Slots = 4;

    private static string PathFor(Workspace workspace, string scene)
    {
        if (!ProjectAssets.IsPrefab(scene)) Workspace.CheckName(scene);
        return Path.Combine(workspace.PathOnDisk, ".editor-views", Uri.EscapeDataString(scene) + ".json");
    }

    public static SceneViewBookmark?[] Read(Workspace workspace, string scene)
    {
        var path = PathFor(workspace, scene);
        if (!File.Exists(path)) return new SceneViewBookmark?[Slots];
        var slots = JsonSerializer.Deserialize<SceneViewBookmark?[]>(Workspace.Read(path), Workspace.Json);
        return slots is { Length: Slots } ? slots : throw new InvalidDataException("Invalid scene view bookmarks.");
    }

    public static SceneViewBookmark?[] Update(Workspace workspace, string scene, int slot, SceneViewBookmark? bookmark)
    {
        using var locked = workspace.Lock();
        var slots = Read(workspace, scene);
        slots[slot] = bookmark;
        var path = PathFor(workspace, scene);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Workspace.Write(path, JsonSerializer.Serialize(slots, Workspace.Json));
        return slots;
    }
}
