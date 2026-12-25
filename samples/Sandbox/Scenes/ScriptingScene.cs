using System.Numerics;
using Vultured;
using Vultured.Ecs;

/// <summary>
/// Scripting on one island in the ocean, every station driven by <see cref="Behaviour"/> scripts run by one
/// <see cref="SceneRuntime"/>, the way a game built in the editor runs. The scripts reach Vultured through
/// <see cref="Behaviour.Scene"/> and <see cref="Behaviour.App"/>, never through the renderer. In front: scene loading,
/// the hub (sky clock, effects, weather, ocean and glowing bodies) and the authored components. In the middle: two ECS
/// systems, meshes made at runtime, and lights and cameras as components. At the back: a room with baked light,
/// visibility and navigation. At the front left, three nodes share one script and differ only in its saved fields.
/// At the front right, a tower of crates that a save slot puts back and a ball launched through two trigger gates.
/// </summary>
internal sealed class ScriptingScene : DemoScene
{
    private static readonly Vector3 SceneLoadingStation = new(-11, 0, 1);
    private static readonly Vector3 AuthoredStation = new(11, 0, 0);
    private static readonly Vector3 EcsStation = new(-11, 0, -9);
    private static readonly Vector3 RuntimeMeshStation = new(0, 0, -6);
    private static readonly Vector3 EntitiesStation = new(11, 0, -9);
    private static readonly Vector3 BakingStation = new(0, 0.03f, -22);
    private static readonly Vector3 FieldsStation = new(-5.6f, 0, 5);
    private static readonly Vector3 SavesStation = new(4.2f, 0, 4.4f);
    private static readonly Vector3 LifecycleStation = new(7.6f, 0, 4.9f);

    private record struct Orbit(Vector3 Center, float Radius, float Speed, float Phase, float Height);
    private record struct Spin(float Speed);

    private sealed class OrbitSystem : ISystem
    {
        private float _time;

        public void Update(Vultured.Ecs.World world, float deltaSeconds)
        {
            _time += deltaSeconds;
            foreach (var e in world.Query<Orbit, SceneNode>())
            {
                var o = world.Get<Orbit>(e);
                var a = o.Phase + _time * o.Speed;
                world.Get<SceneNode>(e).Node.Transform.Position = o.Center + new Vector3(MathF.Cos(a) * o.Radius, o.Height, MathF.Sin(a) * o.Radius);
            }
        }
    }

    private sealed class SpinSystem : ISystem
    {
        public void Update(Vultured.Ecs.World world, float deltaSeconds)
        {
            foreach (var e in world.Query<Spin, SceneNode>())
            {
                var transform = world.Get<SceneNode>(e).Node.Transform;
                transform.Rotation *= Quaternion.CreateFromAxisAngle(Vector3.UnitY, world.Get<Spin>(e).Speed * deltaSeconds);
            }
        }
    }

    private readonly Vultured.Ecs.World _world = new();
    private readonly SystemRunner _systems = new();
    private readonly Dictionary<string, Node> _layers = new(StringComparer.Ordinal);
    private SceneRuntime? _runtime;
    private SceneLoading? _loader;
    private Mesh _layerBox = null!;
    private Dictionary<string, Material> _layerMaterials = null!;

    public override string Name => "scripting";
    public override string Description =>
        "Scripts drive an island: sky clock, effects, weather and ocean, physics bodies, ECS systems, runtime meshes, light and camera components, " +
        "authored components, additive scene loading, script fields set per node, save games, collision callbacks with timers and slow motion, and a room with baked light, visibility and navigation.";

    protected override void OnLoad()
    {
        // The bake reads the lights in the scene, so it runs before the other stations add theirs.
        AddBakingRoom();
        AddEcsStation();
        AddEntitiesStation();
        AddRuntimeMeshStation();
        var fixture = AddAuthoredStation(out var flow);
        AddSceneLoadingStation();
        var saves = Station("Save games", SavesStation);
        SaveStation.Build(saves, Shared.Cube, () => Paint(Vector4.One, roughness: 0.55f));
        var launch = Station("Launch sequence", LifecycleStation);
        LaunchSequence.Build(launch, Shared, color => Paint(color));

        _runtime = new SceneRuntime(App, Scene, assets: new SceneRuntimeResources
        {
            AssetPath = name => Path.Combine(AppContext.BaseDirectory, "Assets", name),
            ReadModel = key => key == "fixture" ? fixture : throw new FileNotFoundException(key),
            ResolveLinearTexture = key => key == "flow" ? flow : Shared.Bumps,
            Scenes = _loader,
        });
        var game = _runtime.App;
        var profiling = Station("Frame debugger", EcsStation);
        game.AddBehaviour<FrameProfileScript>(profiling);
        game.AddBehaviour<FrameBreakdownScript>(profiling);
        game.AddBehaviour<SecondViewScript>(Scene.Root.Add(new Node("Second view")));
        game.AddBehaviour<SkyClockScript>(Scene.Root.Add(new Node("Sky clock")));
        game.AddBehaviour<EffectsScript>(Scene.Root.Add(new Node("Effects")));
        game.AddBehaviour<SpawnerScript>(Scene.Root.Add(new Node("Spawner")));
        game.AddBehaviour<WeatherOceanScript>(Scene.Root.Add(new Node("Weather and ocean")));
        game.AddBehaviour<LightsAndCamerasScript>(Station("Lights and cameras", EntitiesStation));
        game.AddBehaviour<RuntimeMeshScript>(Station("Runtime meshes", RuntimeMeshStation));
        game.AddBehaviour<ComponentControls>(Station("Component controls", AuthoredStation));
        game.AddBehaviour<SceneKeys>(Station("Scene controls", SceneLoadingStation));
        AddFieldsStation(game);
        game.AddBehaviour<SaveStation>(saves);
        var high = launch.Find("High gate")!;
        high.SetBehaviourField<EntryGate>(nameof(EntryGate.Idle), new Vector3(0.3f, 0.8f, 0.35f));
        high.SetBehaviourField<EntryGate>(nameof(EntryGate.Occupied), new Vector3(0.95f, 0.15f, 0.6f));
        game.AddBehaviour<EntryGate>(launch.Find("Low gate")!);
        game.AddBehaviour<EntryGate>(high);
        game.AddBehaviour<LaunchSequence>(launch);
        var sequence = Station("Timeline", SceneLoadingStation + new Vector3(3, 0.8f, 0));
        sequence.AddMeshRenderer(_layerBox, _layerMaterials["Accent"]);
        game.AddBehaviour<SequenceStation>(sequence);
        game.AddBehaviour<BakedOcclusionControls>(Scene.Root.Find("Baked room")!);
        game.AddBehaviour<BakedLightmapControls>(Scene.Root.Find("Baked room")!);
        AddRovers();
        game.AddBehaviour<HintScript>(Scene.Root.Add(new Node("Hint")));
        _ = _loader!.Load("Blue");
        _loader.Update();
    }

    private Node Station(string name, Vector3 position)
    {
        var node = Scene.Root.Add(new Node(name));
        node.Transform.Position = position;
        return node;
    }

    private void AddBakingRoom()
    {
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

        var room = Station("Baked room", BakingStation);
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
            Scene.CreatePointLight($"Lamp light {i + 1}", BakingStation + new Vector3(x, 2.66f, -5.4f),
                new() { Color = i == 0 ? new(11, 6, 2.7f) : new(4, 8, 12), Range = 8, CastShadows = true });
        }
        Scene.CreatePointLight("Room light", BakingStation + new Vector3(0.1f, 2.05f, 4.2f),
            new() { Color = new(6.5f, 4.1f, 2.1f), Range = 7, CastShadows = true });

        var geometry = BakeGeometry.Capture(Scene);
        Scene.Navigation.Mesh = NavMeshBaker.Bake(geometry.Navigation, Scene.Baking.Navigation);
        Scene.Occlusion = OcclusionBaker.Bake(geometry.Meshes, Scene.Baking.Occlusion, cameraPosition: BakingStation + new Vector3(0, 5.2f, 14));
        Scene.Lightmaps = LightmapBaker.Bake(geometry, Scene.Baking.Lightmaps);
        Log.Info($"Baking: {Scene.Navigation.Mesh.Polygons.Length} nav polygons, {Scene.Navigation.Mesh.RegionCount} regions, "
            + $"{Scene.Occlusion.Cells.Length} PVS cells, {Scene.Lightmaps.Size}x{Scene.Lightmaps.Size} RGBA16F atlas.");

        void Box(string name, Vector3 position, Vector3 scale, Material material, bool occluder = false)
        {
            var node = room.Add(new Node(name, Shared.Cube, material));
            node.Transform.Position = position;
            node.Transform.Scale = scale;
            node.Components = node.Components! with { BakeStatic = true, BakeOccluder = occluder };
        }
    }

    /// <summary>Three rovers patrol the baked room on its navmesh, each between two corners.</summary>
    private void AddRovers()
    {
        var dark = Paint(new(0.075f, 0.11f, 0.16f, 1), roughness: 0.72f);
        Rover("Amber rover", new(-3.3f, 0, 4.4f), new(4.75f, 0, -4.4f), new(0.95f, 0.45f, 0.11f, 1));
        Rover("Mint rover", new(3.2f, 0, -4.5f), new(-4.7f, 0, 4.6f), new(0.15f, 0.83f, 0.65f, 1));
        Rover("Ivory rover", new(5.6f, 0, 4.8f), new(-5.6f, 0, -4.5f), new(0.77f, 0.85f, 0.97f, 1));

        void Rover(string name, Vector3 from, Vector3 destination, Vector4 color)
        {
            from += BakingStation;
            destination += BakingStation;
            var root = Station(name, from);
            var shell = Paint(color, roughness: 0.48f);
            var marker = Paint(color, roughness: 0.55f);
            marker.EmissiveColor = new(color.X, color.Y, color.Z);
            Part("Hull", new(0, 0.34f, 0), new(0.65f, 0.36f, 0.83f), shell);
            Part("Undercarriage", new(0, 0.14f, 0), new(0.55f, 0.22f, 0.69f), dark);
            Part("Sensor", new(0, 0.56f, -0.2f), new(0.25f, 0.13f, 0.24f), marker);
            _runtime!.App.AddBehaviour<BakedPatrol>(root).Patrol(from, destination);

            void Part(string part, Vector3 position, Vector3 scale, Material material)
            {
                var node = root.Add(new Node(part, Shared.Cube, material));
                node.Transform.Position = position;
                node.Transform.Scale = scale;
            }
        }
    }

    /// <summary>Six spheres orbiting a pedestal and a ring of spinning cubes, moved only by two ECS systems.</summary>
    private void AddEcsStation()
    {
        Add("Pedestal", Shared.Cube, Paint(new Vector4(0.8f, 0.8f, 0.8f, 1), roughness: 0.6f),
            EcsStation + new Vector3(0, 0.6f, 0), new Vector3(0.8f, 1.2f, 0.8f));
        _systems.Add(new OrbitSystem());
        _systems.Add(new SpinSystem());
        for (var i = 0; i < 6; i++)
        {
            var node = new Node($"Orbiter {i}", Shared.Sphere, Paint(new Vector4(0.3f + i * 0.1f, 0.9f - i * 0.12f, 0.5f, 1)));
            node.Transform.Scale = new Vector3(0.25f);
            var e = _world.CreateWithNode(node, Scene.Root);
            _world.Add(e, new Orbit(EcsStation, Radius: 2.2f, Speed: 0.8f, Phase: i * MathF.Tau / 6, Height: 2.4f));
        }
        for (var i = 0; i < 12; i++)
        {
            var angle = i * MathF.Tau / 12;
            var node = new Node($"Spinner {i}", Shared.Cube, Paint(new Vector4(SharedAssets.HueToRgb(i / 12f), 1), roughness: 0.4f));
            node.Transform.Position = EcsStation + new Vector3(MathF.Cos(angle) * 3.2f, 0.25f, MathF.Sin(angle) * 3.2f);
            node.Transform.Scale = new Vector3(0.5f);
            _world.Add(_world.CreateWithNode(node, Scene.Root), new Spin(0.5f + i * 0.15f));
        }
    }

    /// <summary>The props the lights-and-cameras script lights; the script creates the lights and the overhead camera.</summary>
    private void AddEntitiesStation()
    {
        Add("Stone pillar", Shared.Cube, Paint(new Vector4(0.8f, 0.78f, 0.74f, 1), roughness: 0.7f),
            EntitiesStation + new Vector3(-1.6f, 1, -0.8f), new Vector3(0.6f, 2, 0.6f));
        Add("Ball", Shared.Sphere, Paint(new Vector4(0.9f, 0.9f, 0.92f, 1), roughness: 0.25f), EntitiesStation + new Vector3(1.2f, 0.5f, 0.2f));
        Add("Crate", Shared.Cube, Paint(new Vector4(0.55f, 0.4f, 0.26f, 1), roughness: 0.6f),
            EntitiesStation + new Vector3(0.1f, 0.4f, -1.9f), new Vector3(0.8f));
        Add("Target", Shared.Sphere, Paint(new Vector4(0.2f, 0.6f, 0.9f, 1), roughness: 0.4f),
            EntitiesStation + new Vector3(2.4f, 0.2f, -1.2f), new Vector3(0.4f));
    }

    /// <summary>A bowl with a triangle collider and three balls to drop in it; the script swaps the bowl's cube for a mesh.</summary>
    private void AddRuntimeMeshStation()
    {
        // The bowl starts as the shared cube so the scene can build its triangle collider; the script swaps the mesh.
        var bowl = Add("Bowl", Shared.Cube, Paint(new Vector4(0.82f, 0.74f, 0.62f, 1), roughness: 0.55f), RuntimeMeshStation + new Vector3(0, 0.02f, -2.7f));
        bowl.Components = bowl.Components! with { Body = new BodySettings { Shape = BodyShape.TriangleMesh } };
        Vector4[] colors = [new(0.85f, 0.2f, 0.15f, 1), new(0.2f, 0.45f, 0.9f, 1), new(0.95f, 0.75f, 0.15f, 1)];
        for (var i = 0; i < colors.Length; i++)
        {
            var angle = i * MathF.Tau / colors.Length;
            var ball = Add($"Ball {i + 1}", Shared.Sphere, Paint(colors[i], roughness: 0.3f),
                RuntimeMeshStation + new Vector3(MathF.Cos(angle) * 0.9f, 1.4f + 0.3f * i, -2.7f + MathF.Sin(angle) * 0.9f), new Vector3(0.3f));
            ball.Components = ball.Components! with { Body = new BodySettings { Motion = BodyMotion.Dynamic, Shape = BodyShape.Sphere } };
        }
    }

    /// <summary>
    /// Serializable components: a camera on a monitor, 3D text, flowing water with ripples, cloth, a soft body, a body on its
    /// own collision layer and a glTF animator. Returns the glTF the animator reads and the river's flow map.
    /// </summary>
    private ImportedModel AddAuthoredStation(out Texture flow)
    {
        var station = AuthoredStation;
        CreateNode("Title", station + new Vector3(0, 3.1f, -1.6f), new()
        {
            WorldText = new WorldTextSettings { Text = "COMPONENTS", Size = 0.4f, Alignment = TextAlign.Center },
        });
        flow = Own(new Texture(Device, 2, 2,
            [125, 225, 0, 255, 139, 238, 0, 255, 130, 212, 0, 255, 111, 235, 0, 255], srgb: false));
        var river = CreateNode("River", station + new Vector3(0, 0.23f, 2.45f), new()
        {
            Water = new WaterSettings
            {
                Shape = WaterShape.Mesh, Waves = WaterWaves.Flow, FlowMap = "flow", NormalMap = "normal", Absorption = new(3.1f, 1.15f, 0.76f),
            },
        });
        river.Transform.Scale = new Vector3(8, 1, 2.5f);
        CreateNode("Ripple", station + new Vector3(0.3f, 0.02f, 2.35f), new()
        {
            Ripple = new RippleSettings { WaterNode = river.Id.ToString(), Radius = 0.65f, Interval = 0.75f, Strength = 3 },
        });
        var cloth = CreateNode("Flag", station + new Vector3(-2.2f, 2.55f, -0.8f), new()
        {
            Cloth = new ClothSettings { Width = 2.2f, Length = 1.15f, Pin = ClothPin.FirstRow, Color = new(0.95f, 0.36f, 0.13f, 1) },
        });
        cloth.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
        Add("Flag rail", Shared.Cube, Paint(new(0.16f, 0.18f, 0.23f, 1)),
            station + new Vector3(-2.2f, 3.13f, -0.8f), new(2.4f, 0.055f, 0.055f));
        CreateNode("Jelly", station + new Vector3(0, 2.2f, -0.3f), new() { SoftBody = new SoftBodySettings() });

        var monitor = Add("Monitor", Shared.Cube, Paint(Vector4.One), station + new Vector3(2.2f, 1.45f, -1.2f), new(2, 1.2f, 0.1f));
        monitor.LayerMask = 2;
        CreateNode("Monitor camera", station + new Vector3(0, 1.35f, 4.6f), new()
        {
            Camera = new CameraSettings { LayerMask = 1, OutputWidth = 640, OutputHeight = 384, MonitorNode = monitor.Id.ToString() },
        });
        var ball = Add("Filtered ball", Shared.Sphere, Paint(new(1, 0.62f, 0.13f, 1)), station + ComponentControls.BallStart, new(0.54f));
        ball.Tag = "Filtered";
        ball.Components = ball.Components! with { Body = new BodySettings { Motion = BodyMotion.Dynamic, Shape = BodyShape.Sphere, Radius = 0.5f, Layer = 1 } };

        // The fixture as the editor instantiates a glTF: Mesh Renderers with glb: keys under a node whose Animator names the asset.
        var data = SkinnedGltfFixture.Import();
        var model = Own(Model.Create(Device, Renderer, data));
        var ribbon = Scene.Root.Add(ModelHierarchy.CreateHierarchy(data, "fixture"));
        ribbon.Name = "Animator";
        ribbon.Transform.Position = station + new Vector3(-1.3f, 0.02f, 0.1f);
        ribbon.Components = new() { Animator = new AnimatorSettings { Asset = "fixture", ClipIndex = 0 } };
        ResolveParts(ribbon, model);
        return data;
    }

    private static void ResolveParts(Node node, Model model)
    {
        if (node.Components?.MeshRenderer?.Mesh is { } key && model.FindPart(key[(key.IndexOf('#') + 1)..])?.MeshRenderer is { } part)
        {
            node.MeshRenderer!.Mesh = part.Mesh;
            node.MeshRenderer.Material = part.Material;
        }
        foreach (var child in node.Children) ResolveParts(child, model);
    }

    /// <summary>One script on three nodes. The nodes save different field values, as the inspector does; the first keeps the defaults.</summary>
    private void AddFieldsStation(AppServices game)
    {
        var plain = Station("Pinwheel defaults", FieldsStation + new Vector3(-1.8f, 0, 0));
        var tall = Station("Pinwheel tall", FieldsStation);
        tall.SetBehaviourField<Pinwheel>(nameof(Pinwheel.Tint), new Vector3(0.95f, 0.2f, 0.12f));
        tall.SetBehaviourField<Pinwheel>(nameof(Pinwheel.Height), 2.6f);
        tall.SetBehaviourField<Pinwheel>(nameof(Pinwheel.Blades), 7);
        tall.SetBehaviourField<Pinwheel>(nameof(Pinwheel.Speed), -200f);
        var watcher = Station("Pinwheel watcher", FieldsStation + new Vector3(1.8f, 0, -1.4f));
        watcher.SetBehaviourField<Pinwheel>(nameof(Pinwheel.Tint), new Vector3(0.2f, 0.75f, 0.3f));
        watcher.SetBehaviourField<Pinwheel>(nameof(Pinwheel.Style), BladeStyle.Paddles);
        watcher.SetBehaviourField<Pinwheel>(nameof(Pinwheel.Facing), tall);
        foreach (var node in new[] { plain, tall, watcher }) game.AddBehaviour<Pinwheel>(node);
    }

    private Node CreateNode(string name, Vector3 position, NodeComponents components)
    {
        var node = Scene.Root.Add(new Node(name) { Components = components });
        node.Transform.Position = position;
        return node;
    }

    /// <summary>A catalog of three one-cube scenes the scene-controls script loads, adds and unloads.</summary>
    private void AddSceneLoadingStation()
    {
        _layerBox = Own(Mesh.Create(App.Device, MeshData.Cube(1.3f)));
        _layerMaterials = new(StringComparer.Ordinal)
        {
            ["Blue"] = Paint(new(0.06f, 0.36f, 0.8f, 1)),
            ["Amber"] = Paint(new(0.95f, 0.32f, 0.06f, 1)),
            ["Accent"] = Paint(new(0.24f, 0.72f, 0.31f, 1)),
        };
        _loader = new SceneLoading(["Blue", "Amber", "Accent"], ReadLayer, ActivateLayer, RemoveLayer);
    }

    private static Scene ReadLayer(string name)
    {
        var scene = new Scene();
        scene.Root.Name = name;
        scene.Root.Transform.Position = SceneLoadingStation;
        scene.Root.Add(new Node(name + " cube")).Transform.Position = name == "Accent" ? new(2, 0.65f, 0) : new(0, 0.65f, 0);
        return scene;
    }

    private void ActivateLayer(string name, Scene incoming, SceneLoadMode mode)
    {
        if (mode == SceneLoadMode.Replace)
            foreach (var existing in _layers.Keys.ToArray()) RemoveLayer(existing);
        var cube = incoming.Root.Children.Single();
        cube.AddMeshRenderer(_layerBox, _layerMaterials[name]);
        _layers.Add(name, Scene.Root.Add(incoming.Root));
    }

    private void RemoveLayer(string name)
    {
        if (_layers.Remove(name, out var node)) Scene.Root.Remove(node);
    }

    public override void Update(float deltaSeconds)
    {
        _loader!.Update();
        _systems.Update(_world, deltaSeconds);
        _runtime!.Update(Time);
        DrawWorldLabel("Scene loading", SceneLoadingStation + new Vector3(1, 2.2f, 0));
        DrawWorldLabel("Script fields", FieldsStation + new Vector3(0, 3.8f, 0));
        var saves = _runtime.App.GetBehaviour<SaveStation>(Scene.Root.Find("Save games")!)!;
        DrawWorldLabel($"Save games: {saves.Hits} hits", SavesStation + new Vector3(0, 2.6f, 0));
        var gate = _runtime.App.GetBehaviour<EntryGate>(Scene.Root.Find("Low gate")!)!;
        DrawWorldLabel($"Callbacks and timers: {gate.Entries} entries", LifecycleStation + new Vector3(0, 3.9f, 0));
        DrawWorldLabel("ECS systems", EcsStation + new Vector3(0, 3.3f, 0));
        DrawWorldLabel("Runtime meshes", RuntimeMeshStation + new Vector3(0, 2.4f, -2.7f));
        DrawWorldLabel("Lights and cameras", EntitiesStation + new Vector3(0, 3, -0.8f));
        DrawWorldLabel("Baked room", BakingStation + new Vector3(0, 4.2f, -7.3f));
    }

    protected override void OnUnload()
    {
        _runtime?.Dispose();
        _loader?.Dispose();
    }
}
