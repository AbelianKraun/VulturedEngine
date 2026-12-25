using System.Numerics;

namespace Vultured.Editor;

/// <summary>A mesh as vertex snapping sees it: its CPU geometry and where it is in the world.</summary>
internal readonly record struct SnapMesh(Node Node, Matrix4x4 World, MeshData Data);

/// <summary>Increment, grid, vertex and surface snapping for the transform tools, on CPU geometry only.</summary>
internal static class TransformSnapping
{
    public static float Increment(float value, float step) => step > 0 ? MathF.Round(value / step) * step : value;

    /// <summary>The nearest point of the grid of <paramref name="step"/>-sized cells, on every axis.</summary>
    public static Vector3 ToGrid(Vector3 position, float step) =>
        new(Increment(position.X, step), Increment(position.Y, step), Increment(position.Z, step));

    /// <summary>The meshes under <paramref name="roots"/>, children included, whose CPU geometry is known: imported and runtime meshes alike.</summary>
    public static IEnumerable<SnapMesh> Meshes(IEnumerable<Node> roots)
    {
        foreach (var root in roots)
            foreach (var mesh in Visit(root))
                yield return mesh;

        static IEnumerable<SnapMesh> Visit(Node node)
        {
            if (!node.Visible) yield break;
            if (node.MeshRenderer?.Mesh?.Source is { Vertices.Count: > 0 } data) yield return new(node, node.WorldMatrix, data);
            foreach (var child in node.Children)
                foreach (var mesh in Visit(child))
                    yield return mesh;
        }
    }

    /// <summary>
    /// The world position of the vertex that appears closest to <paramref name="mouse"/> on screen, among the vertices in
    /// front of the camera, or null when there are none.
    /// </summary>
    public static Vector3? NearestVertex(IEnumerable<SnapMesh> meshes, Camera camera, Vector2 viewSize, Vector2 mouse)
    {
        var viewProjection = camera.ViewProjection(viewSize);
        var best = float.PositiveInfinity;
        Vector3? nearest = null;
        foreach (var mesh in meshes)
        {
            var toClip = mesh.World * viewProjection;
            foreach (var vertex in mesh.Data.Vertices)
            {
                var clip = Vector4.Transform(new Vector4(vertex.Position, 1), toClip);
                if (clip.W <= 1e-6f || clip.Z < 0 || clip.Z > clip.W) continue;
                // The mapping of Camera.WorldToScreenPoint, without recomputing the matrices per vertex.
                var screen = camera.ViewportToScreen(new Vector2(clip.X, clip.Y) / clip.W * 0.5f + new Vector2(0.5f), viewSize);
                var distance = Vector2.DistanceSquared(screen, mouse);
                if (distance >= best) continue;
                best = distance;
                nearest = Vector3.Transform(vertex.Position, mesh.World);
            }
        }
        return nearest;
    }

    /// <summary>
    /// Surface snapping: the offset that puts <paramref name="pivot"/> on the surface point, and the rotation that turns
    /// <paramref name="up"/> to the surface normal when <paramref name="alignToNormal"/> is set (identity otherwise).
    /// </summary>
    public static (Vector3 Offset, Quaternion Rotation) OnSurface(Vector3 pivot, Vector3 up, Vector3 point, Vector3 normal, bool alignToNormal) =>
        (point - pivot, alignToNormal ? FromTo(up, normal) : Quaternion.Identity);

    /// <summary>The shortest rotation that turns direction <paramref name="from"/> to direction <paramref name="to"/>.</summary>
    public static Quaternion FromTo(Vector3 from, Vector3 to)
    {
        from = Vector3.Normalize(from);
        to = Vector3.Normalize(to);
        var dot = Vector3.Dot(from, to);
        if (dot > 0.999999f) return Quaternion.Identity;
        if (dot < -0.999999f)
        {
            var axis = Vector3.Cross(Vector3.UnitX, from);
            if (axis.LengthSquared() < 1e-6f) axis = Vector3.Cross(Vector3.UnitY, from);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.PI);
        }
        var cross = Vector3.Cross(from, to);
        return Quaternion.Normalize(new Quaternion(cross, 1 + dot));
    }
}

/// <summary>A piece of a grid line, with the opacity it fades to at its distance from the camera.</summary>
internal readonly record struct GridSegment(Vector3 From, Vector3 To, float Alpha, bool Major);

/// <summary>The Scene View ground grid: lines on y = 0 around the camera, coarser as the camera rises, fading at the edge.</summary>
internal static class SceneGrid
{
    /// <summary>Lines on each side of the centre, per axis.</summary>
    public const int HalfLines = 40;
    /// <summary>Pieces per line, so the fade follows the distance along it.</summary>
    public const int Pieces = 16;
    /// <summary>Every this many lines is a major line.</summary>
    public const int MajorEvery = 10;

    /// <summary>The cell size: <paramref name="step"/>, times ten for each decade the camera's height adds past ten cells.</summary>
    public static float Spacing(float step, float height)
    {
        var decades = MathF.Floor(MathF.Log10(MathF.Max(1, MathF.Abs(height) / (step * MajorEvery))));
        return step * MathF.Pow(10, MathF.Max(0, decades));
    }

    /// <summary>
    /// Where the grid takes the camera to be. An orthographic view shows the same from any height, so it counts as standing
    /// over its pivot at a height where the lines cover what it shows.
    /// </summary>
    public static Vector3 Eye(Camera camera, Vector3 pivot) =>
        camera.Projection == ProjectionMode.Orthographic ? pivot with { Y = 5 * camera.OrthographicSize } : camera.Position;

    public static void Build(Vector3 camera, Vector3 pivot, float step, List<GridSegment> segments)
    {
        segments.Clear();
        var spacing = Spacing(step, camera.Y);
        var radius = HalfLines * spacing;
        // Centre between the camera and what it looks at, on major lines so they stay put as the view moves.
        var focus = new Vector2(camera.X, camera.Z);
        var target = new Vector2(pivot.X, pivot.Z);
        if (Vector2.Distance(focus, target) < radius * 0.5f) focus = (focus + target) * 0.5f;
        var majorSpacing = spacing * MajorEvery;
        var center = new Vector2(MathF.Round(focus.X / majorSpacing), MathF.Round(focus.Y / majorSpacing)) * majorSpacing;
        var eye = new Vector2(camera.X, camera.Z);
        for (var index = -HalfLines; index <= HalfLines; index++)
        {
            var major = (int)MathF.Round(center.X / spacing + index) % MajorEvery == 0;
            AddLine(new(center.X + index * spacing, center.Y - radius), new(center.X + index * spacing, center.Y + radius), major);
            major = (int)MathF.Round(center.Y / spacing + index) % MajorEvery == 0;
            AddLine(new(center.X - radius, center.Y + index * spacing), new(center.X + radius, center.Y + index * spacing), major);
        }

        void AddLine(Vector2 from, Vector2 to, bool major)
        {
            for (var piece = 0; piece < Pieces; piece++)
            {
                var a = Vector2.Lerp(from, to, piece / (float)Pieces);
                var b = Vector2.Lerp(from, to, (piece + 1) / (float)Pieces);
                var alpha = Fade(Vector2.Distance((a + b) * 0.5f, eye), radius);
                if (alpha > 0.01f) segments.Add(new(new(a.X, 0.003f, a.Y), new(b.X, 0.003f, b.Y), alpha, major));
            }
        }
    }

    /// <summary>Full strength near the camera, nothing at <paramref name="radius"/>.</summary>
    public static float Fade(float distance, float radius)
    {
        var t = Math.Clamp((distance - radius * 0.3f) / (radius * 0.7f), 0, 1);
        return 1 - t * t * (3 - 2 * t);
    }
}
