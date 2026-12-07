using System.Numerics;
using Vultured;
using Silk.NET.Input;

/// <summary>
/// One Water component, four kinds of water under rain: the sea beyond the quay (Infinite, Ocean), a pool cut into the
/// paving (Rectangle, Still) with a Ripple fountain, and puddles in the dips of the paving (Circle, Still) that a
/// behaviour fills and splashes. Rain rings the still water where nothing shelters it; the ball dropped into the pool
/// splashes it through its physics body.
/// </summary>
internal sealed class WaterShapesScene : DemoScene
{
    internal static readonly (Vector2 Center, float Radius, float Depth)[] Puddles =
    [
        (new(-3.4f, 2.6f), 1.5f, 0.14f),
        (new(-0.9f, 4.6f), 1.0f, 0.1f),
        (new(3.4f, 3.1f), 1.1f, 0.11f),
        (new(1.6f, 6.1f), 0.8f, 0.09f),
    ];
    internal static readonly Vector2 PoolCenter = new(0.6f, -0.9f);
    internal static readonly Vector2 PoolHalf = new(2.6f, 1.25f);
    private SceneRuntime? _runtime;

    public override string Name => "water-shapes";
    public override string Description =>
        "Componente Water: mare infinito, piscina rettangolare e pozzanghere circolari sotto la pioggia, con increspature da script, da Ripple e da corpi fisici.";

    protected override void OnLoad()
    {
        PlaceCamera(new(0.4f, 2.3f, 9.8f), new(0.2f, -0.4f, 0.4f));
        Scene.MainCamera.Far = 900;
        SetSun(new(-0.35f, -0.5f, -0.8f), new(3.4f, 3.1f, 2.7f));
        Scene.Weather = new WeatherSystem(WeatherPreset.Rain, seed: 11);
        // The puddles mirror the quay through the scene's screen-space reflections.
        Scene.Rendering.ScreenSpace.Reflections = true;

        var paving = Paint(new(0.24f, 0.235f, 0.225f, 1), roughness: 0.7f);
        var stone = Paint(new(0.52f, 0.49f, 0.44f, 1), roughness: 0.85f);
        var tiles = Paint(new(0.32f, 0.55f, 0.62f, 1), roughness: 0.35f);
        Add("Quay", Own(Mesh.Create(Device, Quay())), paving, Vector3.Zero);
        Add("Pool floor", Shared.Cube, tiles, new(PoolCenter.X, -0.98f, PoolCenter.Y), new(PoolHalf.X * 2, 0.1f, PoolHalf.Y * 2));
        Add("Bollard", Shared.Cube, stone, new(-4.6f, 0.45f, -4.1f), new(0.5f, 0.9f, 0.5f));
        Add("Bollard", Shared.Cube, stone, new(4.4f, 0.45f, -4.1f), new(0.5f, 0.9f, 0.5f));
        // A post behind the second puddle, so its mirror image shows in the water.
        Add("Lamp post", Shared.Cube, stone, new(-1.1f, 1.5f, 3.1f), new(0.14f, 3, 0.14f));
        Add("Lamp head", Shared.Cube, Paint(new(0.95f, 0.8f, 0.45f, 1), roughness: 0.3f), new(-1.1f, 3.05f, 3.1f), new(0.4f, 0.12f, 0.4f));
        // The awning keeps the rain off the puddle under it, so only the others ring.
        Add("Awning", Shared.Cube, stone, new(3.4f, 2.4f, 3.1f), new(2.6f, 0.08f, 2.4f));
        Add("Awning post", Shared.Cube, stone, new(4.6f, 1.2f, 4.2f), new(0.12f, 2.4f, 0.12f));

        AddWater("Sea", new(0, -1.3f, 0), new WaterSettings
        {
            Shape = WaterShape.Infinite, Size = new(48, 48), Waves = WaterWaves.Ocean, Preset = WaterPreset.Realistic,
            WindSpeed = 9, WindDirectionDegrees = 250,
        });
        AddWater("Pool", new(PoolCenter.X, -0.22f, PoolCenter.Y), new WaterSettings
        {
            Shape = WaterShape.Rectangle, Size = PoolHalf * 2, Waves = WaterWaves.Still,
            DeepColor = new(0.02f, 0.16f, 0.2f), Absorption = new(0.9f, 0.32f, 0.2f),
        });
        for (var i = 0; i < Puddles.Length; i++)
        {
            var (center, radius, depth) = Puddles[i];
            // A circle wider than the dip: the paving hides its edge, so the water's outline follows the ground, thins
            // out over the last centimetres and leaves a soaked ring above the level.
            AddWater($"Puddle {i + 1}", new(center.X, -depth * 0.25f, center.Y), PuddleWater with { Size = new(radius * 2.4f) });
        }

        var fountain = Scene.Root.Add(new Node("Fountain") { Components = new() { Ripple = new() { Interval = 0.45f, Radius = 0.22f, Strength = 1.6f } } });
        fountain.Transform.Position = new(PoolCenter.X - PoolHalf.X + 0.5f, 0.1f, PoolCenter.Y);
        Add("Fountain spout", Shared.Cube, stone, new(PoolCenter.X - PoolHalf.X - 0.25f, 0.2f, PoolCenter.Y), new(0.3f, 0.4f, 0.3f));

        var ball = Add("Ball", Shared.Sphere, Paint(new(0.92f, 0.36f, 0.12f, 1), roughness: 0.4f), new(PoolCenter.X + 1.1f, 2.6f, PoolCenter.Y), new(0.5f));
        ball.Components = ball.Components! with { Body = new BodySettings { Motion = BodyMotion.Dynamic, Shape = BodyShape.Sphere, Radius = 0.5f } };
        var floor = Scene.Root.Add(new Node("Pool floor collider")
        {
            Components = new() { Body = new BodySettings { BoxSize = new(PoolHalf.X * 2, 0.2f, PoolHalf.Y * 2) } },
        });
        floor.Transform.Position = new(PoolCenter.X, -1.03f, PoolCenter.Y);

        _runtime = new SceneRuntime(App, Scene);
        _runtime.App.AddBehaviour<RainyCourtyard>(Scene.Root.Add(new Node("Courtyard script")));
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

    // Paving at y = 0 with shallow dips for the puddles, a pool basin and a quay edge dropping to the sea at z = -5.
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

    public override void Update(float deltaSeconds)
    {
        _runtime!.Update(Time);
        DrawHint($"1  Pioggia / sereno    F  Tuffo    P  Svuota e riempi la pozzanghera    M  Riflessi a specchio    |    {Scene.Weather!.Preset}");
    }

    protected override void OnUnload() => _runtime?.Dispose();
}

/// <summary>
/// Fills the first puddle, splashes the puddles in turn as if someone walked through them, drops the ball back into the
/// pool every few seconds and toggles the rain. Everything goes through <c>App</c> and the Water components.
/// </summary>
internal sealed class RainyCourtyard : KeyScript
{
    private WaterBody _puddle = null!;
    private double _nextStep;
    private double _nextDrop = 3.5;
    private int _step;
    private float _fill;

    public override void Start()
    {
        _puddle = App.GetWater(Scene.Root.Find("Puddle 1")!)!;
        _puddle.Level = -0.13f;
    }

    public override void Update(Time time)
    {
        // The puddle rises towards the brim of its dip while it rains, and drains when it stops.
        var raining = Scene.Weather!.Current.Rain;
        _fill = Math.Clamp(_fill + (raining > 0.1f ? 1 : -1) * time.Delta * 0.25f, 0, 1);
        _puddle.Level = float.Lerp(-0.13f, -0.02f, _fill);

        if (time.Total >= _nextStep)
        {
            var (center, radius, _) = WaterShapesScene.Puddles[_step++ % WaterShapesScene.Puddles.Length];
            App.SplashWater(new Vector3(center.X + radius * 0.2f, 0, center.Y - radius * 0.15f), 0.18f, 1.4f);
            _nextStep = time.Total + 0.7;
        }
        if (time.Total >= _nextDrop || Pressed(Key.F))
        {
            _nextDrop = time.Total + 4;
            var pool = WaterShapesScene.PoolCenter;
            if (App.GetBody(Scene.Root.Find("Ball")!) is { } ball)
            {
                ball.SetPose(new Vector3(pool.X + 1.1f, 2.6f, pool.Y), Quaternion.Identity);
                ball.LinearVelocity = Vector3.Zero;
            }
        }
        if (Pressed(Key.P)) _fill = _fill > 0.5f ? 0 : 1;
        // The puddles mirror the scene or only the sky; the settings change through the Water component, as in the editor.
        if (Pressed(Key.M))
            for (var i = 0; i < WaterShapesScene.Puddles.Length; i++)
                if (App.GetWater(Scene.Root.Find($"Puddle {i + 1}")!) is { } water)
                    water.Settings = water.Settings with { ScreenReflections = !water.Settings.ScreenReflections };
        if (Pressed(Key.Number1))
            Scene.Weather.SetPreset(Scene.Weather.Preset == WeatherPreset.Rain ? WeatherPreset.Clear : WeatherPreset.Rain);
    }
}
