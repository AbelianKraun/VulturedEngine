using System.Numerics;
using Vultured;
using Vultured.Physics;
using Vultured.Splines;
using Silk.NET.Input;

internal sealed class WaterScene : DemoScene
{
    private sealed record Floater(PhysicsBody Body, Node Visual, float Radius, bool Spherical)
    {
        public bool Wet { get; set; }
    }

    private readonly List<Floater> _floaters = [];
    private PhysicsWorld _world = null!;
    private WaterBody _ocean = null!;
    private WaterBody _river = null!;
    private Material _ball = null!;
    private bool _drop;

    public override string Name => "water";
    public override string Description => "Oceano Gerstner, fiume estruso e increspature con corpi galleggianti.";

    protected override void OnLoad()
    {
        PlaceCamera(new(6.5f, 6.8f, 14), new(1, 0.1f, -3.1f));
        Scene.Lighting = Scene.Lighting with { CloudCoverage = 0.34f };
        _world = Own(new PhysicsWorld());
        var sea = Scene.Root.Add(new Node("Ocean")
        {
            Components = new() { Water = new WaterSettings { Shape = WaterShape.Infinite, Waves = WaterWaves.Ocean, Size = new(42, 42) } },
        });
        _ocean = sea.Runtime.Water!;
        var splashes = new ParticleEmitter(320, seed: 8)
        {
            Rate = 0,
            ConeAngle = 0.75f,
            SpeedMin = 1.8f,
            SpeedMax = 4.5f,
            LifetimeMin = 0.35f,
            LifetimeMax = 0.85f,
            StartSize = 0.065f,
            EndSize = 0.025f,
            StartColor = new(0.65f, 0.87f, 1, 0.92f),
        };
        _ocean.SplashEmitter = splashes;
        Scene.Emitters.Add(splashes);

        var route = Spline.FromPositions(SplineType.CatmullRom, closed: false,
            [new(5.5f, 0.48f, 5), new(5.8f, 0.79f, 1), new(7.5f, 1.06f, -4), new(6.2f, 1.31f, -11)]);
        var channel = SplineExtruder.Extrude(route, ExtrusionProfile.Road(2.6f, 0.08f, 0.16f, 0.18f),
            new ExtrudeOptions { Spacing = 0.28f });
        var flow = Own(new Texture(Device, 2, 2,
            [125, 225, 0, 255, 139, 238, 0, 255, 130, 212, 0, 255, 111, 235, 0, 255], srgb: false));
        // The extruded channel is already in world space, so the river node stays at the origin and draws it as water.
        var stream = Scene.Root.Add(new Node("River", Own(Mesh.Create(Device, channel)), null));
        stream.Components = stream.Components! with
        {
            Water = new WaterSettings
            {
                Shape = WaterShape.Mesh, Waves = WaterWaves.Flow, FlowRate = 1.3f,
                DeepColor = new(0.025f, 0.23f, 0.19f), Absorption = new(3.1f, 1.15f, 0.76f),
            },
        };
        _river = stream.Runtime.Water!;
        _river.FlowMap = flow;
        _river.NormalMap = Shared.Bumps;

        var stone = Paint(new(0.41f, 0.31f, 0.21f, 1), roughness: 0.94f);
        var bank = SplineExtruder.Extrude(route, ExtrusionProfile.Road(4.4f, 0.73f, 0.87f, 0.57f),
            new ExtrudeOptions { Spacing = 0.34f });
        var riverStone = Paint(new(0.23f, 0.25f, 0.22f, 1), roughness: 0.92f);
        Add("River banks", Own(Mesh.Create(Device, bank)), riverStone, new(0, -0.53f, 0));
        Add("Pier", Shared.Cube, stone, new(-4.3f, 0.52f, 1.6f), new(1.7f, 0.32f, 5.3f));
        foreach (var z in new[] { -0.7f, 0.8f, 2.3f, 3.8f })
            Add("Pier post", Shared.Cube, stone, new(-4.3f, -0.08f, z), new(0.36f, 1.3f, 0.36f));

        var orange = Paint(new(0.96f, 0.35f, 0.1f, 1), roughness: 0.43f);
        var yellow = Paint(new(0.98f, 0.67f, 0.13f, 1), roughness: 0.42f);
        _ball = Paint(new(0.9f, 0.23f, 0.13f, 1), 0.25f, 0.26f);
        AddFloater(new(-1f, 0.3f, -2f), 0.5f, orange, spherical: false);
        AddFloater(new(1.4f, 0.2f, -4), 0.44f, yellow, spherical: false);
        AddFloater(new(-2f, 0.4f, 2.4f), 0.35f, yellow, spherical: false);
    }

    private void AddFloater(Vector3 position, float radius, Material material, bool spherical)
    {
        var size = new Vector3(radius * 2);
        ColliderShape shape = spherical ? new ColliderShape.Sphere(radius) : new ColliderShape.Box(size);
        var body = _world.CreateDynamic(shape, position, density: 380);
        var visual = Add(spherical ? "Splash ball" : "Floating box", spherical ? Shared.Sphere : Shared.Cube, material, position, size);
        _floaters.Add(new Floater(body, visual, radius, spherical));
    }

    public override void KeyDown(Key key)
    {
        if (key == Key.F) _drop = true;
    }

    public override void Update(float deltaSeconds)
    {
        if (_drop)
        {
            _drop = false;
            if (_floaters.Count == 15)
            {
                var old = _floaters[3];
                Scene.Root.Remove(old.Visual);
                old.Body.Destroy();
                _floaters.RemoveAt(3);
            }
            AddFloater(Scene.MainCamera.Position + Scene.MainCamera.Forward * 8 + Vector3.UnitY * 1.5f, 0.31f, _ball, spherical: true);
        }

        foreach (var f in _floaters)
        {
            var position = f.Body.Position;
            var height = _ocean.GetHeight(position.X, position.Z);
            var depth = height - (position.Y - f.Radius);
            if (depth <= 0) { f.Wet = false; continue; }

            var velocity = f.Body.LinearVelocity;
            if (!f.Wet && f.Spherical && velocity.Y < -1f)
                _ocean.Splash(position, f.Radius * 1.6f, Math.Clamp(-velocity.Y, 1.5f, 12f));
            f.Wet = true;
            var acceleration = Math.Clamp(42f * depth - velocity.Y * 5f, 0, 38f);
            f.Body.ApplyImpulse(f.Body.Mass * deltaSeconds * new Vector3(-velocity.X * 1.4f, acceleration, -velocity.Z * 1.4f));
        }

        _world.Advance(deltaSeconds);
        foreach (var f in _floaters)
        {
            f.Body.GetInterpolatedPose(_world.Alpha, out var position, out var rotation);
            f.Visual.Transform.Position = position;
            f.Visual.Transform.Rotation = rotation;
        }
        DrawHint("F  Lascia cadere una sfera    WASD + mouse  Esplora");
    }
}
