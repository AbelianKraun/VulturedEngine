using System.Numerics;
using Vultured;
using Vultured.Physics;
using ImGuiNET;
using Silk.NET.Input;

internal sealed class CollidersScene : DemoScene
{
    private readonly ColliderViewportTool _tool = new();
    private readonly List<(PhysicsBody Body, Node Visual)> _bodies = [];
    private readonly List<DebugLine> _lines = [];
    private PhysicsWorld _world = null!;
    private PhysicsBody _capsule = null!;
    private Material _projectile = null!;
    private float _elapsed;
    private int _liveEdits;

    public override string Name => "colliders";
    public override string Description => "Modifica offset, dimensioni e rotazione dei collider mentre PhysX simula.";

    protected override void OnLoad()
    {
        PlaceCamera(new(2.4f, 3.8f, 8.2f), new(0, 0.85f, 0));
        AddGround(new(0.27f, 0.32f, 0.38f, 1), checkered: false);
        _world = Own(new PhysicsWorld());
        _world.CreateStatic(new ColliderShape.Box(new(20, 1, 20)), new(0, -0.5f, 0)).Layer = 1;
        var stage = Paint(new(0.12f, 0.20f, 0.29f, 1), metallic: 0.35f);
        _projectile = Paint(new(0.94f, 0.48f, 0.09f, 1));
        foreach (var x in new[] { -2.6f, 0f, 2.6f })
        {
            var position = new Vector3(x, 0.15f, 0);
            var size = new Vector3(2.15f, 0.30f, 2.05f);
            Add("Platform", Shared.Cube, stage, position, size);
            _world.CreateStatic(new ColliderShape.Box(size), position).Layer = 1;
        }

        var sphere = _world.CreateDynamic(new ColliderShape.Sphere(0.55f), new(-2.6f, 0.85f, 0));
        Track("Sphere", sphere, Shared.Sphere, Paint(new(0.08f, 0.42f, 0.69f, 1)), new(1.1f));
        var boxSize = new Vector3(1.25f, 1.05f, 1.15f);
        var box = _world.CreateDynamic(new ColliderShape.Box(boxSize), new(0, 0.825f, 0));
        Track("Box", box, Shared.Cube, Paint(new(0.82f, 0.40f, 0.10f, 1)), boxSize);
        _tool.Selected = box.Colliders[0];
        _capsule = _world.CreateKinematic(new ColliderShape.Capsule(0.42f, 1.8f), new(2.6f, 1.25f, 0));
        _capsule.Colliders[0].OffsetRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -0.2f);
        Track("Capsule", _capsule, Own(Mesh.Create(Device, MeshData.Capsule(0.42f, 1.8f))),
            Paint(new(0.10f, 0.57f, 0.37f, 1)), Vector3.One);
        _bodies[^1].Visual.Transform.Rotation = _capsule.Colliders[0].OffsetRotation;
    }

    private void Track(string name, PhysicsBody body, Mesh mesh, Material material, Vector3 scale)
    {
        body.Tag = name;
        _bodies.Add((body, Add(name, mesh, material, body.Position, scale)));
    }

    public override void KeyDown(Key key)
    {
        _tool.KeyDown(key);
        if (key != Key.F) return;
        var camera = Scene.MainCamera;
        var body = _world.CreateDynamic(new ColliderShape.Sphere(0.20f), camera.Position + camera.Forward);
        body.LinearVelocity = camera.Forward * 12;
        Track("Projectile", body, Shared.Sphere, _projectile, new(0.4f));
    }

    public override void Update(float deltaSeconds)
    {
        _elapsed += deltaSeconds;
        _capsule.SetKinematicTarget(new(2.6f, 1.25f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitY, _elapsed * 0.65f));
        _world.Advance(deltaSeconds);
        var selected = _tool.Selected;
        var before = selected is null ? default : (selected.Shape, selected.Offset, selected.OffsetRotation);
        _tool.Update(App, _world);
        if (selected is not null && before != (selected.Shape, selected.Offset, selected.OffsetRotation)) _liveEdits++;
        foreach (var (body, visual) in _bodies)
        {
            visual.Transform.Position = body.Position;
            visual.Transform.Rotation = body == _capsule
                ? body.Rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -0.2f) : body.Rotation;
            foreach (var collider in body.Colliders)
            {
                _lines.Clear();
                PhysicsDebugDraw.AddCollider(collider, _lines);
                var tint = collider == _tool.Selected ? new Vector4(1, 0.88f, 0.33f, 0.82f) : new(0.29f, 0.90f, 1, 0.68f);
                foreach (var line in _lines) DebugDraw.OverlayLine(line.From, line.To, tint);
            }
        }
        if (!Options.Deterministic && _tool.Selected is { } colliderSelection)
        {
            ImGui.SetNextWindowPos(new(MathF.Max(12, App.Canvas.Size.X - 365), 12), ImGuiCond.FirstUseEver);
            ImGui.SetNextWindowSize(new(351, 0), ImGuiCond.FirstUseEver);
            if (ImGui.Begin("Collider inspector"))
            {
                ImGui.TextUnformatted(colliderSelection.Body.Tag?.ToString() ?? "Collider");
                _tool.DrawMode();
                PhysicsInspector.DrawCollider(colliderSelection);
            }
            ImGui.End();
        }

        DrawWorldLabel("Sphere", new(-2.6f, 2.10f, 0));
        DrawWorldLabel("Box", new(0, 2.10f, 0));
        DrawWorldLabel("Capsule", new(2.6f, 2.66f, 0));
        DrawHint("Left click  select / drag    4  move    5  resize    6  rotate    F  launch sphere");
    }

    public override void DrawStats()
    {
        if (!ImGui.CollapsingHeader("Collider editing")) return;
        ImGui.Text($"Tool: {_tool.Mode} | Gizmo updates: {_liveEdits}");
    }
}
