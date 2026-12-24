using System.Numerics;
using Silk.NET.Input;
using Vultured;

/// <summary>
/// The breaking yard, away from the other stations: a ball goes through a pane of glass and into a brick wall.
/// <see cref="BreakingYard"/> builds it when R is pressed.
/// </summary>
internal sealed partial class PhysicsScene
{
    private BreakingYard _breaking = null!;

    private void BuildBreakables() =>
        _breaking = _runtime.App.AddBehaviour<BreakingYard>(Scene.Root.Add(new Node("Breaking yard")), yard =>
        {
            (yard.Cube, yard.Ball) = (Shared.Cube, Shared.Sphere);
            yard.Paint = (color, metallic, roughness) => Paint(color, metallic, roughness);
        });

    private void DrawBreakingLabels()
    {
        if (!_breaking.IsOpen) return;
        foreach (var node in new[] { _breaking.Pane, _breaking.Wall, _breaking.Crate })
        {
            var breakable = _runtime.App.GetBreakable(node)!;
            DrawWorldLabel($"{node.Name.ToUpperInvariant()}  {breakable.Attached.Count} of {breakable.PieceCount} pieces", node.WorldMatrix.Translation with { Y = 0.05f } + new Vector3(0, 0, 1.7f));
        }
    }
}

/// <summary>
/// Cuts a pane, a wall and a crate into pieces in script and throws a ball at them. R opens the yard or goes back; there 7
/// throws another ball, 8 sets off an explosion at the wall, 9 shatters the crate and 0 puts everything together again.
/// </summary>
internal sealed class BreakingYard : KeyScript
{
    public static readonly Vector3 Place = new(0, 0, -120);

    public Mesh Cube = null!, Ball = null!;
    public Func<Vector4, float, float, Material> Paint = null!;

    private readonly List<Node> _built = [];
    private readonly Dictionary<string, FractureData> _cuts = [];
    private (Vector3 Position, float Yaw, float Pitch) _view;

    public bool IsOpen => _built.Count > 0;
    public Node Pane { get; private set; } = null!;
    public Node Wall { get; private set; } = null!;
    public Node Crate { get; private set; } = null!;

    public override void Start()
    {
        Surface("glass", new(0.75f, 0.90f, 0.95f, 1), "ice-hit-1", "ice-hit-2");
        Surface("brick", new(0.70f, 0.55f, 0.45f, 1), "stone-hit-1", "stone-hit-2");
        Surface("crate", new(0.70f, 0.50f, 0.28f, 1), "wood-hit-1", "wood-hit-2");
        App.Materials.Register("brick inside", Paint(new(0.78f, 0.62f, 0.50f, 1), 0, 0.95f));
        App.Materials.Register("crate inside", Paint(new(0.86f, 0.68f, 0.42f, 1), 0, 0.8f));
        App.Breakables.Broken += Note;

        void Surface(string name, Vector4 dust, params string[] sounds)
        {
            App.Prefabs.Register($"{name} dust", new Node($"{name} dust")
            {
                Components = new()
                {
                    Particles = new()
                    {
                        Burst = 30, Rate = 0, Capacity = 32, LifetimeMin = 0.4f, LifetimeMax = 1.1f, ConeAngle = 1.2f, SpeedMin = 0.5f, SpeedMax = 2.4f, Drag = 2,
                        Gravity = new(0, -3, 0), StartSize = 0.08f, EndSize = 0.02f, StartColor = dust, EndColor = dust with { W = 0 },
                    },
                },
            });
            App.Surfaces.Types.Register(name, new() { Tint = dust, Breaks = new() { Clips = sounds, MinPitch = 0.7f, MaxPitch = 0.9f }, BreakPrefab = $"{name} dust" });
        }
    }

    public override void Stop() => App.Breakables.Broken -= Note;

    private static void Note(BreakEvent broken) => Log.Info(
        $"Breaking demo: {Count(broken.Pieces.Count, "piece")} came off the {broken.Node.Name} in {Count(broken.Debris.Count, "part")}{(broken.By is { } by ? $", hit by the {by.Name}" : "")}.");

    private static string Count(int number, string what) => $"{number} {what}{(number == 1 ? "" : "s")}";

    public override void Update(Time time)
    {
        if (Pressed(Key.R))
        {
            if (IsOpen) Close();
            else Open();
        }
        if (!IsOpen) return;
        if (Pressed(Key.Number7)) Throw();
        if (Pressed(Key.Number8)) App.Explode(Wall.WorldMatrix.Translation + new Vector3(-0.6f, 0, 0), 2.5f, 900);
        if (Pressed(Key.Number9)) Log.Info($"Breaking demo: Behaviour shattered the crate into {App.GetBreakable(Crate)!.Shatter(new(0, 60, 0))} pieces.");
        if (!Pressed(Key.Number0)) return;
        foreach (var node in new[] { Pane, Wall, Crate }) App.GetBreakable(node)!.Repair();
        Log.Info($"Breaking demo: Behaviour repaired everything, {App.Breakables.Debris.Count} parts are left.");
    }

    private void Open()
    {
        var floor = new Node("Floor", Cube, Paint(new(0.42f, 0.47f, 0.52f, 1), 0, 0.8f)) { Transform = { Scale = new(14, 0.2f, 6) } };
        floor.Components = floor.Components! with { Body = new() };
        Add(floor, new(0, -0.1f, 0));

        // A frame holds the pane on all four sides; the wall stands on the ground and breaks off in chunks.
        var glass = Paint(new(0.55f, 0.80f, 0.90f, 0.4f), 0, 0.08f);
        glass.AlphaMode = AlphaMode.Blend;
        Pane = Breakable("Pane", new(0.04f, 2, 2.4f), glass, new() { Pieces = 70, Seed = 4 },
            new() { Strength = 12, Radius = 0.45f, AnchorSides = AnchorSides.Bottom | AnchorSides.Top | AnchorSides.Front | AnchorSides.Back, Density = 2500, Surface = "glass" });
        Wall = Breakable("Wall", new(0.24f, 2.2f, 3), Paint(new(0.60f, 0.24f, 0.16f, 1), 0, 0.85f), new() { Pieces = 90, Seed = 7, Chunks = 24 },
            new() { Strength = 90, ChunkStrength = 2, Radius = 0.7f, Density = 1800, Surface = "brick", InteriorMaterial = "material:brick inside" });
        Crate = Breakable("Crate", new(0.8f), Paint(new(0.55f, 0.34f, 0.15f, 1), 0, 0.7f), new() { Pieces = 24, Seed = 2 },
            new() { Strength = 60, Surface = "crate", InteriorMaterial = "material:crate inside" }, new() { Motion = BodyMotion.Dynamic, Mass = 30, Shape = BodyShape.ConvexMesh });
        Add(Pane, new(-2.2f, 1.1f, 0));
        Add(Wall, new(0.6f, 1.1f, 0));
        Add(Crate, new(3.4f, 0.4f, 0));
        foreach (var (position, size) in new[] { (new Vector3(-2.2f, 0.05f, 0), new Vector3(0.14f, 0.1f, 2.6f)), (new(-2.2f, 2.15f, 0), new(0.14f, 0.1f, 2.6f)),
                     (new(-2.2f, 1.1f, -1.25f), new(0.14f, 2.2f, 0.1f)), (new(-2.2f, 1.1f, 1.25f), new(0.14f, 2.2f, 0.1f)) })
        {
            var bar = new Node("Frame", Cube, Paint(new(0.16f, 0.17f, 0.19f, 1), 0.6f, 0.4f)) { Transform = { Scale = size } };
            Add(bar, position);
        }

        var camera = Scene.MainCamera;
        _view = (camera.Position, camera.Yaw, camera.Pitch);
        camera.Position = Place + new Vector3(-4.6f, 3.4f, 6);
        camera.LookAt(Place + new Vector3(0.3f, 0.7f, 0));
        Log.Info($"Breaking demo: Behaviour cut a pane into {_cuts["Pane"].Pieces.Count} pieces, a wall into {_cuts["Wall"].Pieces.Count} in {_cuts["Wall"].Chunks} chunks and a crate into {_cuts["Crate"].Pieces.Count}.");
        Throw();
    }

    private Node Breakable(string name, Vector3 size, Material material, FractureSettings cut, BreakableSettings settings, BodySettings? body = null)
    {
        var mesh = new MeshData();
        foreach (var vertex in MeshData.Cube().Vertices) mesh.Vertices.Add(vertex with { Position = vertex.Position * size });
        mesh.Indices.AddRange(MeshData.Cube().Indices);
        var node = new Node(name, App.CreateMesh(mesh), material);
        node.Components = node.Components! with { Body = body ?? new() { BoxSize = size }, Breakable = settings };
        // The pieces are cut once and kept for the next time the yard opens. A game would cut them in the editor.
        if (_cuts.TryGetValue(name, out var known)) App.GetBreakable(node)!.Fracture = known;
        else _cuts[name] = App.Breakables.Fracture(node, cut);
        return node;
    }

    private void Throw()
    {
        var ball = new Node("Ball", Ball, Paint(new(0.10f, 0.10f, 0.12f, 1), 0.8f, 0.3f)) { Transform = { Scale = new(0.5f) } };
        ball.Components = ball.Components! with
        {
            Body = new() { Motion = BodyMotion.Dynamic, Shape = BodyShape.Sphere, Mass = 60, CollisionDetection = CollisionDetection.Continuous, AngularDamping = 0.5f },
        };
        Add(ball, new(-5.5f, 1.2f, 0.1f));
        App.GetBody(ball)!.LinearVelocity = new(15, 1.6f, 0);
    }

    private void Close()
    {
        App.Breakables.ClearDebris();
        foreach (var node in _built) App.Destroy(node);
        _built.Clear();
        Log.Info("Breaking demo: Behaviour removed the yard.");
        (Scene.MainCamera.Position, Scene.MainCamera.Yaw, Scene.MainCamera.Pitch) = _view;
    }

    private Node Add(Node node, Vector3 position)
    {
        node.Transform.Position = Place + position;
        _built.Add(node);
        return App.Spawn(node);
    }
}
