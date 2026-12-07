using System.Numerics;
using Vultured;
using Vultured.Physics;
using Silk.NET.Input;

internal sealed class QueriesScene : DemoScene
{
    private readonly List<PhysicsBody> _overlaps = [];
    private readonly List<DebugLine> _outline = [];
    private PhysicsWorld _world = null!;
    private PhysicsBody _movingBody = null!;
    private Node _moving = null!;
    private bool _sweep;
    private bool _overlap;

    public override string Name => "queries";
    public override string Description => "Raycast sui triangoli con UV, sweep, overlap e proiezione delle etichette.";

    protected override void OnLoad()
    {
        PlaceCamera(new(4.5f, 3.8f, 6.5f), new(0, 0.9f, 0));
        AddGround(checkered: false);
        _world = Own(new PhysicsWorld());
        _world.CreateStatic(new ColliderShape.Box(new(20, 1, 20)), new(0, -0.5f, 0)).Layer = 1;
        var blue = Paint(new(0.06f, 0.38f, 0.82f, 1), roughness: 0.29f);
        _moving = Add("Moving sphere", Shared.Sphere, blue, new(0, 1, 0), new(1.7f));
        _movingBody = _world.CreateDynamic(new ColliderShape.Sphere(0.85f), _moving.Transform.Position);
        _movingBody.IsKinematic = true;

        var orange = Paint(new(0.85f, 0.31f, 0.08f, 1), roughness: 0.35f, albedo: Shared.Checker);
        var mint = Paint(new(0.12f, 0.64f, 0.36f, 1));
        foreach (var (position, material) in new (Vector3, Material)[]
                 { (new(-2.2f, 0.65f, 0.5f), orange), (new(2.1f, 0.65f, -0.5f), mint), (new(0.1f, 0.65f, -2.6f), orange) })
        {
            var node = Add($"Query box {_world.Bodies.Count}", Shared.Cube, material, position, new(1.3f));
            node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.35f);
            _world.CreateStatic(new ColliderShape.Box(new(1.3f)), position, node.Transform.Rotation);
        }
    }

    public override void KeyDown(Key key)
    {
        if (key == Key.Q) _sweep = true;
        if (key == Key.E) _overlap = !_overlap;
    }

    public override void Update(float deltaSeconds)
    {
        _moving.Transform.Position = new(MathF.Sin((float)Time.Total * 1.3f) * 0.95f, 1.1f, 0);
        _movingBody.SetPose(_moving.Transform.Position, Quaternion.Identity);
        DrawWorldLabel(_moving.Name, _moving.Transform.Position + Vector3.UnitY * 1.05f);

        var filter = new QueryFilter { LayerMask = PhysicsLayers.Bit(0) };
        if (_sweep)
        {
            _sweep = false;
            const float sweepSeconds = 1.4f;
            var start = Scene.MainCamera.Position + Scene.MainCamera.Forward;
            var direction = Scene.MainCamera.Forward;
            var hit = _world.SphereCast(start, 0.42f, direction, 18, out var sweep, filter);
            var end = start + direction * (hit ? sweep.Distance : 18);
            DebugDraw.Sphere(end, 0.42f, new(1, 0.65f, 0.1f, 1), sweepSeconds);
            DebugDraw.Line(start, end, new(1, 0.65f, 0.1f, 1), sweepSeconds);
        }

        var label = "Move the pointer over a surface";
        if (TryPointerRay(out var ray) && Scene.Raycast(ray, out var hitResult, precision: RaycastPrecision.Triangles))
        {
            DebugDraw.Point(hitResult.Point, 0.21f, new(1, 0.92f, 0.3f, 1));
            DebugDraw.Line(hitResult.Point, hitResult.Point + hitResult.Normal * 0.65f, new(0.2f, 1, 0.7f, 1));
            label = FormattableString.Invariant($"{hitResult.Node.Name}   UV {hitResult.TexCoord.X:F2}, {hitResult.TexCoord.Y:F2}");
            if (_overlap)
            {
                _world.OverlapSphere(hitResult.Point, 1.1f, _overlaps, filter);
                _outline.Clear();
                foreach (var body in _overlaps) PhysicsDebugDraw.AddBody(body, _outline);
                var highlight = new Vector4(0.25f, 1, 0.55f, 1);
                DebugDraw.Sphere(hitResult.Point, 1.1f, highlight);
                foreach (var line in _outline) DebugDraw.Line(line.From, line.To, highlight);
                label += $"   {_overlaps.Count} overlapping";
            }
        }
        DrawHint($"Mouse  inspect UV    Q  sphere cast    E  overlap     |     {label}");
    }
}
