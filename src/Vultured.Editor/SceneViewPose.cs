using System.Numerics;
using System.Text.Json;

namespace Vultured.Editor;

/// <param name="Axis">Against the view direction, for a view that yaw and pitch do not describe: along an axis, or rolled.</param>
/// <param name="Up">The up direction that goes with <paramref name="Axis"/>. Bookmarks from before it was saved are views along an axis, which <see cref="AxisUp"/> turns.</param>
internal sealed record SceneViewPose(Vector3 Position, float Yaw, float Pitch,
    ProjectionMode Projection, float OrthographicSize, float FieldOfView, float Near, float Far, Vector3? Axis, Vector3? Up = null)
{
    /// <param name="roll">Keeps the roll of the camera. Without it only a view along an axis is more than its yaw and pitch.</param>
    public static SceneViewPose Read(Camera camera, bool roll = false)
    {
        var basis = camera.ViewBasis;
        var axis = roll ? -basis?.Forward : basis is { } view ? AxisOf(-view.Forward) : null;
        return new(camera.Position, camera.Yaw, camera.Pitch,
            camera.Projection, camera.OrthographicSize, camera.FieldOfView, camera.Near, camera.Far, axis,
            axis is { } along && (roll || along.Y != 0) ? basis?.Up : null);
    }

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
        // An axis that was saved a little off names no up direction, and yaw and pitch describe that view.
        camera.ViewBasis = Axis is { } view && Up is { } up ? (-view, up) : Axis is { } saved && AxisOf(saved) is { } axis ? (-axis, AxisUp(axis)) : null;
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
        SceneViewBookmark?[] slots;
        try { slots = Read(workspace, scene); }
        // Opening the scene reported it. Kept as it is, the file could never be written again.
        catch (Exception error) when (error is JsonException or InvalidDataException) { slots = new SceneViewBookmark?[Slots]; }
        slots[slot] = bookmark;
        var path = PathFor(workspace, scene);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Workspace.Write(path, JsonSerializer.Serialize(slots, Workspace.Json));
        return slots;
    }
}
