using System.Numerics;
using Vultured;
using Silk.NET.Input;

/// <summary>
/// The levels of detail row, behind the Dynamic layers bay (L flies there): one detailed model seven times, each further from
/// the camera, with the level that is drawn and its triangles printed above it. <see cref="LodDemo"/> steers the levels.
/// </summary>
internal sealed partial class SurfacesScene
{
    private static readonly Vector3 LodCamera = new(-20, 3.4f, 90);
    private static readonly float[] LodDistances = [4.6f, 7, 11, 19, 34, 58, 95];
    private LodDemo _lods = null!;
    private bool _lodsView;

    private void AddLodRow()
    {
        // The importer does the same to the meshes of a model file, with the levels in its import settings.
        var knot = Knot();
        knot.GenerateLods(new() { Levels = 5, Reduction = 0.4f });
        var mesh = Own(Mesh.Create(Device, knot));
        var material = Paint(new(0.78f, 0.5f, 0.22f, 1), roughness: 0.55f);
        var row = Scene.Root.Add(new Node("Levels of detail"));
        var floor = Scene.Root.Add(new Node("Levels floor", Shared.Cube, Paint(new(0.2f, 0.22f, 0.24f, 1), roughness: 0.85f)));
        floor.Transform.Position = LodCamera with { X = LodCamera.X - 45, Y = -0.05f };
        floor.Transform.Scale = new(110, 0.1f, 120);
        for (var index = 0; index < LodDistances.Length; index++)
        {
            // Fanned out over the picture, so none stands in front of another.
            var angle = 0.66f - 1.28f * index / (LodDistances.Length - 1);
            var distance = LodDistances[index];
            var node = row.Add(new Node($"Knot {index + 1}", mesh, material));
            node.Transform.Position = new(LodCamera.X - MathF.Cos(angle) * distance, 1.35f, LodCamera.Z + MathF.Sin(angle) * distance);
            node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2 + 0.4f + angle);
        }
        _lods = _runtime.App.AddBehaviour<LodDemo>(row);
    }

    private void SetLodsView(bool on)
    {
        if (on == _lodsView) return;
        if (on)
        {
            SetComparisonView(false);
            SetLayersView(false);
            SetHallView(false);
        }
        _lodsView = on;
        _lods.Active = on;
        if (on) PlaceCamera(LodCamera, LodCamera + new Vector3(-1, -0.3f, 0));
        else PlaceOverviewCamera();
    }

    private void DrawLods()
    {
        foreach (var knot in _lods.Node.Children)
            DrawWorldLabel(LodDemo.Label(knot), knot.Transform.Position
                + new Vector3(0, 1.15f + 0.03f * Vector3.Distance(knot.Transform.Position, LodCamera), 0), 14);
        DrawHint(_lods.Hint);
    }

    /// <summary>A ribbed tube along a trefoil knot, of 30 720 triangles.</summary>
    private static MeshData Knot()
    {
        const int along = 320, around = 48;
        var data = new MeshData();
        for (var i = 0; i <= along; i++)
            for (var j = 0; j <= around; j++)
            {
                var (u, v) = ((float)i / along, (float)j / around);
                var (du, dv) = (Point(u + 1e-3f, v) - Point(u - 1e-3f, v), Point(u, v + 1e-3f) - Point(u, v - 1e-3f));
                data.Vertices.Add(new(Point(u, v), Vector3.Normalize(Vector3.Cross(dv, du)), new(u * 12, v), new(Vector3.Normalize(du), 1)));
            }
        for (var i = 0; i < along; i++)
            for (var j = 0; j < around; j++)
            {
                var a = (uint)(i * (around + 1) + j);
                var b = a + around + 1;
                data.Indices.AddRange([a, a + 1, b, b, a + 1, b + 1]);
            }
        return data;

        static Vector3 Curve(float u)
        {
            var angle = u * MathF.Tau;
            var radius = 0.62f + 0.24f * MathF.Cos(3 * angle);
            return new(radius * MathF.Cos(2 * angle), radius * MathF.Sin(2 * angle), 0.3f * MathF.Sin(3 * angle));
        }

        static Vector3 Point(float u, float v)
        {
            var center = Curve(u);
            var forward = Vector3.Normalize(Curve(u + 1e-3f) - Curve(u - 1e-3f));
            var side = Vector3.Normalize(Vector3.Cross(forward, center));
            var up = Vector3.Cross(side, forward);
            var (sin, cos) = MathF.SinCos(v * MathF.Tau);
            var thickness = 0.15f + 0.012f * MathF.Sin(u * MathF.Tau * 40) + 0.01f * MathF.Cos(v * MathF.Tau * 6);
            return center + (side * cos + up * sin) * thickness;
        }
    }
}

/// <summary>
/// Example script for levels of detail. It reads the level each child draws, N forces the next level on all of them, B changes
/// the bias of the scene and V colours the picture by level.
/// </summary>
internal sealed class LodDemo : KeyScript
{
    private static readonly float[] Biases = [1, 0.25f, 4];
    private int _bias;
    private string _seen = "";

    public bool Active { get; set; }

    public string Hint
    {
        get
        {
            var level = Node.Children[0].MeshRenderer!.ForcedLod is { } forced ? forced.ToString() : "by size";
            return FormattableString.Invariant(
                $"L Yard view   N Level ({level})   B Scene bias ({Scene.Rendering.LodBias:0.##})   V Colour by level   Triangles {Triangles()}");
        }
    }

    public static string Label(Node node)
    {
        var renderer = node.MeshRenderer!;
        return $"Level {renderer.Lod}, {Count(renderer)} triangles";
    }

    public override void Update(Time time)
    {
        if (!Active) return;
        if (Pressed(Key.N))
        {
            var last = Node.Children[0].MeshRenderer!.Mesh!.Lods.Count;
            foreach (var child in Node.Children)
            {
                var renderer = child.MeshRenderer!;
                renderer.ForcedLod = renderer.ForcedLod is not { } forced ? 0 : forced < last ? forced + 1 : null;
            }
        }
        if (Pressed(Key.B)) Scene.Rendering.LodBias = Biases[_bias = (_bias + 1) % Biases.Length];
        if (Pressed(Key.V)) Scene.Rendering.DebugView = Scene.Rendering.DebugView == DebugView.MeshLod ? DebugView.Lit : DebugView.MeshLod;
    }

    // The levels of this frame are known once every node has moved, so this reads those of the frame before.
    public override void LateUpdate(Time time)
    {
        if (!Active) return;
        var levels = string.Join(' ', Node.Children.Select(child => child.MeshRenderer!.Lod));
        if (levels == _seen) return;
        _seen = levels;
        Log.Info(FormattableString.Invariant($"Level of detail demo: levels {levels}, {Triangles()} triangles, bias {Scene.Rendering.LodBias:0.##}."));
    }

    private int Triangles() => Node.Children.Sum(child => Count(child.MeshRenderer!));

    private static int Count(MeshRenderer renderer) =>
        renderer.Lod == 0 ? (int)renderer.Mesh!.IndexCount / 3 : renderer.Mesh!.Lods[renderer.Lod - 1].Triangles;
}
