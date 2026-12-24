using System.Numerics;
using Vultured;
using Vultured.Splines;
using Silk.NET.Input;

/// <summary>
/// A concrete yard in the hills under changing weather: a shelter that keeps the rain and snow off its floor, a cable too
/// thin for the shelter map, and an electric arc lab beside it (two moving Tesla coils, a crawling arc along a cable and a
/// pulse around a ring of pylons) that a <see cref="Behaviour"/> drives. Behind it, a fan blows over a meadow.
/// </summary>
internal sealed partial class WeatherScene : DemoScene
{
    // Where the arc lab's pieces stand on the yard.
    private static readonly Vector3 CoilsOrigin = new(7.6f, 0, -0.3f);
    private static readonly Vector3 PylonsOrigin = new(8.5f, 0, 0);
    private static readonly Vector3 CableOrigin = new(5, 0, 3.5f);

    private WeatherSystem _weather = null!;
    private SceneRuntime _runtime = null!;
    private bool _insideShelter;

    public override string Name => "weather";
    public override string Description =>
        "Rain under a shelter, snow on the ground, lightning, and electric arcs between moving coils, along a cable and around a ring of pylons. A rolling fan bends grass, a flag and seeds alike. Over open land it rains in the valley and snows on the peak, and the clouds draw shadows across the fields. A car and a walker leave tracks in fresh snow.";

    protected override void OnLoad()
    {
        _weather = Scene.Weather = new WeatherSystem(WeatherPreset.Rain);
        Scene.Rendering.TimeOfDay = new TimeOfDay { Hour = 16, Latitude = 38, Speed = 0 };
        Scene.Lighting = Scene.Lighting with { CloudAltitude = 82, CloudThickness = 325, CloudDensity = 2.4f };
        Scene.Rendering.BloomStrength = 0.35f;
        SetShelterCamera(false);

        const int samples = 65;
        var heights = new float[samples * samples];
        for (var z = 0; z < samples; z++)
        for (var x = 0; x < samples; x++)
        {
            var px = x - 32;
            var pz = z - 32;
            var distance = MathF.Sqrt(px * px + pz * pz);
            var ridge = Math.Clamp((distance - 10) / 18, 0, 1);
            var horizon = Math.Clamp((distance - 21) / 8, 0, 1);
            heights[x + z * samples] = 0.28f * ridge * (1 + MathF.Sin(x * 0.42f) * MathF.Cos(z * 0.35f))
                + 0.52f * horizon;
            // Level ground for the wind field.
            var meadow = Math.Clamp((Vector2.Distance(new(2 * px, 2 * pz), WindField) - WindFieldRadius) / 8, 0, 1);
            heights[x + z * samples] = float.Lerp(WindFieldLevel, heights[x + z * samples], meadow * meadow * (3 - 2 * meadow));
        }
        var field = Heightfield.FromNormalized(heights, samples, 128, 9);
        Renderer.Terrain = Own(new Terrain(Device, field, new TerrainOptions { ChunkCells = 32, SplatResolution = 128 }));

        var concrete = Paint(new Vector4(0.26f, 0.31f, 0.33f, 1), roughness: 0.86f);
        var timber = Paint(new Vector4(0.23f, 0.145f, 0.083f, 1), roughness: 0.72f);
        var copper = Paint(new Vector4(0.54f, 0.23f, 0.095f, 1), metallic: 0.65f, roughness: 0.43f);
        var steel = Paint(new Vector4(0.12f, 0.18f, 0.23f, 1), metallic: 0.76f, roughness: 0.47f);
        var porcelain = Paint(new Vector4(0.34f, 0.52f, 0.58f, 1), roughness: 0.37f);
        var brass = Paint(new Vector4(0.56f, 0.26f, 0.08f, 1), metallic: 0.65f, roughness: 0.38f);
        var cableSheath = Paint(new Vector4(0.13f, 0.22f, 0.24f, 1), roughness: 0.4f);
        var lamp = Paint(new Vector4(0.8f, 0.42f, 0.15f, 1));
        lamp.EmissiveColor = new Vector3(3.2f, 1.4f, 0.46f);

        Add("Concrete yard", Shared.Cube, concrete, new Vector3(4.5f, -0.07f, 0.8f), new Vector3(28, 0.2f, 15.5f));
        Add("Shelter floor", Shared.Cube, concrete, new Vector3(-4.4f, 0.09f, -0.7f), new Vector3(6.6f, 0.21f, 5.3f));
        foreach (var x in new[] { -7.3f, -1.5f })
        foreach (var z in new[] { -3.1f, 1.6f })
            Add("Shelter post", Shared.Cube, timber, new Vector3(x, 1.48f, z), new Vector3(0.25f, 2.8f, 0.26f));

        Add("Back wall", Shared.Cube, timber, new Vector3(-4.4f, 1.37f, -3.18f), new Vector3(5.8f, 2.45f, 0.22f));
        for (var sign = -1; sign <= 1; sign += 2)
        {
            var roof = Add("Pitched copper roof", Shared.Cube, copper,
                new Vector3(-4.4f + sign * 1.65f, 3.28f, -0.78f), new Vector3(3.62f, 0.19f, 6.05f));
            roof.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -sign * 0.36f);
            for (var i = 0; i < 10; i++)
            {
                var seam = Add("Standing seam", Shared.Cube, steel,
                    roof.Transform.Position + new Vector3(0, 0.11f, -2.7f + i * 0.60f), new Vector3(3.62f, 0.045f, 0.043f));
                seam.Transform.Rotation = roof.Transform.Rotation;
            }
        }

        // A cable thinner than a texel of the shelter map runs over open concrete: rain and snow must still reach
        // the ground beneath it instead of leaving a dotted line of dry squares.
        var cableStart = new Vector3(-1.5f, 2.85f, 1.6f);
        var cableEnd = new Vector3(8f, 2.85f, 4.8f);
        var cableSpan = cableEnd - cableStart;
        Add("Cable pole", Shared.Cube, timber, new Vector3(cableEnd.X, 1.45f, cableEnd.Z), new Vector3(0.16f, 2.9f, 0.16f));
        var cable = Add("Cable", Shared.Cube, steel, (cableStart + cableEnd) / 2, new Vector3(cableSpan.Length(), 0.025f, 0.025f));
        cable.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.Atan2(cableSpan.Z, cableSpan.X));

        Add("Shelter lamp", Shared.Cube, lamp, new Vector3(-4.4f, 2.53f, -0.58f), new Vector3(0.47f, 0.10f, 0.18f));
        AddPointLight(new Vector3(-4.4f, 2.32f, -0.58f), new Vector3(10, 5.1f, 2.2f), 5.5f);

        // The arc lab: the Behaviour finds its nodes by name and drives every arc.
        var cylinder = Own(Mesh.Create(Device, MeshData.Cylinder(0.5f, 1, 24)));
        var first = Coil("Coil A", CoilsOrigin + new Vector3(-7, 0, -1.5f), 2.45f);
        Coil("Coil B", CoilsOrigin + new Vector3(-2.2f, 0, -1.5f), 2.7f);
        var loop = Cable("Pylon loop", porcelain, 0.035f, closed: true,
            PylonsOrigin + new Vector3(1.7f, 1.65f, -2), PylonsOrigin + new Vector3(3.2f, 2.15f, -5.3f),
            PylonsOrigin + new Vector3(7.5f, 1.85f, -4.4f), PylonsOrigin + new Vector3(6.7f, 2f, -0.85f));
        foreach (var point in loop.Components!.Path!.Points)
            Coil("Pylon", point.Position with { Y = 0 }, point.Position.Y);
        var crawling = Cable("Crawling cable", cableSheath, 0.065f, closed: false,
            CableOrigin + new Vector3(-6.8f, 0.7f, 2.5f), CableOrigin + new Vector3(-4.3f, 1.7f, 3.8f),
            CableOrigin + new Vector3(-1.6f, 0.6f, 3.5f), CableOrigin + new Vector3(1.0f, 1.55f, 2),
            CableOrigin + new Vector3(4.4f, 0.8f, 3.2f), CableOrigin + new Vector3(6.9f, 1.5f, 2.7f));
        foreach (var point in crawling.Components!.Path!.Points)
            Add("Cable support", cylinder, steel, point.Position with { Y = point.Position.Y * 0.5f }, new Vector3(0.32f, point.Position.Y, 0.32f));

        var discharge = first.Add(new Node("Tesla discharge")
        {
            Components = new NodeComponents
            {
                Path = new PathSettings { Points = [new(Vector3.Zero), new(new(2.1f, 1.15f, 0.2f)), new(new(4.8f, 0.3f, 0))] },
            },
        });
        Scene.Root.Add(new Node("Cable discharge"));
        Scene.Root.Add(new Node("Pylon discharge"));
        _runtime = Own(new SceneRuntime(App, Scene));
        _runtime.App.AddBehaviour<ElectricArcsScript>(discharge);
        BuildWindField(field, cylinder, steel, copper);
        BuildRegionLand(cylinder, timber, concrete);

        if (Options.ElectricArcStress)
            for (var i = 0; i < 17; i++)
            {
                var node = Scene.Root.Add(new Node($"Stress arc {i + 1}"));
                node.Transform.Position = CableOrigin + new Vector3(-6.8f + i % 6 * 2.2f, 0.55f + i / 6 * 0.5f, 5 + i / 6 * 0.55f);
                node.ElectricArc = new ElectricArcSettings
                {
                    EndOffset = new(1.6f, 0.3f, 0.2f), Seed = 201 + i, BranchCount = 2,
                    Sparks = true, Intensity = 4, LightRange = 2,
                };
            }

        Node Coil(string name, Vector3 position, float height)
        {
            Add(name + " plinth", Shared.Cube, concrete, position + new Vector3(0, 0.18f, 0), new Vector3(1.4f, 0.36f, 1.35f));
            Add(name + " stem", cylinder, porcelain, position + new Vector3(0, height * 0.49f, 0), new Vector3(0.43f, height * 0.98f, 0.43f));
            for (var ring = 1; ring <= 5; ring++)
                Add(name + " ring", cylinder, ring % 2 == 0 ? porcelain : copper,
                    position + new Vector3(0, height * ring / 6, 0), new Vector3(0.74f, 0.095f, 0.74f));
            var terminal = Scene.Root.Add(new Node(name));
            terminal.Transform.Position = position + new Vector3(0, height, 0);
            var sphere = terminal.Add(new Node("Terminal", Shared.Sphere, brass));
            sphere.Transform.Scale = new Vector3(0.65f, 0.43f, 0.65f);
            return terminal;
        }

        Node Cable(string name, Material material, float radius, bool closed, params Vector3[] points)
        {
            var path = new PathSettings { Closed = closed, Points = Array.ConvertAll(points, point => new SplinePoint(point)) };
            var mesh = Own(Mesh.Create(Device, SplineExtruder.Extrude(ScenePaths.Curve(path), ExtrusionProfile.Circle(radius, 8),
                new ExtrudeOptions { Spacing = 0.12f })));
            var node = Add(name, mesh, material, Vector3.Zero);
            node.Components = node.Components! with { Path = path };
            return node;
        }
    }

    public override void KeyDown(Key key)
    {
        switch (key)
        {
            case Key.Number1: _weather.SetPreset(WeatherPreset.Clear); break;
            case Key.Number2: _weather.SetPreset(WeatherPreset.Rain); break;
            case Key.Number3: _weather.SetPreset(WeatherPreset.Snow); break;
            case Key.Number4: _weather.SetPreset(WeatherPreset.Storm); break;
            case Key.Number5: VisitWindField(); break;
            case Key.Number6: VisitRegionLand(); break;
            case Key.T: VisitSnowField(); break;
            case Key.V: SetShelterCamera(!_insideShelter); break;
            case Key.L: _weather.Strike(new Vector3(-19, 84, -89), new Vector3(-25, 0, -65)); break;
        }
    }

    private void SetShelterCamera(bool inside)
    {
        _insideShelter = inside;
        if (inside) PlaceCamera(new Vector3(-5.4f, 1.62f, -1.9f), new Vector3(0.1f, 1.45f, 4.7f));
        else PlaceCamera(new Vector3(9.5f, 6.2f, 19.5f), new Vector3(3.2f, 1.2f, -0.6f));
        Renderer.ResetCloudHistory();
        Scene.Rendering.Fog.ResetHistory();
    }

    public override void Update(float deltaSeconds)
    {
        _runtime.Update(Time);
        DrawWorldLabel("TESLA COILS", CoilsOrigin + new Vector3(-4.65f, 3.75f, -1.5f));
        DrawWorldLabel("PYLON RING", PylonsOrigin + new Vector3(4.6f, 2.9f, -4));
        DrawWorldLabel("CABLE", CableOrigin + new Vector3(0, 0.65f, 4));
        DrawWorldLabel("FAN", _fan.Node.Transform.Position + new Vector3(0, 3, 0));
        DrawHint("5  Wind field    F  Fan    N  Stream / whirl / blast    G  Wind arrows    H  Paper boxes", line: 1);
        DrawHint("T  Tracks in the snow, again for the mud    C  Smooth it around the walker    R  Ring    X  Heavy snowfall fills them in", line: 3);
        DrawHint("6  Valley and peak, again for the next view    7  Swap their weather    8  Schedule    0  Storm    9  Cloud shadows", line: 2);
        DrawHint("1  Clear    2  Rain    3  Snow    4  Storm    L  Lightning    V  Shelter    K  Sparks    B  Branches    M  Segment / spline    WASD + mouse  Explore");
    }

    protected override void OnUnload() => Log.Info($"Electric arc demo: {Renderer.ElectricSegments} rendered segments.");
}

/// <summary>
/// Moves the two Tesla coils, crawls an arc along the cable and pulses one around the pylon ring. K toggles sparks,
/// B branches, M switches the coil arc between a straight segment and a spline path.
/// </summary>
internal sealed class ElectricArcsScript : KeyScript
{
    private const int CrawlSteps = 240;
    private readonly NodeComponents[] _crawlFrames = new NodeComponents[CrawlSteps];
    private readonly NodeComponents[] _jumpFrames = new NodeComponents[4];
    private Node _first = null!;
    private Node _second = null!;
    private Node _crawler = null!;
    private Node _loop = null!;
    private Node _jump = null!;
    private Vector3 _firstPosition;
    private Vector3 _secondPosition;
    private bool _sparks = true;
    private bool _branches = true;
    private ElectricArcMode _mode;

    public override void Start()
    {
        _first = Node.Parent!;
        _second = Scene.Root.Find("Coil B")!;
        _crawler = Scene.Root.Find("Cable discharge")!;
        _loop = Scene.Root.Find("Pylon loop")!;
        _jump = Scene.Root.Find("Pylon discharge")!;
        _firstPosition = _first.Transform.Position;
        _secondPosition = _second.Transform.Position;
        ConfigureArcs();
    }

    public override void Update(Time time)
    {
        var seconds = (float)time.Total;
        _first.Transform.Position = _firstPosition + new Vector3(0, 0.28f * MathF.Sin(seconds * 2), 0);
        _second.Transform.Position = _secondPosition + new Vector3(0, 0.32f * MathF.Cos(seconds * 1.8f), 0);
        var sparks = Pressed(Key.K);
        var branches = Pressed(Key.B);
        var mode = Pressed(Key.M);
        if (sparks) _sparks = !_sparks;
        if (branches) _branches = !_branches;
        if (mode) _mode = _mode == ElectricArcMode.Segment ? ElectricArcMode.Path : ElectricArcMode.Segment;
        if (sparks || branches || mode) ConfigureArcs();
        _crawler.Components = _crawlFrames[(int)(time.Total * 60) % CrawlSteps];
        _jump.Components = _jumpFrames[(int)(time.Total / 0.65) % _jumpFrames.Length];
    }

    private void ConfigureArcs()
    {
        var shape = new ElectricArcSettings { Sparks = _sparks, BranchCount = _branches ? 2 : 0 };
        Node.ElectricArc = shape with
        {
            Mode = _mode, EndNode = _second.Name, Jaggedness = 0.12f, Width = 0.045f, Intensity = 12,
        };
        var crawl = shape with
        {
            Mode = ElectricArcMode.Path, PathNode = "Crawling cable", Color = new(0.12f, 0.9f, 0.72f),
            Width = 0.052f, Intensity = 10, LightRange = 3, Jaggedness = 0.085f, Seed = 191,
        };
        // Reuse the authored records while the active range moves.
        for (var i = 0; i < _crawlFrames.Length; i++)
        {
            var start = 0.32f * (1 - MathF.Cos(i * MathF.Tau / _crawlFrames.Length));
            _crawlFrames[i] = new NodeComponents { ElectricArc = crawl with { PathStart = start, PathEnd = start + 0.36f } };
        }
        var curve = ScenePaths.Curve(_loop.Components!.Path!);
        var pulse = shape with
        {
            Mode = ElectricArcMode.Path, PathNode = _loop.Name, Color = new(0.72f, 0.25f, 1),
            Width = 0.054f, Intensity = 12, LightRange = 4, Jaggedness = 0.13f, Seed = 137,
        };
        for (var i = 0; i < _jumpFrames.Length; i++)
            _jumpFrames[i] = new NodeComponents
            {
                ElectricArc = pulse with
                {
                    PathStart = curve.ParameterToDistance(i) / curve.Length,
                    PathEnd = i == _jumpFrames.Length - 1 ? 1 : curve.ParameterToDistance(i + 1) / curve.Length,
                },
            };
    }
}
