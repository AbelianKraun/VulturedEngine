using System.Numerics;
using Vultured;
using Vultured.Physics;
using Vultured.Splines;
using Silk.NET.Input;

/// <summary>
/// One sea under rain, seen from a quay. The sea is an infinite Water component whose preset switches between FFT
/// (realistic), stylized and Gerstner waves; boxes and dropped spheres float on it through their own physics world, buoys
/// ride it beside a sandbar, and an extruded river flows into it. On the quay a pool cut into the paving (Rectangle,
/// Still) has a Ripple fountain and a ball that splashes it through its physics body, and puddles in the dips of the paving
/// (Circle, Still) ring under the rain while a behaviour fills and splashes them.
/// </summary>
internal sealed class WaterScene : DemoScene
{
    private sealed record Floater(PhysicsBody Body, Node Visual, float Radius, bool Spherical)
    {
        public bool Wet { get; set; }
    }

    /// <summary>Where the quay's paving origin sits: its edge drops to the sea at local z = -5.</summary>
    internal static readonly Vector3 QuayOrigin = new(0, 1.3f, 14);
    internal static readonly (Vector2 Center, float Radius, float Depth)[] Puddles =
    [
        (new(-3.4f, 2.6f), 1.5f, 0.14f),
        (new(-0.9f, 4.6f), 1.0f, 0.1f),
        (new(3.4f, 3.1f), 1.1f, 0.11f),
        (new(1.6f, 6.1f), 0.8f, 0.09f),
    ];
    internal static readonly Vector2 PoolCenter = new(0.6f, -0.9f);
    internal static readonly Vector2 PoolHalf = new(2.6f, 1.25f);
    /// <summary>Centre of the liquid tank's inner floor, on a plinth behind the quay camera; its open side faces −Z.</summary>
    internal static readonly Vector3 TankOrigin = new(0, 1.5f, 40);
    /// <summary>Half-extents of the space inside the tank walls, above <see cref="TankOrigin"/>.</summary>
    internal static readonly Vector3 TankHalf = new(1.2f, 0.7f, 0.5f);
    internal static readonly Vector3 DamCenter = TankOrigin + new Vector3(-0.83f, 0.57f, 0);
    internal static readonly Vector3 DamSize = new(0.68f, 1.1f, 0.94f);

    private readonly List<Floater> _floaters = [];
    private PhysicsWorld _world = null!;
    private WaterBody _sea = null!;
    private Material _ball = null!;
    private Node[] _buoys = [];
    private SceneRuntime _runtime = null!;
    private bool _drop;
    private bool _tankView;

    public override string Name => "water";
    public override string Description =>
        "One sea with FFT, stylized and Gerstner waves, floating bodies, buoys, a flowing river, a quay with a pool and puddles rippled by rain, scripts and physics, and a tank of simulated liquid. J switches to physical twilight, T looks at the tank.";

    protected override void OnLoad()
    {
        PlaceCamera(new(0.5f, 6.6f, 27.5f), new(0.2f, 0.3f, -0.5f));
        Scene.MainCamera.Far = 1400;
        Scene.Lighting = Scene.Lighting with { CloudCoverage = 0.34f };
        SetSun(new(-0.15f, -0.22f, 1), new(4.5f, 3.75f, 2.85f));
        Scene.Weather = new WeatherSystem(WeatherPreset.Rain, seed: 11);
        // The puddles mirror the quay through the scene's screen-space reflections.
        Scene.Rendering.ScreenSpace.Reflections = true;
        _world = Own(new PhysicsWorld());

        // Ripples and splashes run in the 64 m square around the node.
        var sea = Scene.Root.Add(new Node("Sea")
        {
            Components = new()
            {
                Water = new WaterSettings
                {
                    Shape = WaterShape.Infinite, Size = new(64, 64), Waves = WaterWaves.Ocean,
                    Preset = WaterPreset.Realistic, WindDirectionDegrees = 64, WindSpeed = 17,
                },
            },
        });
        sea.Transform.Position = new(0, 0, -2);
        _sea = sea.Runtime.Water!;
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
        _sea.SplashEmitter = splashes;
        Scene.Emitters.Add(splashes);

        LoadRiver();
        LoadCoast();
        LoadQuay();
        LoadTank();

        var stone = Paint(new(0.41f, 0.31f, 0.21f, 1), roughness: 0.94f);
        Add("Pier", Shared.Cube, stone, new(-4.3f, 0.52f, 1.6f), new(1.7f, 0.32f, 5.3f));
        foreach (var z in new[] { -0.7f, 0.8f, 2.3f, 3.8f })
            Add("Pier post", Shared.Cube, stone, new(-4.3f, -0.08f, z), new(0.36f, 1.3f, 0.36f));
        var orange = Paint(new(0.96f, 0.35f, 0.1f, 1), roughness: 0.43f);
        var yellow = Paint(new(0.98f, 0.67f, 0.13f, 1), roughness: 0.42f);
        _ball = Paint(new(0.9f, 0.23f, 0.13f, 1), 0.25f, 0.26f);
        AddFloater(new(-1f, 0.3f, -2f), 0.5f, orange, spherical: false);
        AddFloater(new(1.4f, 0.2f, -4), 0.44f, yellow, spherical: false);
        AddFloater(new(-2f, 0.4f, 2.4f), 0.35f, yellow, spherical: false);

        _runtime = Own(new SceneRuntime(App, Scene));
        _runtime.App.AddBehaviour<RainyQuay>(Scene.Root.Add(new Node("Quay script")));
        _runtime.App.AddBehaviour<FluidTankDemo>(Scene.Root.Add(new Node("Tank script")));
    }

    /// <summary>
    /// A tank on a plinth, open towards the camera: a column of liquid (a Fluid component's Fill box) collapses as a dam
    /// break, a tap (a second Fluid component that only pours) fills the far end, and three crates held above the tank
    /// drop in once the liquid has spread and float on it through their physics bodies. The walls are static box bodies,
    /// which the liquid collides with.
    /// </summary>
    private void LoadTank()
    {
        var o = TankOrigin;
        var h = TankHalf;
        var stone = Paint(new(0.45f, 0.43f, 0.4f, 1), roughness: 0.9f);
        var tiles = Paint(new(0.85f, 0.86f, 0.82f, 1), roughness: 0.45f, albedo: Shared.Checker);
        var steel = Paint(new(0.62f, 0.64f, 0.66f, 1), metallic: 1, roughness: 0.35f);
        Add("Tank plinth", Shared.Cube, stone, new(o.X, o.Y - 2.6f, o.Z), new(6, 5, 4));
        const float wall = 0.1f;
        var height = h.Y * 2;
        Solid("Tank floor", tiles, o + new Vector3(0, -wall / 2, 0), new(h.X * 2 + wall * 2, wall, h.Z * 2 + wall * 2));
        Solid("Tank back wall", tiles, o + new Vector3(0, h.Y, h.Z + wall / 2), new(h.X * 2 + wall * 2, height, wall));
        Solid("Tank left wall", tiles, o + new Vector3(-h.X - wall / 2, h.Y, 0), new(wall, height, h.Z * 2));
        Solid("Tank right wall", tiles, o + new Vector3(h.X + wall / 2, h.Y, 0), new(wall, height, h.Z * 2));
        // The open side: a body without a mesh holds the liquid in, a steel rail and sill frame it.
        var glass = Scene.Root.Add(new Node("Tank open side") { Components = new() { Body = new BodySettings { BoxSize = new(h.X * 2, height, wall) } } });
        glass.Transform.Position = o + new Vector3(0, h.Y, -h.Z - wall / 2);
        Add("Tank rail", Shared.Cube, steel, o + new Vector3(0, height + 0.02f, -h.Z - wall / 2), new(h.X * 2 + wall * 2, 0.04f, 0.05f));
        Add("Tank sill", Shared.Cube, steel, o + new Vector3(0, 0.02f, -h.Z - wall / 2), new(h.X * 2 + wall * 2, 0.04f, 0.05f));

        // Each volume's kill box ends just outside the tank, so drops that leave it disappear.
        var liquid = Scene.Root.Add(new Node("Tank liquid")
        {
            Components = new() { Fluid = TankWater with { Fill = FluidFill.Box, Size = DamSize, Bounds = new(2.1f, 1.6f, 0.8f) } },
        });
        liquid.Transform.Position = DamCenter;
        // The tap points its local −Z down, so its kill box's local Y runs along world Z and its Z along world Y.
        var tap = Scene.Root.Add(new Node("Tank tap")
        {
            Components = new()
            {
                Fluid = TankWater with { Fill = FluidFill.None, EmissionRate = TapRate, MaxParticles = 2500, Bounds = new(2.2f, 0.8f, 2.1f) },
            },
        });
        tap.Transform.Position = o + new Vector3(0.95f, height + 0.35f, 0.05f);
        tap.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2);
        Add("Tap spout", Shared.Cube, steel, tap.Transform.Position + new Vector3(0, 0.08f, 0), new(0.14f, 0.16f, 0.14f));
        Add("Tap pipe", Shared.Cube, steel, tap.Transform.Position + new Vector3(0, 0.14f, 0.32f), new(0.07f, 0.07f, 0.62f));
        Add("Tap riser", Shared.Cube, steel, o + new Vector3(0.95f, (height + 0.52f) / 2, h.Z + wall + 0.06f), new(0.07f, height + 0.52f, 0.07f));

        var wood = Paint(new(0.62f, 0.42f, 0.22f, 1), roughness: 0.75f);
        foreach (var (x, z) in new[] { (-0.1f, -0.18f), (0.25f, 0.2f), (0.55f, -0.15f) })
        {
            var crate = Add("Crate", Shared.Cube, wood, o + new Vector3(x, CrateDrop, z), new(0.22f));
            crate.Components = crate.Components! with { Body = new BodySettings { Motion = BodyMotion.Dynamic, Mass = 8 } };
        }

        void Solid(string name, Material material, Vector3 position, Vector3 size)
        {
            var node = Add(name, Shared.Cube, material, position, size);
            node.Components = node.Components! with { Body = new BodySettings() };
        }
    }

    /// <summary>Height above the tank floor the crates are held at until they drop.</summary>
    internal const float CrateDrop = 0.9f;

    /// <summary>Pours per second from the tank's tap while it runs.</summary>
    internal const float TapRate = 420;

    /// <summary>Clear water for the tank: both Fluid components share it, so they read as one liquid.</summary>
    internal static readonly FluidSettings TankWater = new()
    {
        ParticleRadius = 0.03f, MaxParticles = 4000, EmissionRadius = 0.06f, EmissionSpeed = 1.5f,
        Color = new(0.3f, 0.68f, 0.8f), Absorption = 2.2f, Foam = 0.3f,
    };

    /// <summary>An extruded channel climbing away from the sea, drawn as flowing water between stone banks.</summary>
    private void LoadRiver()
    {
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
        var river = stream.Runtime.Water!;
        river.FlowMap = flow;
        river.NormalMap = Shared.Bumps;

        var bank = SplineExtruder.Extrude(route, ExtrusionProfile.Road(4.4f, 0.73f, 0.87f, 0.57f),
            new ExtrudeOptions { Spacing = 0.34f });
        Add("River banks", Own(Mesh.Create(Device, bank)), Paint(new(0.23f, 0.25f, 0.22f, 1), roughness: 0.92f), new(0, -0.53f, 0));
    }

    /// <summary>A sandbar with rocks and three buoys that ride the waves.</summary>
    private void LoadCoast()
    {
        var sand = Paint(new(0.54f, 0.40f, 0.22f, 1), roughness: 0.96f);
        var rock = Paint(new(0.24f, 0.25f, 0.23f, 1), roughness: 0.91f);
        var buoy = Paint(new(0.91f, 0.19f, 0.06f, 1), roughness: 0.42f);
        var marker = Paint(new(0.85f, 0.83f, 0.63f, 1), roughness: 0.50f);
        Add("Sandbar", Own(Mesh.Create(Device, Sandbar())), sand, new(-15, 0, -1));
        Add("Headland rock", Shared.Sphere, rock, new(-16.5f, 0.5f, -2.5f), new(3.9f, 2.0f, 2.8f));
        Add("Shore rock", Shared.Sphere, rock, new(-12.3f, 0.1f, -4.1f), new(2.4f, 1.18f, 1.8f));
        Add("Offshore rock", Shared.Sphere, rock, new(12.5f, -0.76f, -3), new(3.7f, 3.1f, 2.3f));
        _buoys = [AddBuoy(new(1.6f, 0, 5), 0.85f), AddBuoy(new(3, 0, -7), 0.7f), AddBuoy(new(10, 0, -13), 0.62f)];

        Node AddBuoy(Vector3 position, float size)
        {
            var node = Add("Buoy", Shared.Sphere, buoy, position, new(size, size * 0.7f, size));
            var top = node.Add(new Node("Beacon", Shared.Cube, marker));
            top.Transform.Position = new(0, 0.59f, 0);
            top.Transform.Scale = new(0.23f, 0.47f, 0.23f);
            return node;
        }
    }

    /// <summary>The paved quay with its pool, fountain, ball, puddles, lamp post and awning.</summary>
    private void LoadQuay()
    {
        var quay = QuayOrigin;
        var paving = Paint(new(0.24f, 0.235f, 0.225f, 1), roughness: 0.7f);
        var stone = Paint(new(0.52f, 0.49f, 0.44f, 1), roughness: 0.85f);
        var tiles = Paint(new(0.32f, 0.55f, 0.62f, 1), roughness: 0.35f);
        Add("Quay", Own(Mesh.Create(Device, Quay())), paving, quay);
        Add("Pool floor", Shared.Cube, tiles, quay + new Vector3(PoolCenter.X, -0.98f, PoolCenter.Y), new(PoolHalf.X * 2, 0.1f, PoolHalf.Y * 2));
        Add("Bollard", Shared.Cube, stone, quay + new Vector3(-4.6f, 0.45f, -4.1f), new(0.5f, 0.9f, 0.5f));
        Add("Bollard", Shared.Cube, stone, quay + new Vector3(4.4f, 0.45f, -4.1f), new(0.5f, 0.9f, 0.5f));
        // A post behind the second puddle, so its mirror image shows in the water.
        Add("Lamp post", Shared.Cube, stone, quay + new Vector3(-1.1f, 1.5f, 3.1f), new(0.14f, 3, 0.14f));
        Add("Lamp head", Shared.Cube, Paint(new(0.95f, 0.8f, 0.45f, 1), roughness: 0.3f), quay + new Vector3(-1.1f, 3.05f, 3.1f), new(0.4f, 0.12f, 0.4f));
        // The awning keeps the rain off the puddle under it, so only the others ring.
        Add("Awning", Shared.Cube, stone, quay + new Vector3(3.4f, 2.4f, 3.1f), new(2.6f, 0.08f, 2.4f));
        Add("Awning post", Shared.Cube, stone, quay + new Vector3(4.6f, 1.2f, 4.2f), new(0.12f, 2.4f, 0.12f));

        AddWater("Pool", quay + new Vector3(PoolCenter.X, -0.22f, PoolCenter.Y), new WaterSettings
        {
            Shape = WaterShape.Rectangle, Size = PoolHalf * 2, Waves = WaterWaves.Still,
            DeepColor = new(0.02f, 0.16f, 0.2f), Absorption = new(0.9f, 0.32f, 0.2f),
        });
        for (var i = 0; i < Puddles.Length; i++)
        {
            var (center, radius, depth) = Puddles[i];
            // A circle wider than the dip: the paving hides its edge, so the water's outline follows the ground, thins
            // out over the last centimetres and leaves a soaked ring above the level.
            AddWater($"Puddle {i + 1}", quay + new Vector3(center.X, -depth * 0.25f, center.Y), PuddleWater with { Size = new(radius * 2.4f) });
        }

        var fountain = Scene.Root.Add(new Node("Fountain") { Components = new() { Ripple = new() { Interval = 0.45f, Radius = 0.22f, Strength = 1.6f } } });
        fountain.Transform.Position = quay + new Vector3(PoolCenter.X - PoolHalf.X + 0.5f, 0.1f, PoolCenter.Y);
        Add("Fountain spout", Shared.Cube, stone, quay + new Vector3(PoolCenter.X - PoolHalf.X - 0.25f, 0.2f, PoolCenter.Y), new(0.3f, 0.4f, 0.3f));

        var ball = Add("Ball", Shared.Sphere, Paint(new(0.92f, 0.36f, 0.12f, 1), roughness: 0.4f), quay + new Vector3(PoolCenter.X + 1.1f, 2.6f, PoolCenter.Y), new(0.5f));
        ball.Components = ball.Components! with { Body = new BodySettings { Motion = BodyMotion.Dynamic, Shape = BodyShape.Sphere, Radius = 0.5f } };
        var floor = Scene.Root.Add(new Node("Pool floor collider")
        {
            Components = new() { Body = new BodySettings { BoxSize = new(PoolHalf.X * 2, 0.2f, PoolHalf.Y * 2) } },
        });
        floor.Transform.Position = quay + new Vector3(PoolCenter.X, -1.03f, PoolCenter.Y);
    }

    internal static readonly WaterSettings PuddleWater = new()
    {
        Shape = WaterShape.Circle, Waves = WaterWaves.Still, DeepColor = new(0.02f, 0.018f, 0.015f), Absorption = new(0.9f, 1, 1.2f),
        ShoreBlend = 0.008f, WetShore = 0.02f, ScreenReflections = true, Roughness = 0.03f,
    };

    private void AddWater(string name, Vector3 position, WaterSettings settings)
    {
        var node = Scene.Root.Add(new Node(name) { Components = new() { Water = settings } });
        node.Transform.Position = position;
    }

    private void AddFloater(Vector3 position, float radius, Material material, bool spherical)
    {
        var size = new Vector3(radius * 2);
        ColliderShape shape = spherical ? new ColliderShape.Sphere(radius) : new ColliderShape.Box(size);
        var body = _world.CreateDynamic(shape, position, density: 380);
        var visual = Add(spherical ? "Splash ball" : "Floating box", spherical ? Shared.Sphere : Shared.Cube, material, position, size);
        _floaters.Add(new Floater(body, visual, radius, spherical));
    }

    private static MeshData Sandbar()
    {
        const int slices = 64;
        (float Radius, float Height)[] rings = [(0.01f, 1.02f), (0.50f, 0.73f), (0.84f, 0.15f), (1.0f, -0.38f), (1.45f, -2.0f)];
        var mesh = new MeshData();
        foreach (var (radius, height) in rings)
        {
            for (var i = 0; i < slices; i++)
            {
                var angle = i * MathF.Tau / slices;
                var (sin, cos) = MathF.SinCos(angle);
                var edge = radius * (1 + 0.12f * MathF.Sin(3 * angle) + 0.05f * MathF.Cos(7 * angle));
                mesh.Vertices.Add(new Vertex(new Vector3(6.6f * edge * cos, height, 4.1f * edge * sin),
                    Vector3.UnitY, default, new Vector4(1, 0, 0, 1)));
            }
        }
        for (var ring = 0; ring < rings.Length - 1; ring++)
        for (var i = 0; i < slices; i++)
        {
            var next = (i + 1) % slices;
            var inner = (uint)(ring * slices + i);
            var innerNext = (uint)(ring * slices + next);
            mesh.Indices.AddRange([inner, innerNext, inner + slices, innerNext, innerNext + slices, inner + slices]);
        }
        mesh.ComputeNormals();
        return mesh;
    }

    // Paving at local y = 0 with shallow dips for the puddles, a pool basin and a quay edge dropping into the sea at z = -5.
    private static MeshData Quay()
    {
        const float spacing = 0.15f;
        const float minX = -8, maxX = 8, minZ = -7, maxZ = 9;
        var columns = (int)((maxX - minX) / spacing);
        var rows = (int)((maxZ - minZ) / spacing);
        var mesh = new MeshData();
        for (var row = 0; row <= rows; row++)
        for (var column = 0; column <= columns; column++)
        {
            var x = minX + column * spacing;
            var z = minZ + row * spacing;
            mesh.Vertices.Add(new Vertex(new Vector3(x, Height(x, z), z), Vector3.UnitY, new Vector2(x, z) * 0.5f, new Vector4(1, 0, 0, 1)));
        }
        for (var row = 0; row < rows; row++)
        for (var column = 0; column < columns; column++)
        {
            var a = (uint)(row * (columns + 1) + column);
            var b = a + (uint)(columns + 1);
            mesh.Indices.AddRange([a, b, a + 1, a + 1, b, b + 1]);
        }
        mesh.ComputeNormals();
        return mesh;

        static float Height(float x, float z)
        {
            if (z < -5) return -3;
            var pool = new Vector2(MathF.Abs(x - PoolCenter.X), MathF.Abs(z - PoolCenter.Y)) - PoolHalf;
            if (pool.X < 0 && pool.Y < 0) return -1;
            var height = 0f;
            foreach (var (center, radius, depth) in Puddles)
            {
                var t = Math.Clamp(1 - Vector2.Distance(new(x, z), center) / radius, 0, 1);
                height -= depth * t * t * (3 - 2 * t);
            }
            return height;
        }
    }

    public override void KeyDown(Key key)
    {
        switch (key)
        {
            case Key.Number1: _sea.Settings = _sea.Settings with { Preset = WaterPreset.Realistic }; break;
            case Key.Number2: _sea.Settings = _sea.Settings with { Preset = WaterPreset.Stylized }; break;
            case Key.Number3: _sea.Settings = _sea.Settings with { Preset = WaterPreset.Gerstner }; break;
            case Key.F: _drop = true; break;
            case Key.G: _sea.Splash(_buoys[0].Transform.Position, 0.8f, 9); break;
            case Key.T:
                _tankView = !_tankView;
                if (_tankView) PlaceCamera(TankOrigin + new Vector3(0.45f, 1.05f, -2.75f), TankOrigin + new Vector3(0, 0.3f, 0));
                else PlaceCamera(new(0.5f, 6.6f, 27.5f), new(0.2f, 0.3f, -0.5f));
                break;
        }
    }

    public override void Update(float deltaSeconds)
    {
        _runtime.Update(Time);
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
            var height = _sea.GetHeight(position.X, position.Z);
            var depth = height - (position.Y - f.Radius);
            if (depth <= 0) { f.Wet = false; continue; }

            var velocity = f.Body.LinearVelocity;
            if (!f.Wet && f.Spherical && velocity.Y < -1f)
                _sea.Splash(position, f.Radius * 1.6f, Math.Clamp(-velocity.Y, 1.5f, 12f));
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
        foreach (var buoy in _buoys)
        {
            var p = buoy.Transform.Position;
            buoy.Transform.Position = p with { Y = _sea.GetHeight(p.X, p.Z) + 0.11f };
        }
        DrawHint(_tankView
            ? $"T  Back to the quay    Y  Tap on / off    U  Splash    I  Water / syrup    O  Reset the tank    |    {FluidTankDemo.Describe(Scene)}"
            : $"1–3  Sea waves    F  Drop a sphere    G  Splash the buoy    B  Pool dive    P  Drain / fill the puddle    M  Mirror puddles    R  Rain    T  Liquid tank    |    {_sea.Settings.Preset}, {Scene.Weather!.Preset}");
    }
}

/// <summary>
/// Fills the first puddle, splashes the puddles in turn as if someone walked through them, drops the ball back into the
/// pool every few seconds (B at once) and toggles the rain (R). Everything goes through <c>App</c> and the Water components.
/// </summary>
internal sealed class RainyQuay : KeyScript
{
    private static readonly float LevelLow = WaterScene.QuayOrigin.Y - 0.13f;
    private static readonly float LevelHigh = WaterScene.QuayOrigin.Y - 0.02f;
    private WaterBody _puddle = null!;
    private double _nextStep;
    private double _nextDrop = 3.5;
    private int _step;
    private float _fill;

    public override void Start()
    {
        _puddle = App.GetWater(Scene.Root.Find("Puddle 1")!)!;
        _puddle.Level = LevelLow;
    }

    public override void Update(Time time)
    {
        var quay = WaterScene.QuayOrigin;
        // The puddle rises towards the brim of its dip while it rains, and drains when it stops.
        var raining = Scene.Weather!.Current.Rain;
        _fill = Math.Clamp(_fill + (raining > 0.1f ? 1 : -1) * time.Delta * 0.25f, 0, 1);
        _puddle.Level = float.Lerp(LevelLow, LevelHigh, _fill);

        if (time.Total >= _nextStep)
        {
            var (center, radius, _) = WaterScene.Puddles[_step++ % WaterScene.Puddles.Length];
            App.SplashWater(quay + new Vector3(center.X + radius * 0.2f, 0, center.Y - radius * 0.15f), 0.18f, 1.4f);
            _nextStep = time.Total + 0.7;
        }
        if (time.Total >= _nextDrop || Pressed(Key.B))
        {
            _nextDrop = time.Total + 4;
            var pool = WaterScene.PoolCenter;
            if (App.GetBody(Scene.Root.Find("Ball")!) is { } ball)
            {
                ball.SetPose(quay + new Vector3(pool.X + 1.1f, 2.6f, pool.Y), Quaternion.Identity);
                ball.LinearVelocity = Vector3.Zero;
            }
        }
        if (Pressed(Key.P)) _fill = _fill > 0.5f ? 0 : 1;
        // The puddles mirror the scene or only the sky; the settings change through the Water component, as in the editor.
        if (Pressed(Key.M))
            for (var i = 0; i < WaterScene.Puddles.Length; i++)
                if (App.GetWater(Scene.Root.Find($"Puddle {i + 1}")!) is { } water)
                    water.Settings = water.Settings with { ScreenReflections = !water.Settings.ScreenReflections };
        if (Pressed(Key.J))
        {
            Scene.Rendering.TimeOfDay = Scene.Rendering.TimeOfDay is null
                ? new TimeOfDay { Date = new DateOnly(2026, 6, 21), Hour = 19.75, Latitude = 46, Speed = 0 }
                : null;
            Log.Info($"Water demo: physical twilight {(Scene.Rendering.TimeOfDay is null ? "off" : "on")}");
        }
        if (Pressed(Key.R))
            Scene.Weather.SetPreset(Scene.Weather.Preset == WeatherPreset.Rain ? WeatherPreset.Clear : WeatherPreset.Rain);
    }
}

/// <summary>
/// Drives the liquid tank through <c>App.GetFluid</c>: Y turns the tap on and off, U splashes the liquid up, I swaps clear
/// water for a thick orange syrup and back, O puts the dam column back. Each action logs one line. The crates hang still
/// (kinematic) above the tank and drop once the dam break has spread, so liquid is under them when they land: a crate
/// resting flat on the floor has no liquid beneath it to lift it.
/// </summary>
internal sealed class FluidTankDemo : KeyScript
{
    private static readonly FluidSettings Syrup = WaterScene.TankWater with
    {
        Color = new(0.95f, 0.42f, 0.06f), Absorption = 30, Viscosity = 0.35f, Roughness = 0.12f, Foam = 0,
    };

    private const double DropDelay = 1.5;

    private FluidVolume _liquid = null!, _tap = null!;
    private (PhysicsBody Body, Vector3 Position)[] _crates = [];
    private double _dropAt;

    public override void Start()
    {
        _liquid = App.GetFluid(Scene.Root.Find("Tank liquid")!)!;
        _tap = App.GetFluid(Scene.Root.Find("Tank tap")!)!;
        _crates = Scene.Root.Children.Where(node => node.Name == "Crate" && App.GetBody(node) is not null)
            .Select(node => (App.GetBody(node)!, node.WorldMatrix.Translation)).ToArray();
        HoldCrates();
    }

    private void HoldCrates()
    {
        foreach (var (body, position) in _crates)
        {
            body.IsKinematic = true;
            body.SetPose(position, Quaternion.Identity);
        }
        _dropAt = double.NaN;
    }

    public override void Update(Time time)
    {
        if (double.IsNaN(_dropAt)) _dropAt = time.Total + DropDelay;
        if (time.Total >= _dropAt && _crates.Length > 0 && _crates[0].Body.IsKinematic)
        {
            foreach (var (body, _) in _crates) body.IsKinematic = false;
            Log.Info("Fluid demo: crates dropped");
        }
        if (Pressed(Key.Y))
        {
            var on = _tap.Settings.EmissionRate == 0;
            _tap.Settings = _tap.Settings with { EmissionRate = on ? WaterScene.TapRate : 0 };
            Log.Info($"Fluid demo: tap {(on ? "on" : "off")}");
        }
        if (Pressed(Key.U))
        {
            var floor = WaterScene.TankOrigin;
            _liquid.ApplyImpulse(floor + new Vector3(-0.4f, 0, 0), 1.1f, new Vector3(1.2f, 4.5f, 0));
            _tap.ApplyImpulse(floor + new Vector3(-0.4f, 0, 0), 1.1f, new Vector3(1.2f, 4.5f, 0));
            Log.Info("Fluid demo: splash");
        }
        if (Pressed(Key.I))
        {
            var syrup = _liquid.Settings.Absorption < Syrup.Absorption;
            var look = syrup ? Syrup : WaterScene.TankWater;
            _liquid.Settings = _liquid.Settings with { Color = look.Color, Absorption = look.Absorption, Viscosity = look.Viscosity, Roughness = look.Roughness, Foam = look.Foam };
            _tap.Settings = _tap.Settings with { Color = look.Color, Absorption = look.Absorption, Viscosity = look.Viscosity, Roughness = look.Roughness, Foam = look.Foam };
            Log.Info($"Fluid demo: {(syrup ? "syrup" : "clear water")}");
        }
        if (Pressed(Key.O))
        {
            _liquid.Clear();
            _tap.Clear();
            _liquid.AddBox(WaterScene.DamCenter, WaterScene.DamSize);
            HoldCrates();
            Log.Info("Fluid demo: tank reset");
        }
    }

    /// <summary>The hint's status: particles in the tank and what the tap does.</summary>
    internal static string Describe(Scene scene)
    {
        var liquid = scene.Root.Find("Tank liquid")?.Runtime.Fluid;
        var tap = scene.Root.Find("Tank tap")?.Runtime.Fluid;
        return $"{(liquid?.Count ?? 0) + (tap?.Count ?? 0)} particles, tap {(tap?.Settings.EmissionRate > 0 ? "on" : "off")}";
    }
}
