using System.Globalization;
using System.Numerics;

namespace Vultured.Editor;

/// <summary>Where a render_capture looks from, and what it draws besides the scene. Every part is optional.</summary>
/// <param name="Position">Where the camera stands, in world space.</param>
/// <param name="Target">What it looks at. Without one it looks at <paramref name="Nodes"/>.</param>
/// <param name="Nodes">UUIDs or names of the nodes to frame.</param>
/// <param name="Camera">UUID or name of a node with a Camera or a Virtual camera.</param>
/// <param name="Angles">See <see cref="CaptureView.Angles"/>.</param>
/// <param name="ContactSheet">One picture with every view in place of a picture each.</param>
/// <param name="Labels">Draws the name and the bounds of the objects.</param>
/// <param name="Isolate">Draws only <paramref name="Nodes"/>, with the light and the sky of the scene.</param>
internal sealed record CaptureOptions(Vector3? Position = null, Vector3? Target = null, string[]? Nodes = null, string? Camera = null,
    string[]? Angles = null, bool ContactSheet = false, bool Labels = false, bool Isolate = false)
{
    /// <summary>The main camera of the scene and nothing else, as the player sees it.</summary>
    public bool IsPlain => this == new CaptureOptions();

    /// <exception cref="ArgumentException">The parts do not fit together.</exception>
    public void Check()
    {
        if (Isolate && Nodes is not { Length: > 0 }) throw new ArgumentException("isolate needs the nodes to show.");
        if (Target is not null && Position is null) throw new ArgumentException("cameraTarget needs a cameraPosition.");
        if (Position is not null && Target is null && Nodes is not { Length: > 0 }) throw new ArgumentException("cameraPosition needs a cameraTarget, or nodes to look at.");
        if (Position is { } position && position == Target) throw new ArgumentException("cameraTarget must differ from cameraPosition.");
        foreach (var angle in Angles ?? []) _ = CaptureView.Direction(angle);
        if ((Angles?.Length ?? 0) > CaptureView.Most) throw new ArgumentException($"A capture takes at most {CaptureView.Most} angles.");
    }

    /// <summary>The names of the views, in order. They name the files as well.</summary>
    public string[] Views()
    {
        var views = new List<string>();
        if (Camera is not null) views.Add("camera");
        if (Position is not null) views.Add("position");
        views.AddRange((Angles ?? []).Select(angle => angle.Trim().ToLowerInvariant()));
        if (views.Count == 0) views.Add(Nodes is { Length: > 0 } ? "perspective" : "main");
        return [.. views.Distinct()];
    }
}

/// <summary>An object that a capture drew the bounds of, in pixels from the top left corner of its view.</summary>
internal sealed record CaptureLabel(Guid Id, string Name, float X, float Y, float Width, float Height);

/// <summary>The cameras and the boxes of a capture.</summary>
internal static class CaptureView
{
    public const int Most = 16;
    public const string Angles = "front, back, left, right, top and bottom are orthographic, front looking at the side toward +Z and right at the one toward +X; "
        + "perspective looks down from the front right; 'yaw,pitch' in degrees is a perspective view from there, such as 45,-30, with yaw 0 toward -Z";
    private const float Margin = 1.1f;

    private static readonly Dictionary<string, Vector3> Axes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["front"] = Vector3.UnitZ, ["back"] = -Vector3.UnitZ, ["right"] = Vector3.UnitX, ["left"] = -Vector3.UnitX,
        ["top"] = Vector3.UnitY, ["bottom"] = -Vector3.UnitY,
    };

    /// <summary>The way an angle looks, and the side its camera is on when it is an orthographic one.</summary>
    /// <exception cref="ArgumentException">There is no such angle.</exception>
    public static (Vector3 Forward, Vector3? Axis) Direction(string angle)
    {
        angle = angle.Trim();
        if (Axes.TryGetValue(angle, out var axis)) return (-axis, axis);
        var parts = angle.Equals("perspective", StringComparison.OrdinalIgnoreCase) ? ["-35", "-25"] : angle.Split(',');
        if (parts.Length != 2 || !Degrees(parts[0], 360, out var yaw) || !Degrees(parts[1], 89, out var pitch))
            throw new ArgumentException($"Unknown angle '{angle}': {Angles}.");
        return (Vector3.Transform(-Vector3.UnitZ, Camera.Orientation(yaw, pitch)), null);

        static bool Degrees(string text, float most, out float radians)
        {
            var valid = float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var degrees) && MathF.Abs(degrees) <= most;
            radians = float.DegreesToRadians(degrees);
            return valid;
        }
    }

    /// <summary>A camera that shows all of <paramref name="bounds"/> from an angle.</summary>
    /// <param name="fieldOfView">Vertical, in radians, for the perspective angles.</param>
    public static Camera Frame(string angle, Aabb bounds, float aspect, float fieldOfView)
    {
        var (forward, axis) = Direction(angle);
        // As in the scene view, where each sprite is at its place in the world.
        var camera = new Camera { FieldOfView = fieldOfView, IgnoresParallax = true };
        var half = Vector3.Max(bounds.Extents, new Vector3(0.05f));
        if (axis is { } side)
        {
            SceneViewPose.Align(camera, side, Vector3.Zero);
            // Just outside the box, so nothing between the camera and the object covers it.
            var depth = Reach(half, forward);
            var gap = 0.1f + depth * 0.1f;
            camera.OrthographicSize = MathF.Max(Reach(half, camera.Up), Reach(half, camera.Right) / aspect) * Margin;
            camera.Near = gap * 0.5f;
            camera.Far = MathF.Max(1000, 4 * depth);
            camera.Position = bounds.Center - forward * (depth + gap);
            return camera;
        }
        var narrow = MathF.Min(fieldOfView / 2, MathF.Atan(MathF.Tan(fieldOfView / 2) * aspect));
        var radius = half.Length();
        var distance = radius / MathF.Sin(narrow) * Margin;
        camera.Position = bounds.Center - forward * distance;
        camera.LookAt(bounds.Center);
        camera.Near = MathF.Max(0.01f, (distance - radius) * 0.1f);
        camera.Far = MathF.Max(1000, 4 * distance);
        return camera;
    }

    private static float Reach(Vector3 half, Vector3 direction) => Vector3.Dot(half, Vector3.Abs(direction));

    /// <summary>The rectangle that a box covers in a view of <paramref name="size"/> pixels, or null when none of it shows.</summary>
    public static (Vector2 Min, Vector2 Max)? Project(Camera camera, Aabb box, Vector2 size)
    {
        if (box.IsEmpty) return null;
        Span<Vector3> corners = stackalloc Vector3[8];
        for (var index = 0; index < 8; index++)
            corners[index] = new((index & 1) == 0 ? box.Min.X : box.Max.X, (index & 2) == 0 ? box.Min.Y : box.Max.Y, (index & 4) == 0 ? box.Min.Z : box.Max.Z);
        var (min, max) = (new Vector2(float.PositiveInfinity), new Vector2(float.NegativeInfinity));
        var near = camera.Near;
        for (var index = 0; index < 8; index++)
        {
            var depth = Depth(corners[index]);
            if (depth >= near) Add(corners[index]);
            // The edges that leave through the near plane end there.
            for (var bit = 1; bit < 8; bit <<= 1)
            {
                if ((index & bit) != 0) continue;
                var other = Depth(corners[index | bit]);
                if (depth < near != other < near) Add(Vector3.Lerp(corners[index], corners[index | bit], (near * 1.001f - depth) / (other - depth)));
            }
        }
        (min, max) = (Vector2.Clamp(min, Vector2.Zero, size), Vector2.Clamp(max, Vector2.Zero, size));
        return max.X - min.X >= 1 && max.Y - min.Y >= 1 ? (min, max) : null;

        float Depth(Vector3 point) => Vector3.Dot(point - camera.Position, camera.Forward);
        void Add(Vector3 point)
        {
            var at = camera.WorldToScreenPoint(point, size).Position;
            (min, max) = (Vector2.Min(min, at), Vector2.Max(max, at));
        }
    }

    /// <summary>The nodes that a list of UUIDs or names means. A name means every node that has it.</summary>
    /// <exception cref="ArgumentException">One of them means none.</exception>
    public static Node[] Resolve(IEnumerable<Node> roots, IEnumerable<string> names)
    {
        var all = roots.SelectMany(SceneEditing.Traverse).ToArray();
        return [.. names.SelectMany(name =>
        {
            Node[] found = Guid.TryParse(name, out var id) ? [.. all.Where(node => node.Id == id)] : [.. all.Where(node => node.Name == name)];
            return found.Length > 0 ? found : throw new ArgumentException($"There is no node '{name}' in the scene.");
        }).Distinct()];
    }

    /// <summary>The box around a whole scene, without the ground or the backdrop when they are so large that the rest would shrink to a dot.</summary>
    public static Aabb Overview(IEnumerable<Node> roots)
    {
        const float dwarfed = 4;
        var boxes = Labelled(roots).Select(node => Bounds(node)).Where(box => !box.IsEmpty).OrderBy(box => box.Size.Length()).ToArray();
        var bounds = Aabb.Empty;
        foreach (var box in boxes)
        {
            if (!bounds.IsEmpty && box.Size.Length() > dwarfed * MathF.Max(bounds.Size.Length(), 1)) break;
            bounds = bounds.Encapsulate(box);
        }
        return bounds;
    }

    /// <summary>
    /// What a label names: the nodes under <paramref name="roots"/> that draw something. A prefab instance, a character, a body
    /// and an animated model are one object each, whatever they are made of.
    /// </summary>
    public static Node[] Labelled(IEnumerable<Node> roots)
    {
        var found = new List<Node>();
        foreach (var root in roots) Visit(root);
        return [.. found.Distinct()];

        void Visit(Node node)
        {
            if (!node.VisibleInHierarchy) return;
            if (IsWhole(node))
            {
                if (SceneEditing.Traverse(node).Any(Draws)) found.Add(node);
                return;
            }
            if (Draws(node)) found.Add(node);
            foreach (var child in node.Children) Visit(child);
        }

        static bool Draws(Node node) => node.MeshRenderer?.Mesh is not null || node.Runtime.Sprite is not null || node.Runtime.SpriteRig is not null || node.Runtime.Tilemap is not null;
    }

    private static bool IsWhole(Node node) => node.IsPrefabInstance || node.Components is { Animator: not null } or { SpriteRig: not null } or { Character: not null } or { Body: not null }
        or { Vehicle: not null } or { Ragdoll: not null } or { RigidBody2D: not null } or { Character2D: not null };

    /// <summary>The box of a labelled node: everything in it when it is one object, else only what it draws itself.</summary>
    /// <param name="camera">Whose picture the box is for, or null for its place in the world.</param>
    public static Aabb Bounds(Node node, Camera? camera = null)
    {
        if (IsWhole(node)) return EditorApp.WorldBounds([node], camera);
        var bounds = Aabb.Empty;
        if (PosedMesh.Place(node) is { } mesh) bounds = bounds.Encapsulate(mesh.Box.Transform(mesh.World));
        if (node.Runtime.Sprite is { } sprite) bounds = bounds.Encapsulate(sprite.LocalBox.Transform(node.WorldMatrix).Moved(camera?.ParallaxShift(sprite.Settings) ?? default));
        if (node.Runtime.SpriteRig is { Bounds.IsEmpty: false } rig) bounds = bounds.Encapsulate(rig.Bounds.Moved(camera?.ParallaxShift(rig.Look) ?? default));
        if (node.Runtime.WorldCanvas?.Quad is { } canvas) bounds = bounds.Encapsulate(canvas.LocalBox.Transform(node.WorldMatrix));
        if (node.Runtime.Tilemap?.LocalBox is { } tiles) bounds = bounds.Encapsulate(tiles.Transform(node.WorldMatrix));
        return bounds;
    }

    /// <summary>Takes away all that draws outside <paramref name="kept"/>, and leaves the lights and what surrounds the scene.</summary>
    public static void Isolate(Scene scene, IReadOnlyCollection<Node> kept)
    {
        Strip(scene.Root);
        var shown = kept.SelectMany(SceneEditing.Traverse).ToHashSet();
        // An emitter does not know its node, only where that one is.
        var emitting = shown.Where(node => node.Components?.Particles is not null).Select(node => node.WorldMatrix.Translation).ToArray();
        scene.Emitters.RemoveAll(emitter => !emitting.Contains(emitter.Position));
        if (!shown.Any(node => node.Components?.Trail is not null)) scene.Trails.Clear();
        if (!shown.Any(node => node.Components?.Flame is not null)) scene.Flames.Clear();
        scene.WorldTexts.RemoveAll(text => !shown.Contains(text.Node));
        scene.Decals.Clear();

        void Strip(Node node)
        {
            if (kept.Contains(node)) return;
            if (node.Components is { } all)
                node.Components = new()
                {
                    PointLight = all.PointLight, SpotLight = all.SpotLight, AreaLight = all.AreaLight, DirectionalLight = all.DirectionalLight, Light2D = all.Light2D,
                    Camera = all.Camera, Camera2D = all.Camera2D, VirtualCamera = all.VirtualCamera, PostVolume = all.PostVolume, WeatherRegion = all.WeatherRegion, ReflectionProbe = all.ReflectionProbe,
                };
            foreach (var child in node.Children) Strip(child);
        }
    }

    /// <summary>Puts pictures of one size side by side, in reading order, made smaller so the sheet is about <paramref name="width"/> pixels wide.</summary>
    public static Vultured.Testing.Picture ContactSheet(IReadOnlyList<Vultured.Testing.Picture> pictures, int width = 1920)
    {
        const int gap = 4;
        var columns = Columns(pictures.Count);
        var rows = (pictures.Count + columns - 1) / columns;
        var cell = Math.Min(pictures[0].Width, (width - (columns - 1) * gap) / columns);
        var height = Math.Max(1, (int)MathF.Round(pictures[0].Height * (float)cell / pictures[0].Width));
        var (sheetWidth, sheetHeight) = (columns * (cell + gap) - gap, rows * (height + gap) - gap);
        var sheet = new byte[sheetWidth * sheetHeight * 4];
        for (var at = 3; at < sheet.Length; at += 4) sheet[at] = 255;
        for (var index = 0; index < pictures.Count; index++)
        {
            var small = TemplatePreviews.Fit(pictures[index].Rgba, pictures[index].Width, pictures[index].Height, cell, height);
            var (left, top) = (index % columns * (cell + gap), index / columns * (height + gap));
            for (var row = 0; row < height; row++)
                small.AsSpan(row * cell * 4, cell * 4).CopyTo(sheet.AsSpan(((top + row) * sheetWidth + left) * 4));
        }
        return new(sheetWidth, sheetHeight, sheet);
    }

    public static int Columns(int count) => (int)Math.Ceiling(Math.Sqrt(count));
}
