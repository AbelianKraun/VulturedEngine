using System.Numerics;
using Vultured;
using Silk.NET.Input;

internal sealed class GrassFieldScene : DemoScene
{
    private SceneRuntime _runtime = null!;
    private (int Near, int Mid, int Far) _counts;
    private int _occludedTiles;
    private Vector2 _extent;

    public override string Name => "grass-field";
    public override string Description => "Prato denso generato sulla GPU, con fiori, raffiche e una sfera che piega l'erba.";

    protected override void OnLoad()
    {
        const int samples = 257;
        const float span = 384;
        const float spacing = span / (samples - 1);
        var heights = new float[samples * samples];
        for (var z = 0; z < samples; z++)
        for (var x = 0; x < samples; x++)
        {
            var wx = x * spacing - span / 2;
            var wz = z * spacing - span / 2;
            var ridge = wz + 94 + 19 * MathF.Sin(wx * 0.044f);
            heights[z * samples + x] = 7.5f * MathF.Exp(-ridge * ridge / 1250)
                + 0.66f * MathF.Sin(wx * 0.095f + wz * 0.032f) + 0.44f * MathF.Cos(wz * 0.12f);
        }
        var field = new Heightfield(heights, samples, spacing, new Vector2(-span / 2));
        var terrain = Own(new Terrain(Device, field, new TerrainOptions { ChunkCells = 32, SplatResolution = 512 }));
        // A path for comparison with the trampled trail, which recovers instead of altering the splat map.
        for (var z = -115f; z < 40; z += 1.5f)
            terrain.Paint(1, new Vector2(-14 + 5.5f * MathF.Sin(z * 0.105f), z), 1.8f, 0.9f, 0.62f);
        PlaceCamera(new(1.7f, field.GetHeight(1.7f, 7.6f) + 2.7f, 7.6f), new(-4.4f, 1.8f, -23f));
        Scene.Camera.Far = 400;
        Scene.Lighting = Scene.Lighting with { WindVelocity = new(3.2f, -1.6f), ShadowDistance = 130 };
        Scene.Rendering.TimeOfDay = new TimeOfDay { Date = new DateOnly(2026, 6, 1), Hour = 16.4, Latitude = 42, Speed = 0 };
        Scene.Rendering.Fog.Density = 0.018f;

        var stone = Paint(new Vector4(0.27f, 0.24f, 0.17f, 1), roughness: 0.92f);
        for (var i = 0; i < 7; i++)
        {
            var x = 6.5f + ((i * 3) % 7) * 1.65f;
            var z = -8.5f - i * 1.1f;
            var rock = Scene.Root.Add(new Node("Boulder") { Mesh = Shared.Sphere, Material = stone });
            rock.Transform.Position = new(x, field.GetHeight(x, z) + 0.36f, z);
            rock.Transform.Scale = new(2.4f + 0.16f * i, 1.45f + 0.19f * (i % 3), 1.9f);
        }

        var sphere = Scene.Root.Add(new Node("Trampling sphere")
        {
            Mesh = Shared.Sphere,
            Material = Paint(new Vector4(0.08f, 0.33f, 0.48f, 1), roughness: 0.36f),
        });
        sphere.Transform.Scale = new(1.8f);
        _runtime = Own(new SceneRuntime(App, Scene));
        Renderer.Terrain = terrain;
        _runtime.App.AddBehaviour<GrassFieldMotion>(sphere).Field = field;
    }

    public override void Update(float deltaSeconds)
    {
        _runtime.Update(Time);
        _counts = Renderer.GrassLodCounts;
        _occludedTiles = Renderer.GrassOccludedTiles;
        _extent = FramebufferSize;
        DrawHint("L  Colori LOD   |   D  Densità   |   V  Vento   |   T  Calpestio   |   F  Nebbia   |   O  Hi-Z");
    }

    protected override void OnUnload()
    {
        var (near, mid, far) = _counts;
        Log.Info($"Grass field: framebuffer {(int)_extent.X}x{(int)_extent.Y}, {near + mid + far} instances ({near} near, {mid} mid, {far} cards), {_occludedTiles} occluded tiles");
    }
}

internal sealed class GrassFieldMotion : KeyScript
{
    internal Heightfield Field { get; set; } = null!;
    private const float Dense = 76;
    private static readonly GrassInteraction SphereContact = new(1.55f, 0.96f, new Vector3(0, -0.75f, 0));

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
        var x = 6.6f * MathF.Sin(angle) - 2.4f;
        var z = 3.1f * MathF.Cos(angle) - 5.2f;
        Node.Transform.Position = new(x, Field.GetHeight(x, z) + 0.86f, z);
        Node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -t * 3);

        var grass = Scene.Grass!;
        if (Pressed(Key.L)) Scene.Grass = grass = grass with { ShowLod = !grass.ShowLod };
        if (Pressed(Key.D)) Scene.Grass = grass = grass with { Density = grass.Density == Dense ? 19 : Dense };
        if (Pressed(Key.V)) Scene.Grass = grass with { WindStrength = grass.WindStrength == 0 ? 1 : 0 };
        if (Pressed(Key.F)) Scene.Rendering.Fog.Enabled = !Scene.Rendering.Fog.Enabled;
        if (Pressed(Key.O)) Scene.Grass = Scene.Grass! with { OcclusionCulling = !grass.OcclusionCulling };
        if (Pressed(Key.T) && !Scene.GrassInteractions.Remove(Node)) Scene.GrassInteractions.Add(Node, SphereContact);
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
