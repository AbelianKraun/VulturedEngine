using System.Numerics;
using Vultured;
using Silk.NET.Input;

/// <summary>
/// Rolling hills with painted layers, grass and trees, a PhysX heightfield underneath. F throws spheres that roll down
/// the hills; C swaps the free camera for a first-person walker (see TerrainScene.Walk.cs).
/// </summary>
internal partial class TerrainScene : DemoScene
{
    private const int TerrainSamples = 513;
    private const float TerrainSize = 512f;
    private const float TerrainHeight = 48f;

    private Terrain _terrain = null!;
    private Heightfield _field = null!;
    protected Heightfield TerrainField => _field;
    private PhysicsPlayground? _physics;
    private bool _throwRequested;
    private double _lastLog;

    public override string Name => "terrain";
    public override string Description =>
        "Terreno con strati dipinti, erba e alberi; F lancia sfere, C cammina in prima persona (WASD, Maiusc, Spazio).";

    protected override void OnLoad()
    {
        var normalized = HeightmapGenerator.Fbm(TerrainSamples, seed: 7, frequency: 2f, octaves: 5, gain: 0.45f, flatten: 1.2f);
        _field = Heightfield.FromNormalized(normalized, TerrainSamples, TerrainSize, TerrainHeight);
        _terrain = Own(new Terrain(Device, _field));
        Renderer.Terrain = _terrain;
        PaintLayers();
        _terrain.Grass = new GrassSettings { Density = 14f, BladeWidth = 0.09f };
        _terrain.ScatterVegetation(
        [
            VegetationMeshes.ConiferKind() with { MinHeight = 14f, MinSpacing = 7f },
            VegetationMeshes.BroadleafKind() with { MaxHeight = 24f, MinSpacing = 14f, ClearanceFromEarlierKinds = 5f },
            VegetationMeshes.BushKind() with { Density = 0.22f },
        ]);

        Scene.MainCamera.Far = 1500f;
        Scene.Lighting = Scene.Lighting with { ShadowDistance = 250f };
        var start = new Vector2(-150, 170);
        PlaceCamera(new Vector3(start.X, _field.GetHeight(start.X, start.Y) + 14f, start.Y),
            new Vector3(-60f, _field.GetHeight(-60f, 80f), 80f));
        App.CameraController.MoveSpeed = 30f;
        App.CameraController.KeyboardBlocked = () => _walking || App.Ui.WantsKeyboard || App.Gui.WantsKeyboard;
        LoadPhysics();
        Log.Info(FormattableString.Invariant(
            $"Terrain: {_terrain.ChunkCount} chunks, heights {_field.MinHeight:F1}..{_field.MaxHeight:F1} m, {_terrain.VegetationCount} plants placed"));
    }

    /// <summary>Layers: 0 grass, 1 dirt, 2 rock, 3 snow. Rules fill the map by height and slope, then a brush adds a dirt path.</summary>
    private void PaintLayers()
    {
        _terrain.AutoPaint([
            new SplatRule(0, MaxHeight: 38f, MaxSlopeDegrees: 22f, HeightBlend: 8f, SlopeBlend: 8f, Noise: 3f),
            new SplatRule(1, MaxHeight: 6f, HeightBlend: 3f, Weight: 0.6f, Noise: 2f),
            new SplatRule(1, MinSlopeDegrees: 12f, MaxSlopeDegrees: 30f, Weight: 0.5f),
            new SplatRule(2, MinSlopeDegrees: 28f, SlopeBlend: 6f, Weight: 2f),
            new SplatRule(3, MinHeight: 39f, MaxSlopeDegrees: 38f, HeightBlend: 5f, Weight: 3f, Noise: 3f),
        ]);

        // A winding dirt path, painted with the brush the way an editor would.
        for (var t = 0f; t <= 1f; t += 0.01f)
        {
            var position = new Vector2(-200f + 400f * t, 40f * MathF.Sin(t * 9f) + 60f);
            _terrain.Paint(1, position, radius: 3.5f, strength: 0.8f, falloff: 0.6f);
        }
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
    }

    public override void Update(float deltaSeconds)
    {
        if (_physics is not null)
        {
            UpdateWalking();
            if (_throwRequested)
            {
                _throwRequested = false;
                _physics.Throw(Scene.MainCamera, 1f);
            }
            _physics.Step(deltaSeconds);
            if (Options.WalkTest) LogWalkTest();
        }

        if (Time.Total - _lastLog < 1.0) return;
        _lastLog = Time.Total;
        var stats = Renderer.TerrainStats;
        Log.Info(FormattableString.Invariant(
            $"terrain: {Time.FramesPerSecond:F0} fps, {stats.Chunks} chunks, {stats.Triangles} tris, shadow chunk draws {stats.ShadowChunks}, grass {stats.GrassBlades}, vegetation {stats.Vegetation}"));
    }
}
