using System.Numerics;

namespace Vultured.Editor;

/// <summary>What the 2D scene view snaps moves, sizes and points to.</summary>
internal enum SceneSnap2D
{
    /// <summary>Nothing: the increments of the Snap popup apply, as in 3D.</summary>
    None,
    /// <summary>Whole pixels of the scene's images.</summary>
    Pixel,
    /// <summary>The cells of the selected tilemap, or of the scene's first one.</summary>
    Tile,
}

/// <summary>A grid in the XY plane.</summary>
internal readonly record struct Grid2D(Vector2 Step, Vector2 Origin)
{
    public Vector2 Snap(Vector2 point) => Origin + new Vector2(TransformSnapping.Increment(point.X - Origin.X, Step.X), TransformSnapping.Increment(point.Y - Origin.Y, Step.Y));

    /// <summary>The offset after which <paramref name="point"/> lies on the grid.</summary>
    public Vector2 SnapOffset(Vector2 point, Vector2 offset) => Snap(point + offset) - point;
}

/// <summary>
/// The 2D mode of the scene view: an orthographic camera that looks along -Z at the XY plane. Zoom goes through steps where
/// an image pixel covers a whole number of screen pixels, or a screen pixel a whole number of image pixels, and the camera
/// stays on whole screen pixels, so pixel art is never resampled unevenly.
/// </summary>
internal static class SceneView2D
{
    /// <summary>Screen pixels per image pixel.</summary>
    private static readonly float[] Zooms = [1 / 64f, 1 / 32f, 1 / 16f, 1 / 8f, 1 / 4f, 1 / 2f, 1, 2, 3, 4, 5, 6, 8, 10, 12, 16, 20, 24, 32, 40, 48, 64, 96, 128];
    /// <summary>How far in front of the plane the camera stands at least, so that sprites at different depths stay in view.</summary>
    private const float Distance = 50;

    public static bool Shows(Camera camera) => camera.Projection == ProjectionMode.Orthographic && camera.Forward.Z < -0.99999f && camera.Up.Y > 0.99999f;

    /// <summary>Turns the camera to the plane, keeping what it looks at and how much of it. Returns the new pivot.</summary>
    public static Vector3 Enter(Camera camera, Vector3 pivot)
    {
        if (!Shows(camera)) SceneViewPose.Align(camera, Vector3.UnitZ, pivot);
        camera.Position = camera.Position with { Z = MathF.Max(camera.Position.Z, Distance) };
        return Pivot(camera);
    }

    /// <summary>The point of the plane in the middle of the view.</summary>
    public static Vector3 Pivot(Camera camera) => new(camera.Position.X, camera.Position.Y, 0);

    /// <summary>Screen pixels per image pixel.</summary>
    public static float Zoom(Camera camera, float viewHeight, float pixelsPerUnit) => viewHeight / (2 * camera.OrthographicSize * pixelsPerUnit);

    /// <summary>The zoom <paramref name="notches"/> steps in from <paramref name="zoom"/>, or out when negative.</summary>
    public static float Step(float zoom, int notches)
    {
        const float same = 1.001f;
        for (; notches > 0; notches--) zoom = Array.Find(Zooms, step => step > zoom * same) is > 0 and var next ? next : Zooms[^1];
        for (; notches < 0; notches++) zoom = Array.FindLast(Zooms, step => step < zoom / same) is > 0 and var next ? next : Zooms[0];
        return zoom;
    }

    /// <summary>The closest step that shows no less than <paramref name="zoom"/> does.</summary>
    public static float Fit(float zoom) => Array.FindLast(Zooms, step => step <= zoom * 1.001f) is > 0 and var fit ? fit : Zooms[0];

    /// <summary>Zooms by whole steps, keeping the point under <paramref name="cursor"/> where it is to within a screen pixel.</summary>
    public static void ZoomAt(Camera camera, Vector2 viewSize, Vector2 cursor, int notches, float pixelsPerUnit)
    {
        var before = Point(camera, cursor, viewSize);
        SetZoom(camera, viewSize, Step(Zoom(camera, viewSize.Y, pixelsPerUnit), notches), pixelsPerUnit);
        camera.Position += new Vector3(before - Point(camera, cursor, viewSize), 0);
        Align(camera, viewSize);
    }

    public static void SetZoom(Camera camera, Vector2 viewSize, float zoom, float pixelsPerUnit) =>
        camera.OrthographicSize = Math.Clamp(viewSize.Y / (2 * zoom * pixelsPerUnit), 0.001f, 100000);

    /// <summary>Shows <paramref name="bounds"/> at the closest step that holds all of it with a margin.</summary>
    public static void Frame(Camera camera, Aabb bounds, Vector2 viewSize, float pixelsPerUnit)
    {
        var size = Vector2.Max(new Vector2(bounds.Size.X, bounds.Size.Y) * 1.25f, new(0.01f));
        var fit = MathF.Min(viewSize.X / size.X, viewSize.Y / size.Y) / pixelsPerUnit;
        SetZoom(camera, viewSize, Fit(fit), pixelsPerUnit);
        camera.Position = new(bounds.Center.X, bounds.Center.Y, MathF.Max(Distance, bounds.Max.Z + 1));
        Align(camera, viewSize);
    }

    /// <summary>Puts the camera where world coordinates that are whole screen pixels land on the edges of screen pixels.</summary>
    public static void Align(Camera camera, Vector2 viewSize)
    {
        var pixel = 2 * camera.OrthographicSize / viewSize.Y;
        camera.Position = camera.Position with { X = Coordinate(camera.Position.X, viewSize.X), Y = Coordinate(camera.Position.Y, viewSize.Y) };

        float Coordinate(float value, float side)
        {
            // An odd view has its centre in the middle of a pixel.
            var half = side % 2 / 2;
            return (MathF.Round(value / pixel - half) + half) * pixel;
        }
    }

    /// <summary>The point of the plane under a pixel of the view.</summary>
    public static Vector2 Point(Camera camera, Vector2 pixel, Vector2 viewSize)
    {
        var scale = 2 * camera.OrthographicSize / viewSize.Y;
        return new(camera.Position.X + (pixel.X - viewSize.X / 2) * scale, camera.Position.Y - (pixel.Y - viewSize.Y / 2) * scale);
    }

    /// <summary>The pixels per unit most of the scene's sprites use, or the default without any.</summary>
    public static float PixelsPerUnit(Scene scene)
    {
        // The scene view asks in every frame, so this walks the scene once and makes nothing per node.
        var counts = new Dictionary<float, int>();
        Visit(scene.Root);
        return counts.Count == 0 ? SpriteSettings.DefaultPixelsPerUnit : counts.MaxBy(entry => entry.Value).Key;

        void Visit(Node node)
        {
            if (node.Components?.Sprite is { Texture.Length: > 0, PixelsPerUnit: > 0 and var density })
                counts[density] = counts.GetValueOrDefault(density) + 1;
            for (var index = 0; index < node.Children.Count; index++)
                if (!node.Children[index].Transient) Visit(node.Children[index]);
        }
    }

    /// <summary>The cells of the tilemap on <paramref name="selected"/> or above it, or of the scene's first tilemap. Null without one.</summary>
    public static Grid2D? Tiles(Scene scene, Node? selected)
    {
        Node? map = null;
        for (var node = selected; node is not null && map is null; node = node.Parent)
            if (node.Components?.Tilemap is not null) map = node;
        map ??= SceneEditing.Traverse(scene.Root).FirstOrDefault(node => node.Components?.Tilemap is not null && node.VisibleInHierarchy);
        if (map is null) return null;
        var world = map.WorldMatrix;
        var step = Vector2.Abs(map.Components!.Tilemap!.CellSize * new Vector2(new Vector2(world.M11, world.M12).Length(), new Vector2(world.M21, world.M22).Length()));
        return step.X > 0 && step.Y > 0 ? new(step, new(world.M41, world.M42)) : null;
    }

    /// <summary>The grid that <paramref name="snap"/> means in a scene. Tiles without a tilemap are one unit wide.</summary>
    public static Grid2D? Grid(Scene scene, Node? selected, SceneSnap2D snap, float pixelsPerUnit) => snap switch
    {
        SceneSnap2D.Pixel => new(new Vector2(1 / pixelsPerUnit), Vector2.Zero),
        SceneSnap2D.Tile => Tiles(scene, selected) ?? new(Vector2.One, Vector2.Zero),
        _ => null,
    };

    /// <summary>
    /// The lines of <paramref name="grid"/> across the view, as pixels of one axis: <paramref name="from"/> is the world
    /// coordinate at pixel 0 and <paramref name="perPixel"/> the units per pixel, negative when the axis points up the screen.
    /// Lines closer than <paramref name="closest"/> pixels thin out to every tenth.
    /// </summary>
    public static void Lines(float from, float perPixel, float side, float step, float origin, float closest, List<(float Pixel, bool Major)> lines)
    {
        lines.Clear();
        if (!(step > 0) || !float.IsFinite(step)) return;
        while (step / MathF.Abs(perPixel) < closest) step *= 10;
        var (low, high) = (MathF.Min(from, from + side * perPixel), MathF.Max(from, from + side * perPixel));
        for (var index = MathF.Ceiling((low - origin) / step); origin + index * step <= high && lines.Count < 4096; index++)
            lines.Add(((origin + index * step - from) / perPixel, index % 10 == 0));
    }
}
