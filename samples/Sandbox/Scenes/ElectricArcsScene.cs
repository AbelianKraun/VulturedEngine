using System.Numerics;
using Vultured;
using Vultured.Splines;
using Silk.NET.Input;

internal sealed class ElectricArcsScene : DemoScene
{
    private SceneRuntime _runtime = null!;

    public override string Name => "electric-arcs";
    public override string Description => "Scariche tra bobine mobili, lungo un cavo e tra piloni su una spline chiusa.";

    protected override void OnLoad()
    {
        PlaceCamera(new(0, 8.5f, 13.8f), new(0, 1.15f, -0.8f));
        Scene.Lighting = Scene.Lighting with
        {
            SunDirection = Vector3.Normalize(new Vector3(-1, -2, 1)),
            SunColor = new(0.65f, 0.72f, 0.9f),
            SkyZenith = new(0.035f, 0.07f, 0.15f),
            SkyHorizon = new(0.15f, 0.20f, 0.31f),
            CloudDensity = 0,
        };
        Scene.Rendering.BloomStrength = 0.35f;
        var floor = Paint(new(0.065f, 0.086f, 0.12f, 1), roughness: 0.55f);
        var brass = Paint(new(0.56f, 0.26f, 0.08f, 1), metallic: 0.65f, roughness: 0.38f);
        var ceramic = Paint(new(0.30f, 0.38f, 0.47f, 1), roughness: 0.33f);
        var cableMaterial = Paint(new(0.13f, 0.22f, 0.24f, 1), roughness: 0.4f);
        var cylinder = Own(Mesh.Create(Device, MeshData.Cylinder(0.5f, 1, 24)));
        Add("Lab floor", Shared.Cube, floor, new(0, -0.18f, -4), new(36, 0.35f, 32));

        var first = Coil("Coil A", new(-7, 0, -1.5f), 2.45f);
        Coil("Coil B", new(-2.2f, 0, -1.5f), 2.7f);
        var loop = Cable("Pylon loop", ceramic, 0.035f, closed: true,
            new(1.7f, 1.65f, -2), new(3.2f, 2.15f, -5.3f), new(7.5f, 1.85f, -4.4f), new(6.7f, 2f, -0.85f));
        foreach (var point in loop.Components!.Path!.Points)
            Coil("Pylon", point.Position with { Y = 0 }, point.Position.Y);
        var cable = Cable("Crawling cable", cableMaterial, 0.065f, closed: false,
            new(-6.8f, 0.7f, 2.5f), new(-4.3f, 1.7f, 3.8f), new(-1.6f, 0.6f, 3.5f),
            new(1.0f, 1.55f, 2), new(4.4f, 0.8f, 3.2f), new(6.9f, 1.5f, 2.7f));
        foreach (var point in cable.Components!.Path!.Points)
            Add("Cable support", cylinder, floor, point.Position with { Y = point.Position.Y * 0.5f }, new(0.32f, point.Position.Y, 0.32f));

        var discharge = first.Add(new Node("Tesla discharge")
        {
            Components = new NodeComponents
            {
                Path = new PathSettings { Points = [new(Vector3.Zero), new(new(2.1f, 1.15f, 0.2f)), new(new(4.8f, 0.3f, 0))] },
            },
        });
        Scene.Root.Add(new Node("Cable discharge"));
        Scene.Root.Add(new Node("Pylon discharge"));
        _runtime = new SceneRuntime(App, Scene);
        _runtime.App.AddBehaviour<ElectricArcsScript>(discharge);

        if (Options.ElectricArcStress)
            for (var i = 0; i < 17; i++)
            {
                var node = Scene.Root.Add(new Node($"Stress arc {i + 1}"));
                node.Transform.Position = new(-6.8f + i % 6 * 2.2f, 0.55f + i / 6 * 0.5f, 5 + i / 6 * 0.55f);
                node.ElectricArc = new ElectricArcSettings
                {
                    EndOffset = new(1.6f, 0.3f, 0.2f), Seed = 201 + i, BranchCount = 2,
                    Sparks = true, Intensity = 4, LightRange = 2,
                };
            }

        Node Coil(string name, Vector3 position, float height)
        {
            Add(name + " base", Shared.Cube, floor, position + new Vector3(0, 0.12f, 0), new(1.4f, 0.24f, 1.35f));
            Add(name + " stem", cylinder, ceramic, position + new Vector3(0, height * 0.49f, 0), new(0.43f, height * 0.98f, 0.43f));
            for (var ring = 1; ring <= 5; ring++)
                Add(name + " ring", cylinder, ring % 2 == 0 ? ceramic : brass,
                    position + new Vector3(0, height * ring / 6, 0), new(0.74f, 0.095f, 0.74f));
            var terminal = Scene.Root.Add(new Node(name));
            terminal.Transform.Position = position + new Vector3(0, height, 0);
            var sphere = terminal.Add(new Node("Terminal") { Mesh = Shared.Sphere, Material = brass });
            sphere.Transform.Scale = new(0.65f, 0.43f, 0.65f);
            return terminal;
        }

        Node Cable(string name, Material material, float radius, bool closed, params Vector3[] points)
        {
            var path = new PathSettings { Closed = closed, Points = Array.ConvertAll(points, point => new SplinePoint(point)) };
            var mesh = Own(Mesh.Create(Device, SplineExtruder.Extrude(ScenePaths.Curve(path), ExtrusionProfile.Circle(radius, 8),
                new ExtrudeOptions { Spacing = 0.12f })));
            var node = Add(name, mesh, material, Vector3.Zero);
            node.Components = new NodeComponents { Path = path };
            return node;
        }
    }

    public override void Update(float deltaSeconds)
    {
        _runtime.Update(Time);
        DrawWorldLabel("BOBINE TESLA", new(-4.65f, 3.75f, -1.5f));
        DrawWorldLabel("ANELLO DI PILONI", new(4.6f, 2.9f, -4));
        DrawWorldLabel("CAVO", new(0, 0.65f, 4));
        DrawHint("K  Scintille    B  Diramazioni    M  Segmento / spline    WASD + mouse  Esplora");
    }

    protected override void OnUnload()
    {
        Log.Info($"Electric arc demo: {Renderer.ElectricSegments} rendered segments.");
        _runtime.Dispose();
    }
}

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
