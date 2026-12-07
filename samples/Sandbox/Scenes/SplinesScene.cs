using System.Numerics;
using Vultured;
using Vultured.Physics;
using Vultured.Splines;
using Silk.NET.Input;

internal sealed class SplinesScene : DemoScene
{
    private static readonly Vector3[] Route =
    [
        new(-6.0f, 0.6f, 3.2f), new(-6.5f, 0.9f, -1.6f), new(-3.2f, 1.15f, -4.7f),
        new(1.0f, 0.75f, -3.1f), new(5.4f, 0.65f, -4.2f), new(6.6f, 0.65f, 0.2f),
        new(3.2f, 0.80f, 4.0f), new(-0.2f, 0.55f, 2.4f),
    ];

    private readonly List<(PhysicsBody Body, Node Visual)> _balls = [];
    private readonly TrailEmitter _trail = new() { Width = 0.24f, MaxAge = 1.8f, MinDistance = 0.10f, MaxLength = 6f };
    private PhysicsWorld _world = null!;
    private PhysicsBody? _roadBody;
    private Spline _spline = null!;
    private SplineFollower _follower = null!;
    private Material _ballMaterial = null!;
    private Node _road = null!;
    private Node _leftRail = null!;
    private Node _rightRail = null!;
    private bool _ride;

    public override string Name => "splines";
    public override string Description => "Pista estrusa con guardrail deformati, auto su spline, scia e collisioni sul tracciato.";
    public override bool FreeCamera => !_ride;

    protected override void OnLoad()
    {
        Overview();
        AddGround(new(0.20f, 0.32f, 0.26f, 1), checkered: false);
        _world = Own(new PhysicsWorld());
        _world.CreateStatic(new ColliderShape.Box(new(20, 1, 20)), new(0, -0.5f, 0));
        var pavement = Paint(new(0.16f, 0.20f, 0.24f, 1), roughness: 0.93f);
        var metal = Paint(new(0.72f, 0.77f, 0.82f, 1), metallic: 0.48f);
        _road = Scene.Root.Add(new Node("Road", null, pavement));
        _leftRail = Scene.Root.Add(new Node("Left guardrail", null, metal));
        _rightRail = Scene.Root.Add(new Node("Right guardrail", null, metal));

        _spline = Spline.FromPositions(SplineType.CatmullRom, closed: true, Route);
        _spline.AutoSmoothHandles();
        var car = Scene.Root.Add(new Node("Spline car"));
        AddPart(car, "Chassis", Paint(new(0.93f, 0.22f, 0.06f, 1), metallic: 0.25f), new(0, 0.24f, 0), new(0.85f, 0.33f, 1.34f));
        AddPart(car, "Cabin", Paint(new(0.11f, 0.26f, 0.35f, 1), metallic: 0.35f), new(0, 0.49f, -0.19f), new(0.67f, 0.25f, 0.65f));
        var tires = Paint(new(0.045f, 0.052f, 0.06f, 1), roughness: 0.9f);
        foreach (var x in new[] { -0.43f, 0.43f })
        foreach (var z in new[] { -0.43f, 0.43f })
            AddPart(car, "Tire", tires, new(x, 0.19f, z), new(0.16f, 0.31f, 0.32f));

        _ballMaterial = Paint(new(0.93f, 0.58f, 0.09f, 1), metallic: 0.25f);
        _follower = new SplineFollower(_spline) { Target = car, Speed = 3.8f };
        RebuildRoad();
    }

    private void AddPart(Node parent, string name, Material material, Vector3 position, Vector3 size)
    {
        var node = parent.Add(new Node(name, Shared.Cube, material));
        node.Transform.Position = position;
        node.Transform.Scale = size;
    }

    private void RebuildRoad()
    {
        var surface = SplineExtruder.Extrude(_spline, ExtrusionProfile.Road(2.4f, 0.12f, 0.24f, 0.32f),
            new ExtrudeOptions { Spacing = 0.25f });
        _roadBody?.Destroy();
        _roadBody = _world.CreateStaticMesh(surface);
        ReplaceMesh(_road, surface);

        var module = MeshData.Cube();
        for (var i = 0; i < module.Vertices.Count; i++)
        {
            var vertex = module.Vertices[i];
            module.Vertices[i] = vertex with { Position = vertex.Position * new Vector3(0.46f, 0.12f, 0.10f) };
        }
        ReplaceMesh(_leftRail, SplineDeformer.Deform(_spline, module, new DeformOptions { Offset = new(-1.32f, 0.36f) }));
        ReplaceMesh(_rightRail, SplineDeformer.Deform(_spline, module, new DeformOptions { Offset = new(1.32f, 0.36f) }));
        _trail.Clear();
    }

    private void ReplaceMesh(Node node, MeshData data)
    {
        var old = node.MeshRenderer!.Mesh;
        node.MeshRenderer!.Mesh = Mesh.Create(Device, data);
        old?.Dispose();
    }

    protected override void OnUnload()
    {
        _road.MeshRenderer!.Mesh?.Dispose();
        _leftRail.MeshRenderer!.Mesh?.Dispose();
        _rightRail.MeshRenderer!.Mesh?.Dispose();
    }

    private void Overview() => PlaceCamera(new(1.5f, 12.5f, 12.3f), new(0, 0.1f, 0));

    public override void KeyDown(Key key)
    {
        switch (key)
        {
            case Key.F:
                var position = _follower.Frame.Position + Vector3.UnitY * 3.8f;
                var ball = _world.CreateDynamic(new ColliderShape.Sphere(0.25f), position);
                var visual = Add("Dropped ball", Shared.Sphere, _ballMaterial, position, new(0.50f));
                _balls.Add((ball, visual));
                break;
            case Key.V:
                _ride = !_ride;
                if (!_ride) Overview();
                break;
            case Key.T:
                _spline.Type = _spline.Type switch
                {
                    SplineType.CatmullRom => SplineType.Bezier,
                    SplineType.Bezier => SplineType.Linear,
                    _ => SplineType.CatmullRom,
                };
                _follower.Distance %= _spline.Length;
                RebuildRoad();
                break;
        }
    }

    public override void Update(float deltaSeconds)
    {
        _world.Advance(deltaSeconds);
        foreach (var (body, visual) in _balls)
        {
            body.GetInterpolatedPose(_world.Alpha, out var position, out var rotation);
            visual.Transform.Position = position;
            visual.Transform.Rotation = rotation;
        }
        _follower.Update(deltaSeconds);
        var frame = _follower.Frame;
        if (_ride)
            PlaceCamera(frame.Position + frame.Up * 1.29f - frame.Tangent * 1.9f,
                _spline.GetPositionAtDistance((_follower.Distance + 3.3f) % _spline.Length) + frame.Up * 0.55f);

        _trail.Update(deltaSeconds, frame.Position + frame.Up * 0.25f - frame.Tangent * 0.68f);
        _trail.Build(Scene.MainCamera.Position);
        for (var i = 2; i < _trail.Vertices.Count; i += 2)
        {
            var previous = (_trail.Vertices[i - 2].Position + _trail.Vertices[i - 1].Position) / 2;
            var current = (_trail.Vertices[i].Position + _trail.Vertices[i + 1].Position) / 2;
            DebugDraw.Line(previous, current, new(1, 0.58f, 0.16f, 1));
        }
        DrawHint($"F  drop a ball    V  {(_ride ? "overview" : "ride camera")}    T  change spline     |     {_spline.Type}");
    }
}
