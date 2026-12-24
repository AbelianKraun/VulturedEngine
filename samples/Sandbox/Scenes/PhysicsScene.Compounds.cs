using System.Numerics;
using Silk.NET.Input;
using Vultured;
using Vultured.Physics;

/// <summary>
/// The compound yard, away from the other stations: bodies of several shapes, put together by hand and split from a mesh.
/// <see cref="CompoundYard"/> builds it when K is pressed.
/// </summary>
internal sealed partial class PhysicsScene
{
    private CompoundYard _compounds = null!;

    private void BuildCompounds() =>
        _compounds = _runtime.App.AddBehaviour<CompoundYard>(Scene.Root.Add(new Node("Compound yard")), yard =>
        {
            (yard.Cube, yard.Ball) = (Shared.Cube, Shared.Sphere);
            (yard.Chair, yard.Bowl) = (Own(Mesh.Create(Device, CompoundYard.ChairMesh())), Own(Mesh.Create(Device, CompoundYard.BowlMesh())));
            yard.Paint = (color, metallic, roughness) => Paint(color, metallic, roughness);
        });

    private void DrawCompoundLabels()
    {
        if (!_compounds.IsOpen) return;
        _compounds.DrawShapes();
        Label("CHAIR OF 6 SHAPES", _compounds.BuiltChair, -4.8f);
        Label("CHAIR SPLIT FROM ITS MESH", _compounds.SplitChair, -1.7f);
        Label(_compounds.IsBottomOpen ? "TUB, ITS BOTTOM SWITCHED OFF" : "TUB OF CHILD NODES", _compounds.Tub, 1.6f);
        Label("BOWL SPLIT FROM ITS MESH", _compounds.SplitBowl, 4.9f);

        void Label(string text, Node node, float x)
        {
            var body = _runtime.App.GetBody(node)!;
            var hulls = body.Colliders.Sum(collider => collider.Shape is ColliderShape.ConvexPieces pieces ? pieces.Hulls.Count : 0);
            var weight = body.IsDynamic ? FormattableString.Invariant($"{body.Mass:0.0} kg") : "static";
            DrawWorldLabel($"{text}  {weight}{(hulls > 0 ? $", {hulls} hulls" : "")}", CompoundYard.Place + new Vector3(x, 0.05f, 2.1f));
        }
    }
}

/// <summary>
/// Builds bodies from several colliders and changes them while they simulate. K opens the yard or goes back, T switches the
/// bottom of the tub on or off, M shows or hides the shapes. What a ball lands on goes to the log by the name of the shape.
/// </summary>
internal sealed class CompoundYard : KeyScript
{
    public static readonly Vector3 Place = new(0, 0, -80);

    public Mesh Cube = null!, Ball = null!, Chair = null!, Bowl = null!;
    public Func<Vector4, float, float, Material> Paint = null!;

    private readonly List<Node> _built = [];
    private readonly List<DebugLine> _lines = [];
    private bool _showShapes = true;
    private (Vector3 Position, float Yaw, float Pitch) _view;

    public bool IsOpen => _built.Count > 0;
    public bool IsBottomOpen { get; private set; }
    public Node BuiltChair { get; private set; } = null!;
    public Node SplitChair { get; private set; } = null!;
    public Node Tub { get; private set; } = null!;
    public Node SplitBowl { get; private set; } = null!;

    public override void Update(Time time)
    {
        if (Pressed(Key.K))
        {
            if (IsOpen) Close();
            else Open();
        }
        if (Pressed(Key.M)) _showShapes = !_showShapes;
        if (!IsOpen || !Pressed(Key.T)) return;
        IsBottomOpen = !IsBottomOpen;
        App.GetBody(Tub)!.FindCollider("Bottom")!.Enabled = !IsBottomOpen;
        Log.Info($"Compound demo: Behaviour switched the bottom of the tub {(IsBottomOpen ? "off" : "on")}.");
    }

    private void Open()
    {
        var wood = Paint(new(0.62f, 0.36f, 0.16f, 1), 0, 0.6f);
        var blue = Paint(new(0.05f, 0.43f, 0.77f, 1), 0, 0.4f);
        var clay = Paint(new(0.80f, 0.33f, 0.18f, 1), 0, 0.7f);
        var ball = Paint(new(0.95f, 0.85f, 0.25f, 1), 0, 0.3f);
        var floor = new Node("Floor", Cube, Paint(new(0.42f, 0.47f, 0.52f, 1), 0, 0.8f)) { Transform = { Scale = new(14, 0.2f, 5) } };
        floor.Components = floor.Components! with { Body = new() };
        Add(floor, new(0, -0.1f, 0));

        // The Body component brings no shape: the chair is the list, and it weighs what the list encloses.
        BuiltChair = Add(Drawn("Chair", Chair, wood, new() { Motion = BodyMotion.Dynamic, Shape = BodyShape.None, Density = 300 },
            new() { Shapes = [.. ChairParts.Select(part => new ColliderSettings { Name = part.Name, Offset = part.Center, BoxSize = part.Size })] }), new(-4.8f, 0.4f, 0));
        SplitChair = Add(Drawn("Split chair", Chair, blue, new() { Motion = BodyMotion.Dynamic, Shape = BodyShape.ConvexPieces, Density = 300 }), new(-1.7f, 0.4f, 0));

        // Each stave is a node below the tub that draws a box and holds the collider for it.
        Tub = new Node("Tub") { Components = new() { Body = new() { Shape = BodyShape.None }, Colliders = new() { Shapes = [new() { Name = "Bottom", BoxSize = new(1.3f, 0.1f, 1.3f), Offset = new(0, 0.75f, 0) }] } } };
        const int staves = 12;
        for (var index = 0; index < staves; index++)
        {
            var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Tau * index / staves);
            var stave = new Node($"Stave {index}", Cube, index % 2 == 0 ? wood : clay);
            stave.Components = stave.Components! with { Colliders = new() };
            (stave.Transform.Position, stave.Transform.Rotation, stave.Transform.Scale) = (Vector3.Transform(new(0, 1.05f, 0.75f), turn), turn, new(0.42f, 0.8f, 0.08f));
            Tub.Add(stave);
        }
        Add(Tub, new(1.6f, 0, 0));
        SplitBowl = Add(Drawn("Bowl", Bowl, clay, new() { Motion = BodyMotion.Dynamic, Shape = BodyShape.ConvexPieces, Density = 700, Decomposition = new() { MaxHulls = 24 } }), new(4.9f, 0.02f, 0));

        for (var index = 0; index < 5; index++)
        {
            var at = new Vector3(0.22f * MathF.Cos(index * 2.4f), 1.9f + 0.4f * index, 0.22f * MathF.Sin(index * 2.4f));
            Drop(ball, at + new Vector3(1.6f, 0, 0));
            Drop(ball, at + new Vector3(4.9f, 0, 0));
        }
        Drop(ball, new(-4.8f, 1.6f, 0.05f));
        Drop(ball, new(-1.7f, 1.6f, 0.05f));
        IsBottomOpen = false;

        var camera = Scene.MainCamera;
        _view = (camera.Position, camera.Yaw, camera.Pitch);
        camera.Position = Place + new Vector3(0, 5.2f, 6.2f);
        camera.LookAt(Place + new Vector3(0, 0.45f, 0));
        Log.Info(FormattableString.Invariant($"Compound demo: Behaviour built a chair of {App.GetBody(BuiltChair)!.Colliders.Count} shapes and {App.GetBody(BuiltChair)!.Mass:0.0} kg, its mesh in {Hulls(SplitChair)} hulls and {App.GetBody(SplitChair)!.Mass:0.0} kg, a tub of {App.GetBody(Tub)!.Colliders.Count} shapes and a bowl of {Hulls(SplitBowl)} hulls."));
    }

    private void Close()
    {
        foreach (var node in _built) App.Destroy(node);
        _built.Clear();
        Log.Info("Compound demo: Behaviour removed the yard.");
        (Scene.MainCamera.Position, Scene.MainCamera.Yaw, Scene.MainCamera.Pitch) = _view;
    }

    /// <summary>The outline of every shape; each hull of a split mesh has its own colour.</summary>
    public void DrawShapes()
    {
        if (!_showShapes) return;
        foreach (var node in new[] { BuiltChair, SplitChair, Tub, SplitBowl })
        {
            // Where the node is drawn: between two steps the body itself is a little ahead of it.
            if (!Matrix4x4.Decompose(node.WorldMatrix, out _, out var rotation, out var position)) continue;
            foreach (var collider in App.GetBody(node)!.Colliders)
            {
                if (!collider.Enabled) continue;
                var shapes = collider.Shape is ColliderShape.ConvexPieces pieces ? pieces.Hulls.Select(hull => (ColliderShape)new ColliderShape.ConvexPieces([hull])).ToArray() : [collider.Shape];
                for (var index = 0; index < shapes.Length; index++)
                {
                    _lines.Clear();
                    PhysicsDebugDraw.AddShape(shapes[index], position + Vector3.Transform(collider.Offset, rotation), rotation * collider.OffsetRotation, _lines);
                    var color = shapes.Length == 1 ? new Vector4(0.15f, 0.83f, 0.98f, 1) : Hue(index * 0.618034f % 1);
                    foreach (var line in _lines) DebugDraw.Line(line.From, line.To, color);
                }
            }
        }

        static Vector4 Hue(float hue) => new(Channel(hue), Channel(hue + 2 / 3f), Channel(hue + 1 / 3f), 1);
        static float Channel(float hue) => 0.35f + 0.65f * Math.Clamp(MathF.Abs(hue % 1 * 6 - 3) - 1, 0, 1);
    }

    private int Hulls(Node node) => App.GetBody(node)!.Colliders.Sum(collider => collider.Shape is ColliderShape.ConvexPieces pieces ? pieces.Hulls.Count : 0);

    private static Node Drawn(string name, Mesh mesh, Material material, BodySettings body, CollidersSettings? colliders = null)
    {
        var node = new Node(name, mesh, material);
        node.Components = node.Components! with { Body = body, Colliders = colliders };
        return node;
    }

    private void Drop(Material material, Vector3 position)
    {
        var node = Drawn("Ball", Ball, material, new() { Motion = BodyMotion.Dynamic, Shape = BodyShape.Sphere, Density = 400, Restitution = 0.2f, AngularDamping = 1.5f });
        node.Transform.Scale = new(0.3f);
        App.AddBehaviour<LandingLog>(Add(node, position));
    }

    private Node Add(Node node, Vector3 position)
    {
        node.Transform.Position = Place + position;
        _built.Add(node);
        return App.Spawn(node);
    }

    /// <summary>Logs the first shape a ball lands on.</summary>
    private sealed class LandingLog : Behaviour
    {
        private bool _landed;

        public override void OnCollisionEnter(Collision collision)
        {
            if (_landed || collision.Other?.Name == "Ball") return;
            _landed = true;
            Log.Info($"Compound demo: a ball landed on the {collision.Collider} of the {collision.Other?.Name}.");
        }
    }

    private static readonly (string Name, Vector3 Center, Vector3 Size)[] ChairParts =
    [
        ("Seat", new(0, 0.5f, 0), new(0.8f, 0.1f, 0.8f)), ("Back", new(0, 0.95f, -0.35f), new(0.8f, 0.8f, 0.1f)),
        ("Leg", new(-0.33f, 0.225f, -0.33f), new(0.12f, 0.45f, 0.12f)), ("Leg", new(0.33f, 0.225f, -0.33f), new(0.12f, 0.45f, 0.12f)),
        ("Leg", new(-0.33f, 0.225f, 0.33f), new(0.12f, 0.45f, 0.12f)), ("Leg", new(0.33f, 0.225f, 0.33f), new(0.12f, 0.45f, 0.12f)),
    ];

    public static MeshData ChairMesh()
    {
        var mesh = new MeshData();
        foreach (var (_, center, size) in ChairParts)
        {
            var first = (uint)mesh.Vertices.Count;
            var cube = MeshData.Cube();
            foreach (var vertex in cube.Vertices) mesh.Vertices.Add(vertex with { Position = vertex.Position * size + center });
            foreach (var index in cube.Indices) mesh.Indices.Add(first + index);
        }
        return mesh;
    }

    /// <summary>A half sphere with a wall, open at the top, standing on its lowest point.</summary>
    public static MeshData BowlMesh(float radius = 0.9f, float wall = 0.1f, int around = 40, int down = 12)
    {
        var mesh = new MeshData();
        Shell(radius, inside: false);
        Shell(radius - wall, inside: true);
        var inner = (uint)((around + 1) * (down + 1));
        // The rim has its own vertices, so that it is shaded flat.
        var rim = (uint)mesh.Vertices.Count;
        for (var i = 0; i <= around; i++)
        {
            mesh.Vertices.Add(mesh.Vertices[i] with { Normal = Vector3.UnitY });
            mesh.Vertices.Add(mesh.Vertices[(int)inner + i] with { Normal = Vector3.UnitY });
        }
        for (uint i = 0; i < around; i++) mesh.Indices.AddRange([rim + 2 * i, rim + 2 * i + 1, rim + 2 * i + 2, rim + 2 * i + 2, rim + 2 * i + 1, rim + 2 * i + 3]);
        return mesh;

        void Shell(float size, bool inside)
        {
            var first = (uint)mesh.Vertices.Count;
            for (var j = 0; j <= down; j++)
                for (var i = 0; i <= around; i++)
                {
                    var (sinA, cosA) = MathF.SinCos(MathF.Tau * (i % around) / around);
                    var (sinB, cosB) = MathF.SinCos(MathF.PI / 2 * j / down);
                    var direction = new Vector3(cosA * cosB, -sinB, sinA * cosB);
                    mesh.Vertices.Add(new(direction * size + new Vector3(0, radius, 0), inside ? -direction : direction, new((float)i / around, (float)j / down), default));
                }
            for (uint j = 0; j < down; j++)
                for (uint i = 0; i < around; i++)
                {
                    var a = first + j * (uint)(around + 1) + i;
                    var b = a + (uint)around + 1;
                    mesh.Indices.AddRange(inside ? [a, b, a + 1, a + 1, b, b + 1] : [a, a + 1, b, a + 1, b + 1, b]);
                }
        }
    }
}
