using System.Diagnostics;
using System.Numerics;
using Vultured;
using Vultured.Physics;
using ImGuiNET;
using Silk.NET.Input;

internal sealed class RagdollScene : DemoScene
{
    private sealed record Character(Model Model, Ragdoll Rig, AnimationClip Clip, bool Walk, float Phase)
    {
        public float Time { get; set; }
        public float Travel { get; set; }
    }

    private readonly List<Character> _characters = [];
    private readonly Queue<(PhysicsBody Body, Node Node)> _projectiles = [];
    private PhysicsWorld? _world;
    private Material _projectileMaterial = null!;
    private float _impactThreshold = 10;
    private float _recoverySeconds = 1.15f;
    private int _impacts;

    public override string Name => "ragdoll";
    public override string Description => "Manichini procedurali con passaggio da animazione a ragdoll PhysX, giunti motorizzati e recupero.";

    protected override void OnLoad()
    {
        PlaceCamera(new(0.10f, 2.45f, 5.85f), new(0, 1.46f, 0));
        Scene.Lighting = Scene.Lighting with { SunDirection = new(.55f, -1, -.65f) };
        AddGround(new(.22f, .29f, .34f, 1), checkered: false);
        if (!PhysicsWorld.IsNativeAvailable) return;
        _world = Own(new PhysicsWorld());
        _world.CreateStatic(new ColliderShape.Box(new(20, 1, 20)), new(0, -.5f, 0));
        var mat = _world.CreateMaterial(.8f, .65f, .05f);
        _projectileMaterial = Paint(new(.95f, .30f, .065f, 1), metallic: .45f, roughness: .28f);
        var lane = Paint(new(.38f, .55f, .60f, 1), roughness: .8f);
        var mark = Paint(new(.78f, .53f, .17f, 1), roughness: .55f);
        Add("Front line", Shared.Cube, lane, new(0, .003f, 1.30f), new(6.6f, .006f, .035f));
        Add("Back line", Shared.Cube, lane, new(0, .003f, -1.75f), new(6.6f, .006f, .035f));
        for (var i = 0; i < 7; i++)
            Add("Center line", Shared.Cube, mark, new(0, .003f, -1.5f + .43f * i), new(.035f, .006f, .17f));
        AddCharacter(new(-1.95f, .018f, -.24f), -.28f, new(.095f, .57f, .60f, 1), true, .13f);
        AddCharacter(new(0, .018f, .10f), .03f, new(.82f, .31f, .075f, 1), false, .65f);
        AddCharacter(new(1.95f, .018f, -.28f), .29f, new(.27f, .46f, .84f, 1), true, .82f);

        void AddCharacter(Vector3 position, float yaw, Vector4 color, bool walk, float phase)
        {
            var data = RagdollHumanoid.Create(color);
            var model = Own(Model.Create(Device, Renderer, data));
            Scene.Root.Add(model.Root);
            model.Root.Transform.Position = position;
            model.Root.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
            var rig = Own(RagdollBuilder.Build(_world, model.GetSkinPose(0), RagdollHumanoid.Description,
                model.Root.WorldMatrix, mat));
            rig.ImpactThreshold = _impactThreshold;
            rig.AcceptImpactFrom = body => _projectiles.Any(projectile => projectile.Body == body);
            rig.ImpactTriggered += hit =>
            {
                _impacts++;
                Log.Info($"Ragdoll impact: {hit.ImpulseOnA.Length():F1} N·s.");
            };
            _characters.Add(new(model, rig, data.Animations[walk ? 1 : 0], walk, phase));
        }
    }

    public override void KeyDown(Key key)
    {
        if (_world is null) return;
        if (key == Key.F) Throw();
        if (key == Key.R)
        {
            if (_characters.All(character => character.Rig.Mode == RagdollMode.Ragdoll)) Recover();
            else
            {
                foreach (var character in _characters) character.Rig.EnterRagdoll();
                Log.Info("Ragdoll scene: all rigs released.");
            }
        }
        if (key == Key.G) Recover();
        if (key == Key.P)
        {
            foreach (var character in _characters) character.Rig.EnterPowered();
            Log.Info("Ragdoll scene: D6 drives enabled.");
        }
    }

    private void Recover()
    {
        var count = 0;
        foreach (var character in _characters)
        {
            if (character.Rig.Mode is RagdollMode.Animated or RagdollMode.Recovering) continue;
            character.Rig.BeginRecovery(_recoverySeconds);
            var root = character.Model.Root.Transform;
            var pelvis = character.Rig.RootBody.Position;
            root.Position = new(pelvis.X, .018f, pelvis.Z);
            count++;
        }
        if (count > 0) Log.Info($"Ragdoll scene: recovering {count} rig(s).");
    }

    private void Throw()
    {
        const float radius = .14f;
        const int maxProjectiles = 16;
        if (_projectiles.Count >= maxProjectiles)
        {
            var oldest = _projectiles.Dequeue();
            oldest.Body.Destroy();
            Scene.Root.Remove(oldest.Node);
        }
        var camera = Scene.Camera;
        var start = camera.Position + camera.Forward * .6f;
        var body = _world!.CreateDynamic(new ColliderShape.Sphere(radius), start);
        body.Mass = 1.4f;
        body.LinearVelocity = camera.Forward * 16;
        var node = Add("Impact sphere", Shared.Sphere, _projectileMaterial, start, new Vector3(radius * 2));
        _projectiles.Enqueue((body, node));
    }

    public override void Update(float deltaSeconds)
    {
        DrawHint("F  Throw sphere     R  Toggle ragdoll     G  Get up     P  Powered joints");
        if (_world is null)
        {
            DrawWorldLabel("PhysX runtime unavailable", new(0, 1.55f, 0));
            return;
        }
        var start = Stopwatch.GetTimestamp();
        foreach (var character in _characters)
        {
            character.Time += deltaSeconds;
            var root = character.Model.Root;
            if (character.Walk && character.Rig.Mode is RagdollMode.Animated or RagdollMode.Powered)
            {
                var oldTravel = MathF.Sin(character.Travel + character.Phase);
                character.Travel += deltaSeconds * 1.3f;
                var travel = MathF.Sin(character.Travel + character.Phase);
                root.Transform.Position += new Vector3(0, 0, (travel - oldTravel) * .54f);
                var yaw = character.Phase < .5f ? -.28f : .29f;
                root.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
            }
            character.Rig.SetAnimation(character.Clip, character.Time + character.Phase, root.WorldMatrix, deltaSeconds);
        }
        _world.Advance(deltaSeconds);
        foreach (var character in _characters) character.Rig.UpdateSkin();
        foreach (var (body, node) in _projectiles)
        {
            body.GetInterpolatedPose(_world.Alpha, out var position, out var rotation);
            node.Transform.Position = position;
            node.Transform.Rotation = rotation;
        }
        Renderer.Timings.Lap("Ragdoll update and physics", start);

        foreach (var character in _characters)
        {
            var rig = character.Rig;
            var root = rig.Mode == RagdollMode.Animated ? character.Model.Root.WorldMatrix.Translation : rig.RootBody.Position;
            root.Y = MathF.Max(1.05f, root.Y) + 1.12f;
            DrawWorldLabel(rig.Mode == RagdollMode.Animated ? character.Clip.Name : rig.Mode.ToString(), root);
        }
    }

    public override void DrawStats()
    {
        if (_world is null || !ImGui.CollapsingHeader("Ragdoll")) return;
        ImGui.Text($"{_characters.Sum(character => character.Rig.Bodies.Count)} bones, " +
            $"{_characters.Sum(character => character.Rig.Joints.Count)} joints, {_impacts} impact releases");
        if (ImGui.SliderFloat("Impact (N·s)", ref _impactThreshold, 1, 30))
            foreach (var character in _characters) character.Rig.ImpactThreshold = _impactThreshold;
        ImGui.SliderFloat("Get-up time (s)", ref _recoverySeconds, .15f, 3f);
    }
}
