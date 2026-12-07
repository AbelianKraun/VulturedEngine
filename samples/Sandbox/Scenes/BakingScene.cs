using System.Numerics;
using Vultured;
using Silk.NET.Input;

internal sealed class BakingScene : DemoScene
{
    private SceneRuntime? _runtime;
    public override string Name => "baking";
    public override string Description => "Una stanza con luce cotta, visibilità per celle e agenti che aggirano gli ostacoli.";

    protected override void OnLoad()
    {
        PlaceCamera(new(0, 5.2f, 14), new(0, 0.65f, -1.3f));
        Scene.Lighting = Lighting.Default with
        {
            SkyZenith = new(0.10f, 0.20f, 0.36f),
            SkyHorizon = new(0.24f, 0.33f, 0.45f),
            GroundColor = new(0.12f, 0.11f, 0.09f),
            CloudCoverage = 0,
        };
        SetSun(new(-0.45f, -1, -0.5f), new(0.65f, 0.82f, 1.05f));
        Scene.Rendering.Exposure = 1.12f;
        Scene.Baking = new()
        {
            Navigation = new(0.35f, 0.35f, 1.25f, 0.22f, 45),
            Occlusion = new(1.25f),
            Lightmaps = new(384, 10, 96),
            ShowNavigation = true,
        };
        var floor = Paint(new(0.43f, 0.49f, 0.56f, 1), roughness: 0.88f);
        var plaster = Paint(new(0.57f, 0.65f, 0.72f, 1), roughness: 0.85f);
        var blue = Paint(new(0.08f, 0.28f, 0.45f, 1), roughness: 0.75f);
        var copper = Paint(new(0.6f, 0.24f, 0.13f, 1), roughness: 0.8f);
        var dark = Paint(new(0.075f, 0.11f, 0.16f, 1), roughness: 0.72f);
        var glass = Paint(new(0.9f, 0.68f, 0.35f, 1), roughness: 0.5f);
        glass.EmissiveColor = new(2.4f, 1.4f, 0.42f);

        Box("Room floor", new(0, -0.18f, 0), new(16, 0.36f, 15), floor);
        Box("Rear room wall", new(0, 1.8f, -7.3f), new(16, 3.6f, 0.4f), plaster);
        Box("West room wall", new(-7.8f, 1.5f, -1.3f), new(0.4f, 3, 12), blue);
        Box("East room wall", new(7.8f, 1.5f, -1.3f), new(0.4f, 3, 12), copper);
        Box("West lintel", new(-4.75f, 3.1f, -5.8f), new(4.5f, 0.35f, 2.5f), blue);
        Box("East lintel", new(4.75f, 3.1f, -5.8f), new(4.5f, 0.35f, 2.5f), copper);
        Box("Opaque service partition", new(0, 1.65f, 0.3f), new(4.4f, 3.3f, 0.65f), blue, occluder: true);
        Box("Partition cap", new(0, 3.33f, 0.3f), new(4.6f, 0.13f, 0.78f), dark);
        Box("West obstacle", new(-4.55f, 0.65f, -1.6f), new(1.5f, 1.3f, 1.55f), copper);
        Box("East obstacle", new(4.65f, 0.55f, 1.5f), new(1.7f, 1.1f, 1.6f), plaster);
        for (var i = 0; i < 4; i++)
            Box($"Occluded crate {i + 1}", new(-1.05f + 0.7f * i, 0.43f, -2.35f), new(0.55f, 0.86f, 0.65f), copper);
        for (var i = 0; i < 2; i++)
        {
            var x = i == 0 ? -4.8f : 4.8f;
            Box($"Recessed lamp {i + 1}", new(x, 2.91f, -5.4f), new(2, 0.09f, 0.15f), glass);
            Scene.CreatePointLight($"Lamp light {i + 1}", new(x, 2.66f, -5.4f),
                new() { Color = i == 0 ? new(11, 6, 2.7f) : new(4, 8, 12), Range = 8, CastShadows = true });
        }
        Scene.CreatePointLight("Point light", new(0.1f, 2.05f, 4.2f), new() { Color = new(6.5f, 4.1f, 2.1f), Range = 7, CastShadows = true });

        var geometry = BakeGeometry.Capture(Scene);
        Scene.Navigation.Mesh = NavMeshBaker.Bake(geometry.Navigation, Scene.Baking.Navigation);
        Scene.Occlusion = OcclusionBaker.Bake(geometry.Meshes, Scene.Baking.Occlusion, cameraPosition: Scene.MainCamera.Position);
        Scene.Lightmaps = LightmapBaker.Bake(geometry, Scene.Baking.Lightmaps);
        Log.Info($"Baking: {Scene.Navigation.Mesh.Polygons.Length} nav polygons, {Scene.Navigation.Mesh.RegionCount} regions, "
            + $"{Scene.Occlusion.Cells.Length} PVS cells, {Scene.Lightmaps.Size}x{Scene.Lightmaps.Size} RGBA16F atlas.");
        _runtime = new SceneRuntime(App, Scene);
        _runtime.App.AddBehaviour<BakedOcclusionControls>(Scene.Root);
        _runtime.App.AddBehaviour<BakedLightmapControls>(Scene.Root);

        Agent("Amber rover", new(-3.3f, 0, 4.4f), new(4.75f, 0, -4.4f), new(0.95f, 0.45f, 0.11f, 1));
        Agent("Mint rover", new(3.2f, 0, -4.5f), new(-4.7f, 0, 4.6f), new(0.15f, 0.83f, 0.65f, 1));
        Agent("Ivory rover", new(5.6f, 0, 4.8f), new(-5.6f, 0, -4.5f), new(0.77f, 0.85f, 0.97f, 1));

        Node Box(string name, Vector3 position, Vector3 scale, Material material, bool occluder = false)
        {
            var node = Add(name, Shared.Cube, material, position, scale);
            node.Components = node.Components! with { BakeStatic = true, BakeOccluder = occluder };
            return node;
        }

        void Agent(string name, Vector3 from, Vector3 destination, Vector4 color)
        {
            var root = Scene.Root.Add(new Node(name));
            root.Transform.Position = from;
            var shell = Paint(color, roughness: 0.48f);
            var marker = Paint(color, roughness: 0.55f);
            marker.EmissiveColor = new(color.X, color.Y, color.Z);
            Part("Hull", new(0, 0.34f, 0), new(0.65f, 0.36f, 0.83f), shell);
            Part("Undercarriage", new(0, 0.14f, 0), new(0.55f, 0.22f, 0.69f), dark);
            Part("Sensor", new(0, 0.56f, -0.2f), new(0.25f, 0.13f, 0.24f), marker);
            _runtime.App.AddBehaviour<BakedPatrol>(root).Patrol(from, destination);

            void Part(string part, Vector3 position, Vector3 scale, Material material)
            {
                var node = root.Add(new Node(part, Shared.Cube, material));
                node.Transform.Position = position;
                node.Transform.Scale = scale;
            }
        }
    }

    public override void Update(float deltaSeconds)
    {
        _runtime!.Update(Time);
        DrawHint($"N  Navmesh   L  Lightmap   O  Occlusione   |   PVS: {Scene.OcclusionCulled} scartati");
    }

    protected override void OnUnload()
    {
        _runtime?.Dispose();
        _runtime = null;
    }
}

internal sealed class BakedPatrol : KeyScript
{
    private NavAgent _agent = null!;
    private Vector3 _start;
    private Vector3 _end;

    public override void Start()
    {
        _agent = App.Navigation.AddAgent(Node);
        _agent.Speed = 1.85f;
        _agent.TurnSpeed = 20;
    }

    public void Patrol(Vector3 start, Vector3 end)
    {
        _start = start;
        _end = end;
        _agent.Destination = end;
    }

    public override void Update(Time time)
    {
        if (_agent.Destination is { } destination && Vector3.DistanceSquared(Node.WorldMatrix.Translation, destination) < 0.12f)
            _agent.Destination = destination == _end ? _start : _end;
    }

    public override void Stop() => App.Navigation.RemoveAgent(Node);
}

internal sealed class BakedOcclusionControls : KeyScript
{
    public override void Update(Time time)
    {
        if (Pressed(Key.O)) Scene.Baking = Scene.Baking with { OcclusionEnabled = !Scene.Baking.OcclusionEnabled };
        if (Pressed(Key.N)) Scene.Baking = Scene.Baking with { ShowNavigation = !Scene.Baking.ShowNavigation };
    }
}

internal sealed class BakedLightmapControls : KeyScript
{
    public override void Update(Time time)
    {
        if (Pressed(Key.L)) Scene.Baking = Scene.Baking with { LightmapsEnabled = !Scene.Baking.LightmapsEnabled };
    }
}

