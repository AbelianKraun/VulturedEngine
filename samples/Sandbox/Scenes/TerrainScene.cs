using System.Numerics;
using Vultured;
using Silk.NET.Input;

/// <summary>
/// Rolling hills with painted layers, trees and bushes, a PhysX heightfield underneath, and a meadow of GPU-driven grass
/// with flowers, gusts and a rolling sphere that tramples it. F throws spheres that roll down the hills; C swaps the free
/// camera for a first-person walker (see TerrainScene.Walk.cs); a <see cref="Behaviour"/> drives the grass. A hillside of
/// nine materials has a tunnel mouth cut through the ground (see TerrainScene.Tunnel.cs), and a script digs a crater and
/// raises a mound (see TerrainScene.Sculpt.cs). A road and a river cross the hills on layers of their own, and a script moves
/// the road (see TerrainScene.Roads.cs).
/// </summary>
internal sealed partial class TerrainScene : DemoScene
{
    private const int TerrainSamples = 513;
    private const float TerrainSize = 512f;
    private const float TerrainHeight = 48f;
    private const float MeadowRadius = 28f;
    /// <summary>A gentle, low slope near the start where the vegetation leaves room for the meadow.</summary>
    private static readonly Vector2 Meadow = new(-128, 146);

    private Terrain _terrain = null!;
    private Heightfield _field = null!;
    private PhysicsPlayground? _physics;
    private SceneRuntime _runtime = null!;
    private bool _throwRequested;
    private double _lastLog;
    private (int Near, int Mid, int Far) _grassCounts;
    private int _occludedTiles;
    private Vector2 _extent;

    public override string Name => "terrain";
    public override string Description =>
        "Eroded hills, snow on gentle slopes, trees, a GPU grass meadow, a tunnel through a hole in a hillside (2), ground that a script digs up and a ball rolls into (3), and a road and a river over the hills that a script moves (4). F throws spheres, C walks in first person (WASD, Shift, Space).";

    protected override void OnLoad()
    {
        var normalized = HeightmapGenerator.Fbm(TerrainSamples, seed: 7, frequency: 2f, octaves: 5, gain: 0.45f, flatten: 1.2f);
        Scene.Landscape = new LandscapeSettings { Samples = TerrainSamples, Size = TerrainSize, Height = TerrainHeight, BaseHeight = 0 };
        _runtime = Own(new SceneRuntime(App, Scene));
        var erosion = _runtime.App.AddBehaviour<HillErosion>(Scene.Root.Add(new Node("Eroded hills")));
        _field = erosion.Shape(Heightfield.FromNormalized(normalized, TerrainSamples, TerrainSize, TerrainHeight));
        _terrain = Own(new Terrain(Device, _field, Scene.Landscape!.Options, HillsideLayers()));
        Renderer.Terrain = _terrain;
        PaintLayers();
        // Plants grow only where the grass layer is strong, so the meadow is dirt while they scatter and grass again after.
        _terrain.Paint(1, Meadow, MeadowRadius, strength: 1, falloff: 0.3f);
        _terrain.ScatterVegetation(
        [
            VegetationMeshes.ConiferKind() with { MinHeight = 14f, MinSpacing = 7f },
            VegetationMeshes.BroadleafKind() with { MaxHeight = 24f, MinSpacing = 14f, ClearanceFromEarlierKinds = 5f },
            VegetationMeshes.BushKind() with { Density = 0.22f },
        ]);
        _terrain.Paint(0, Meadow, MeadowRadius, strength: 1, falloff: 0.3f);
        // A footpath through the meadow, for comparison with the trampled trail, which recovers instead of altering the splat map.
        for (var z = -30f; z < 22; z += 1.5f)
            _terrain.Paint(1, Meadow + new Vector2(-9 + 5.5f * MathF.Sin(z * 0.105f), z), 1.8f, 0.9f, 0.62f);

        Scene.MainCamera.Far = 1500f;
        Scene.Lighting = Scene.Lighting with { WindVelocity = new(3.2f, -1.6f), ShadowDistance = 250f };
        Scene.Rendering.TimeOfDay = new TimeOfDay { Date = new DateOnly(2026, 6, 1), Hour = 16.4, Latitude = 42, Speed = 0 };
        Scene.Rendering.Fog.Density = 0.018f;
        PlaceCamera(OnMeadow(1.7f, 2.7f, 7.6f), OnMeadow(-4.4f, 1.8f, -23f));
        App.CameraController.MoveSpeed = 30f;
        App.CameraController.KeyboardBlocked = () => _walking || App.Ui.WantsKeyboard || App.Gui.WantsKeyboard;
        LoadMeadow();
        var shrubs = _runtime.App.AddBehaviour<ScatterStation>(Scene.Root.Add(new Node("Scatter brush")));
        var shrubMesh = Own(Mesh.Create(Device, VegetationMeshes.Bush()));
        var shrubMaterial = Paint(new Vector4(0.13f, 0.35f, 0.08f, 1));
        foreach (var node in shrubs.Stamp(_field, Meadow + new Vector2(6, -7)))
            node.AddMeshRenderer(shrubMesh, shrubMaterial);
        LoadPhysics();
        LoadTunnel();
        LoadSculpting();
        LoadRoads();
        Log.Info(FormattableString.Invariant(
            $"Terrain: {_terrain.ChunkCount} chunks, heights {_field.MinHeight:F1}..{_field.MaxHeight:F1} m, {_terrain.VegetationCount} plants placed"));
    }

    /// <summary>A point <paramref name="up"/> metres above the ground at (<paramref name="x"/>, <paramref name="z"/>) from the meadow's centre.</summary>
    private Vector3 OnMeadow(float x, float up, float z) =>
        new(Meadow.X + x, _field.GetHeight(Meadow.X + x, Meadow.Y + z) + up, Meadow.Y + z);

    /// <summary>Layers: 0 grass, 1 dirt, 2 rock, 3 snow. Rules fill the map by height and slope, then a brush adds a dirt path.</summary>
    private void PaintLayers()
    {
        if (Scene.Landscape!.Options.AlpineMaterials)
            _terrain.AutoPaint(SplatRule.Alpine(Scene.Landscape.SnowLine!.Value, Scene.Landscape.SnowMaxSlopeDegrees, TerrainHeight));
        else _terrain.AutoPaint([
            new SplatRule(0, MaxHeight: 38f, MaxSlopeDegrees: 22f, HeightBlend: 8f, SlopeBlend: 8f, Noise: 3f),
            new SplatRule(1, MaxHeight: 6f, HeightBlend: 3f, Weight: 0.6f, Noise: 2f),
            new SplatRule(1, MinSlopeDegrees: 12f, MaxSlopeDegrees: 30f, Weight: 0.5f),
            new SplatRule(2, MinSlopeDegrees: 28f, SlopeBlend: 6f, Weight: 2f),
            new SplatRule(3, MinHeight: Scene.Landscape!.SnowLine!.Value, MaxSlopeDegrees: Scene.Landscape.SnowMaxSlopeDegrees,
                HeightBlend: 5f, Weight: 3f, Noise: 3f),
        ]);

        // A winding dirt path, painted with the brush the way an editor would.
        for (var t = 0f; t <= 1f; t += 0.01f)
        {
            var position = new Vector2(-200f + 400f * t, 40f * MathF.Sin(t * 9f) + 60f);
            _terrain.Paint(1, position, radius: 3.5f, strength: 0.8f, falloff: 0.6f);
        }
    }

    /// <summary>Boulders on the meadow and the sphere the grass script rolls through it.</summary>
    private void LoadMeadow()
    {
        var stone = Paint(new Vector4(0.27f, 0.24f, 0.17f, 1), roughness: 0.92f);
        for (var i = 0; i < 7; i++)
        {
            var rock = Scene.Root.Add(new Node("Boulder", Shared.Sphere, stone));
            rock.Transform.Position = OnMeadow(6.5f + ((i * 3) % 7) * 1.65f, 0.36f, -8.5f - i * 1.1f);
            rock.Transform.Scale = new(2.4f + 0.16f * i, 1.45f + 0.19f * (i % 3), 1.9f);
        }

        var sphere = Scene.Root.Add(new Node("Trampling sphere", Shared.Sphere, Paint(new Vector4(0.08f, 0.33f, 0.48f, 1), roughness: 0.36f)));
        sphere.Transform.Scale = new(1.8f);
        var grass = _runtime.App.AddBehaviour<MeadowGrass>(sphere);
        grass.Field = _field;
        grass.Center = Meadow;
    }

    private void LoadPhysics()
    {
        _physics = PhysicsPlayground.TryCreate(Scene, Shared.Sphere, Paint(new Vector4(0.95f, 0.9f, 0.2f, 1), roughness: 0.25f));
        if (_physics is null) return;
        Own(_physics);
        _physics.ThrowRadius = 0.4f; // The hills are big; a small ball vanishes in the grass.
        _physics.World.CreateHeightfield(_field);
        Log.Info("Terrain physics: heightfield collider, F throws spheres, C toggles the walking camera");
    }

    public override void KeyDown(Key key)
    {
        if (key == Key.F) _throwRequested = true;
        if (key == Key.C) _toggleWalkRequested = true;
        if (key == Key.Number2) ViewTunnel();
        if (key == Key.Number3) ViewSculpting();
        if (key == Key.Number4) ViewRoads();
        if (key == Key.B) ReleaseBall();
    }

    public override void Update(float deltaSeconds)
    {
        _runtime.Update(Time);
        _grassCounts = Renderer.GrassLodCounts;
        _occludedTiles = Renderer.GrassOccludedTiles;
        _extent = FramebufferSize;
        if (_physics is not null)
        {
            UpdateWalking();
            if (_throwRequested)
            {
                _throwRequested = false;
                _physics.Throw(Scene.MainCamera, 1f);
            }
            _physics.Step(deltaSeconds);
            UpdateTunnel();
            UpdateSculpting();
            if (Options.WalkTest) LogWalkTest();
        }
        DrawHint(AtRoads ? "4  Build the road and the river    P  Move the pass    R  Road layer    X  River layer    F  Throw    C  Walk"
            : AtSculpting ? "3  Dig and raise the ground again    J  Press rings into it    F  Throw    C  Walk" : AtTunnel ? "2  Tunnel    B  Roll the ball    H  Hole    M  Hillside material    N  All layers    F  Throw    C  Walk"
            : "F  Throw    C  Walk    L  LOD colours    K  Density    V  Wind    T  Trample    G  Fog    O  Hi-Z    U  GPU / CPU grass");

        if (Time.Total - _lastLog < 1.0) return;
        _lastLog = Time.Total;
        var stats = Renderer.TerrainStats;
        Log.Info(FormattableString.Invariant(
            $"terrain: {Time.FramesPerSecond:F0} fps, {stats.Chunks} chunks, {stats.Triangles} tris, shadow chunk draws {stats.ShadowChunks}, grass {stats.GrassBlades}, vegetation {stats.Vegetation}"));
    }

    protected override void OnUnload()
    {
        var (near, mid, far) = _grassCounts;
        Log.Info($"Grass field: framebuffer {(int)_extent.X}x{(int)_extent.Y}, {near + mid + far} instances ({near} near, {mid} mid, {far} cards), {_occludedTiles} occluded tiles");
    }
}

/// <summary>Author a drainage pass and keep exposed, steep rock clear of snow.</summary>
internal sealed class HillErosion : Behaviour
{
    public override void Start() => Scene.Landscape = Scene.Landscape! with
    {
        Options = Scene.Landscape.Options with { AlpineMaterials = true, ChunkCells = 64, SplatResolution = 1024 },
        Erosion = new ErosionSettings(Iterations: 6, Incision: 0.5f), SnowLine = 39, SnowMaxSlopeDegrees = 38,
    };

    public Heightfield Shape(Heightfield source) => TerrainErosion.Apply(source, Scene.Landscape!.Erosion!);
}

/// <summary>
/// Grows the GPU-driven meadow grass through <c>Scene.Grass</c> and rolls its node through it as a trampling contact.
/// L shows the LOD colours, K halves the density, V stops the wind, T lifts the sphere off the grass, G toggles the fog,
/// O the Hi-Z occlusion culling, and U swaps the GPU field for the terrain's simpler CPU grass.
/// </summary>
internal sealed class MeadowGrass : KeyScript
{
    private const float Dense = 76;
    private static readonly GrassInteraction SphereContact = new(1.55f, 0.96f, new Vector3(0, -0.75f, 0));
    private static readonly GrassSettings CpuGrass = new() { Density = 14f, BladeWidth = 0.09f };
    private GrassSettings _gpuGrass = null!;

    internal Heightfield Field { get; set; } = null!;
    /// <summary>The meadow's centre on the terrain, which the sphere circles.</summary>
    internal Vector2 Center { get; set; }

    public override void Start()
    {
        Scene.Grass = new GrassSettings
        {
            GpuDriven = true, Density = Dense, MaxDistance = 160, FullDensityDistance = 42,
            NearLodDistance = 11, FarLodDistance = 31, LodTransition = 8, RecoveryHalfLife = 1.65f,
            MinBladeHeight = 0.27f, MaxBladeHeight = 0.71f, BladeWidth = 0.052f,
            ShortGrass = new(1, 0.75f, new Vector3(0.15f, 0.31f, 0.045f)),
            TallGrass = new(0.43f, 1.38f, new Vector3(0.29f, 0.40f, 0.065f)),
            Flowers = new(0.058f, 1.15f, new Vector3(0.94f, 0.66f, 0.19f)),
            FieldMap = MeadowMap(),
        };
        Scene.GrassInteractions[Node] = SphereContact;
    }

    public override void Update(Time time)
    {
        var t = (float)time.Total;
        var angle = t * 0.65f + 0.65f;
        var x = Center.X + 6.6f * MathF.Sin(angle) - 2.4f;
        var z = Center.Y + 3.1f * MathF.Cos(angle) - 5.2f;
        Node.Transform.Position = new(x, Field.GetHeight(x, z) + 0.86f, z);
        Node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -t * 3);

        var grass = Scene.Grass!;
        if (Pressed(Key.L)) Scene.Grass = grass = grass with { ShowLod = !grass.ShowLod };
        if (Pressed(Key.K)) Scene.Grass = grass = grass with { Density = grass.Density == Dense ? 19 : Dense };
        if (Pressed(Key.V)) Scene.Grass = grass = grass with { WindStrength = grass.WindStrength == 0 ? 1 : 0 };
        if (Pressed(Key.G)) Scene.Rendering.Fog.Enabled = !Scene.Rendering.Fog.Enabled;
        if (Pressed(Key.O)) Scene.Grass = grass = grass with { OcclusionCulling = !grass.OcclusionCulling };
        if (Pressed(Key.T) && !Scene.GrassInteractions.Remove(Node)) Scene.GrassInteractions.Add(Node, SphereContact);
        if (Pressed(Key.U))
        {
            if (grass.GpuDriven) _gpuGrass = grass;
            Scene.Grass = grass.GpuDriven ? CpuGrass : _gpuGrass;
        }
    }

    public override void Stop()
    {
        Scene.GrassInteractions.Remove(Node);
        if (Scene.Grass is not null) Scene.Grass = null;
    }

    private static GrassFieldMap MeadowMap()
    {
        const int size = 96;
        var density = new byte[size * size];
        var height = new byte[size * size];
        var color = new byte[size * size * 3];
        var species = new byte[size * size];
        for (var z = 0; z < size; z++)
        for (var x = 0; x < size; x++)
        {
            var i = z * size + x;
            var u = MathF.Sin(x * 0.46f) * MathF.Cos(z * 0.29f);
            var v = MathF.Sin((x + z) * 0.22f);
            density[i] = (byte)(226 + 27 * u);
            height[i] = (byte)(132 + 24 * v);
            color[3 * i] = (byte)(230 + 23 * u);
            color[3 * i + 1] = (byte)(236 + 18 * v);
            color[3 * i + 2] = (byte)(232 + 22 * u);
            if (u > 0.73f && v < -0.55f) species[i] = 2;
        }
        return new GrassFieldMap(size) { Density = density, Height = height, ColorRgb = color, Species = species };
    }
}
