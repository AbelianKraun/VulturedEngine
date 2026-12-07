using System.Numerics;
using Silk.NET.Input;
using Vultured;

/// <summary>
/// Meshes made and changed in Play by a <see cref="Behaviour"/> through <c>App.CreateMesh</c>: a grid deformed by waves
/// every frame, a ribbon that grows one quad at a time and starts over, and a static bowl whose PhysX collider the
/// script rebuilds after replacing the authored cube with it.
/// </summary>
internal sealed class RuntimeMeshesScene : DemoScene
{
    private SceneRuntime? _runtime;

    public override string Name => "runtime-meshes";
    public override string Description =>
        "Mesh create e modificate da script: griglia deformata dalle onde, nastro che cresce un triangolo alla volta, ciotola statica con collider ricostruito. T cambia la ciotola, S salva la griglia come .glb.";

    protected override void OnLoad()
    {
        PlaceCamera(new Vector3(0, 4.4f, 6.2f), new Vector3(0, 0.3f, -1.5f));
        SetSun(new Vector3(0.35f, -0.85f, -0.4f), new Vector3(1, 0.95f, 0.88f) * 2.2f);
        var ground = AddGround(new Vector4(0.5f, 0.52f, 0.55f, 1));
        ground.Components = ground.Components! with
        {
            Body = new BodySettings { Shape = BodyShape.Box, BoxSize = new Vector3(20, 0.2f, 20), Offset = new Vector3(0, -0.1f, 0) },
        };

        // The bowl starts as the shared cube so the scene can build its triangle collider; the script swaps the mesh.
        var bowl = Add("Bowl", Shared.Cube, Paint(new Vector4(0.82f, 0.74f, 0.62f, 1), roughness: 0.55f), new Vector3(0, 0.02f, -2.7f));
        bowl.Components = bowl.Components! with { Body = new BodySettings { Shape = BodyShape.TriangleMesh } };
        Vector4[] colors = [new(0.85f, 0.2f, 0.15f, 1), new(0.2f, 0.45f, 0.9f, 1), new(0.95f, 0.75f, 0.15f, 1)];
        for (var i = 0; i < colors.Length; i++)
        {
            var angle = i * MathF.Tau / colors.Length;
            var ball = Add($"Ball {i + 1}", Shared.Sphere, Paint(colors[i], roughness: 0.3f),
                new Vector3(MathF.Cos(angle) * 0.9f, 1.4f + 0.3f * i, -2.7f + MathF.Sin(angle) * 0.9f), new Vector3(0.3f));
            ball.Components = ball.Components! with { Body = new BodySettings { Motion = BodyMotion.Dynamic, Shape = BodyShape.Sphere } };
        }

        _runtime = Own(new SceneRuntime(App, Scene, assets: new SceneRuntimeResources
        {
            AssetPath = name => Path.Combine(AppContext.BaseDirectory, "Assets", name),
        }));
        _runtime.App.AddBehaviour<RuntimeMeshScript>(Scene.Root.Add(new Node("Runtime meshes")));
    }

    public override void Update(float deltaSeconds)
    {
        _runtime!.Update(Time);
        var script = _runtime.App.GetBehaviour<RuntimeMeshScript>(Scene.Root.Find("Runtime meshes")!)!;
        DrawHint($"Nastro {script.RibbonTriangles} triangoli    T  Ciotola {(script.Octagonal ? "ottagonale" : "rotonda")}    S  {script.Saved ?? "Salva la griglia"}");
    }
}

/// <summary>
/// Builds three meshes with <c>App.CreateMesh</c> and edits them every frame: positions only (wave grid), new triangles
/// (ribbon) and a rare topology change on a static mesh followed by <c>App.RebuildMeshCollider</c> (bowl).
/// </summary>
internal sealed class RuntimeMeshScript : KeyScript
{
    private const int GridCells = 48;
    private const float GridSize = 4.4f;
    private const float RibbonStepsPerSecond = 24;
    private const int RibbonSteps = 200;

    private Mesh _grid = null!;
    private Vertex[] _gridVertices = null!;
    private Mesh _ribbon = null!;
    private Mesh _bowl = null!;
    private Node _bowlNode = null!;
    private int _ribbonStep;

    public int RibbonTriangles => (int)_ribbon.IndexCount / 3;
    public bool Octagonal { get; private set; }
    public string? Saved { get; private set; }

    public override void Start()
    {
        // Edited every frame: the dynamic path gives each frame in flight its own copy.
        var grid = Grid();
        _gridVertices = [.. grid.Vertices];
        _grid = App.CreateMesh(grid, MeshUsage.Dynamic);
        var water = App.CreateMaterial(new Vector4(0.18f, 0.5f, 0.62f, 1));
        water.Roughness = 0.25f;
        Scene.Root.Add(new Node("Wave grid", _grid, water)).Transform.Position = new Vector3(-3.5f, 0.45f, -1.6f);

        // Grows from nothing; the GPU copies double when it outgrows them.
        _ribbon = App.CreateMesh(new MeshData(), MeshUsage.Dynamic);
        Scene.Root.Add(new Node("Growing ribbon", _ribbon, App.CreateMaterial(new Vector4(0.9f, 0.45f, 0.2f, 1))))
            .Transform.Position = new Vector3(3.4f, 0, -1.4f);

        // Changes only on request: uploaded once, and again after each change.
        _bowl = App.CreateMesh(Bowl(octagonal: false));
        _bowlNode = Scene.Root.Find("Bowl")!;
        App.GetMeshRenderer(_bowlNode)!.Mesh = _bowl;
        App.RebuildMeshCollider(_bowlNode);
    }

    public override void Update(Time time)
    {
        var t = (float)time.Total;
        Wave(t);
        Grow((int)(t * RibbonStepsPerSecond) % (RibbonSteps + 1));
        if (Pressed(Key.T))
        {
            Octagonal = !Octagonal;
            var bowl = Bowl(Octagonal);
            _bowl.SetGeometry(bowl.Vertices.ToArray(), bowl.Indices.ToArray());
            App.RebuildMeshCollider(_bowlNode);
        }
        if (Pressed(Key.S)) Saved = App.SaveMeshAsset(_grid, "Generated/wave-grid.glb");
    }

    private void Wave(float t)
    {
        var heights = _gridVertices.AsSpan();
        for (var i = 0; i < heights.Length; i++)
        {
            var p = heights[i].Position;
            var y = 0.16f * MathF.Sin(1.4f * p.X + 1.9f * t) + 0.12f * MathF.Sin(1.9f * p.Z - 1.3f * t)
                + 0.05f * MathF.Sin(3.1f * (p.X + p.Z) + 2.7f * t);
            heights[i] = heights[i] with { Position = p with { Y = y } };
        }
        _grid.SetVertices(_gridVertices);
        _grid.RecalculateNormals();
    }

    /// <summary>Adds ribbon quads up to <paramref name="target"/>, or starts over when the count wrapped.</summary>
    private void Grow(int target)
    {
        if (target < _ribbonStep)
        {
            _ribbon.SetGeometry([], []);
            _ribbonStep = 0;
        }
        if (target == _ribbonStep) return;
        _ribbon.Edit(data =>
        {
            for (; _ribbonStep < target; _ribbonStep++)
            {
                if (data.Vertices.Count == 0) AddEdge(data, 0);
                AddEdge(data, _ribbonStep + 1);
                var first = (uint)data.Vertices.Count - 4;
                var (inner, outer, nextInner, nextOuter) = (first, first + 1, first + 2, first + 3);
                data.Indices.AddRange([inner, nextInner, outer, outer, nextInner, nextOuter]);
            }
            data.ComputeNormals();
        });
    }

    private static void AddEdge(MeshData data, int step)
    {
        var angle = step * 0.21f;
        var height = 0.05f + step * 0.011f;
        var direction = new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle));
        var tangent = new Vector4(-direction.Z, 0, direction.X, 1);
        var v = step / 8f;
        data.Vertices.Add(new Vertex(direction * 0.35f + Vector3.UnitY * height, Vector3.UnitY, new Vector2(0, v), tangent));
        data.Vertices.Add(new Vertex(direction * 0.8f + Vector3.UnitY * (height + 0.04f), Vector3.UnitY, new Vector2(1, v), tangent));
    }

    private static MeshData Grid()
    {
        var data = new MeshData();
        const uint row = GridCells + 1;
        for (var j = 0; j <= GridCells; j++)
        for (var i = 0; i <= GridCells; i++)
        {
            var uv = new Vector2(i, j) / GridCells;
            var position = new Vector3((uv.X - 0.5f) * GridSize, 0, (uv.Y - 0.5f) * GridSize);
            data.Vertices.Add(new Vertex(position, Vector3.UnitY, uv * 4, new Vector4(1, 0, 0, 1)));
        }
        for (uint j = 0; j < GridCells; j++)
        for (uint i = 0; i < GridCells; i++)
        {
            var a = j * row + i;
            data.Indices.AddRange([a, a + row, a + 1, a + 1, a + row, a + row + 1]);
        }
        return data;
    }

    /// <summary>A paraboloid bowl opening upwards, round or octagonal: the two have different vertex and triangle counts.</summary>
    private static MeshData Bowl(bool octagonal)
    {
        const float radius = 1.5f;
        var segments = octagonal ? 8 : 40;
        var rings = octagonal ? 6 : 14;
        var data = new MeshData();
        for (var ring = 0; ring <= rings; ring++)
        {
            var r = radius * ring / rings;
            var level = (float)ring / rings;
            var y = 0.6f * level * level;
            for (var segment = 0; segment <= segments; segment++)
            {
                var angle = segment * MathF.Tau / segments;
                var direction = new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle));
                data.Vertices.Add(new Vertex(direction * r + Vector3.UnitY * y, Vector3.UnitY,
                    new Vector2((float)segment / segments, (float)ring / rings), new Vector4(-direction.Z, 0, direction.X, 1)));
            }
        }
        var stride = (uint)segments + 1;
        for (uint ring = 0; ring < rings; ring++)
        for (uint segment = 0; segment < segments; segment++)
        {
            var a = ring * stride + segment;
            // The innermost ring meets at the centre, where the first triangle of each quad has no area.
            if (ring > 0) data.Indices.AddRange([a, a + 1, a + stride]);
            data.Indices.AddRange([a + 1, a + stride + 1, a + stride]);
        }
        data.ComputeNormals();
        return data;
    }
}
