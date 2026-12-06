using System.Numerics;
using Vultured;
using Silk.NET.Input;

internal sealed class MirrorsScene : DemoScene
{
    public override string Name => "mirrors";
    public override string Description => "Tre specchi in un bagno: parete, pavimento satinato e vetro deformante.";
    public override bool FreeCamera => !_controls.AnimateCamera;

    private SceneRuntime _runtime = null!;
    private MirrorDemoBehaviour _controls = null!;

    protected override void OnLoad()
    {
        PlaceCamera(new(0.35f, 2.45f, 6.2f), new(0, 1.48f, -1.2f));
        Scene.Camera.FieldOfView = 0.86f;
        Scene.Lighting = Scene.Lighting with
        {
            SunDirection = Vector3.Normalize(new Vector3(0.52f, -0.75f, -0.43f)),
            SunColor = new(1.45f, 1.34f, 1.14f),
            CloudCoverage = 0.15f,
        };
        var grout = Paint(new(0.13f, 0.19f, 0.20f, 1), roughness: 0.86f);
        var tiles = new[]
        {
            Paint(new(0.32f, 0.55f, 0.53f, 1), roughness: 0.38f),
            Paint(new(0.38f, 0.62f, 0.59f, 1), roughness: 0.33f),
            Paint(new(0.27f, 0.48f, 0.48f, 1), roughness: 0.43f),
        };
        var floorTile = Paint(new(0.55f, 0.46f, 0.34f, 1), roughness: 0.72f);
        var frame = Paint(new(0.19f, 0.095f, 0.037f, 1), metallic: 0.66f, roughness: 0.24f);
        var white = Paint(new(0.84f, 0.89f, 0.85f, 1), roughness: 0.23f);
        var cabinet = Paint(new(0.055f, 0.16f, 0.19f, 1), roughness: 0.53f);
        var coral = Paint(new(0.81f, 0.19f, 0.105f, 1), roughness: 0.35f);
        var ochre = Paint(new(0.83f, 0.50f, 0.065f, 1), roughness: 0.41f);
        var glass = Paint(new(0.10f, 0.15f, 0.15f, 1), metallic: 0.62f, roughness: 0.25f);
        var waves = Own(CreateWaveNormalMap());
        var warpedGlass = Own(Renderer.CreateMaterial(Shared.White, baseColor: glass.BaseColor, normalMap: waves));
        warpedGlass.Metallic = 0.62f;
        warpedGlass.Roughness = 0.25f;

        Node Block(string name, Material material, Vector3 position, Vector3 size) =>
            Add(name, Shared.Cube, material, position, size);
        Block("Back wall", grout, new(0, 1.8f, -2.72f), new(9.7f, 3.6f, 0.26f));
        Block("Left wall", grout, new(-4.81f, 1.8f, 0), new(0.22f, 3.6f, 5.5f));
        Block("Right wall", grout, new(4.81f, 1.8f, 0), new(0.22f, 3.6f, 5.5f));
        Block("Ceiling soffit", white, new(0, 3.68f, -1.60f), new(9.7f, 0.19f, 2.0f));
        Block("Floor grout", grout, new(0, -0.11f, 1.75f), new(9.7f, 0.2f, 9.0f));
        for (var row = 0; row < 8; row++)
        for (var col = 0; col < 16; col++)
            Block("Glazed wall tile", tiles[(row * 2 + col) % tiles.Length],
                new((col - 7.5f) * 0.60f, (row + 0.5f) * 0.45f, -2.57f), new(0.584f, 0.434f, 0.045f));
        for (var z = 0; z < 12; z++)
        for (var x = 0; x < 12; x++)
            Block("Sandstone floor tile", (x + z) % 4 == 0 ? white : floorTile,
                new((x - 5.5f) * 0.8f, -0.027f, -2.23f + z * 0.8f), new(0.781f, 0.05f, 0.781f));

        var quad = Own(Mesh.Create(Device, MeshData.Plane()));
        var vertical = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
        Node WallMirror(string name, Vector3 position, float width, float height, Material material)
        {
            Block(name + " frame", frame, position - new Vector3(0, 0, 0.045f), new(width + 0.16f, height + 0.16f, 0.074f));
            var node = Add(name, quad, material, position, new(width, 1, height));
            node.Transform.Rotation = vertical;
            return node;
        }

        var wall = WallMirror("Vanity mirror", new(-1.65f, 2.23f, -2.45f), 3.15f, 1.57f, glass);
        var funhouse = WallMirror("Funhouse mirror", new(2.40f, 1.97f, -2.45f), 1.84f, 2.10f, warpedGlass);
        Block("Floor mirror frame", frame, new(0.25f, 0.002f, 0.55f), new(2.98f, 0.036f, 2.13f));
        var floor = Add("Satin floor mirror", quad, glass, new(0.25f, 0.023f, 0.55f), new(2.84f, 1, 1.99f));

        Block("Vanity cabinet", cabinet, new(-1.65f, 0.53f, -2.04f), new(3.04f, 0.72f, 0.86f));
        Block("Porcelain countertop", white, new(-1.65f, 0.94f, -1.99f), new(3.19f, 0.13f, 1.04f));
        foreach (var x in new[] { -2.38f, -0.92f })
        {
            Block("Drawer front", cabinet, new(x, 0.59f, -1.585f), new(1.40f, 0.31f, 0.052f));
            Block("Drawer pull", frame, new(x, 0.68f, -1.54f), new(0.39f, 0.037f, 0.044f));
            Add("Basin", Shared.Sphere, white, new(x, 1.04f, -1.91f), new(1.03f, 0.16f, 0.67f));
            Add("Basin inset", Shared.Sphere, cabinet, new(x, 1.11f, -1.91f), new(0.76f, 0.06f, 0.44f));
            Block("Faucet riser", frame, new(x, 1.17f, -2.28f), new(0.07f, 0.31f, 0.07f));
            Block("Faucet spout", frame, new(x, 1.32f, -2.17f), new(0.07f, 0.07f, 0.26f));
        }
        Block("Towel rail", frame, new(2.4f, 0.78f, -2.36f), new(1.7f, 0.045f, 0.12f));
        Block("Coral towel", coral, new(2.66f, 0.55f, -2.28f), new(0.54f, 0.53f, 0.052f));
        Block("Ochre towel", ochre, new(2.00f, 0.52f, -2.28f), new(0.48f, 0.61f, 0.052f));
        var lamp = Paint(new(0.95f, 0.8f, 0.56f, 1));
        lamp.EmissiveColor = new(2.3f, 1.75f, 0.96f);
        Block("Opal vanity light", lamp, new(-1.65f, 3.23f, -2.39f), new(2.8f, 0.095f, 0.14f));
        Block("Opal tall mirror light", lamp, new(2.4f, 3.23f, -2.39f), new(1.58f, 0.095f, 0.14f));
        Scene.PointLights.Add(new PointLight(new(-1.65f, 3.11f, -1.98f), new(15, 11, 6), Range: 7));
        Scene.PointLights.Add(new PointLight(new(2.4f, 3.11f, -1.98f), new(13, 9, 6), Range: 7));

        // The tall shelf sits behind the starting camera and can be seen in the wall mirrors.
        Block("Rear shelf", cabinet, new(-2.20f, 1.20f, 6.7f), new(2.1f, 2.4f, 0.5f));
        Block("Folded coral linen", coral, new(-2.6f, 2.54f, 6.7f), new(0.65f, 0.23f, 0.63f));
        Block("Folded ochre linen", ochre, new(-1.8f, 2.52f, 6.7f), new(0.64f, 0.20f, 0.63f));
        var orb = Add("Moving coral sphere", Shared.Sphere, coral, new(-1.75f, 1.36f, 0.35f), new(0.69f));
        var cube = Add("Moving ochre cube", Shared.Cube, ochre, new(1.5f, 1.06f, 0.1f), new(0.57f));
        Scene.Emitters.Add(new ParticleEmitter(100, seed: 29)
        {
            Position = new(-0.9f, 1.1f, -1.75f),
            Gravity = new(0, -0.2f, 0),
            Rate = 12, SpeedMin = 0.2f, SpeedMax = 0.5f,
            StartSize = 0.046f, EndSize = 0.16f, StartColor = new(0.7f, 0.89f, 1, 0.42f),
        });

        _runtime = Own(new SceneRuntime(App, Scene));
        _controls = _runtime.App.AddBehaviour<MirrorDemoBehaviour>(wall);
        _controls.Configure(floor, funhouse, orb, cube);
    }

    public override void KeyDown(Key key)
    {
        if (key == Key.F) Scene.Rendering.Fog.Enabled = !Scene.Rendering.Fog.Enabled;
        _controls.HandleKey(key);
    }

    protected override void OnUnload() => Scene.Rendering.Fog.Enabled = false;

    public override void Update(float deltaSeconds)
    {
        _runtime.Update(Time);
        DrawHint("1 / 2 / 3  Risoluzione 25 / 50 / 100%     M  Specchi     C  Camera automatica     F  Nebbia");
    }

    private Texture CreateWaveNormalMap()
    {
        const int size = 128;
        var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var u = MathF.Tau * x / size;
            var v = MathF.Tau * y / size;
            var normal = Vector3.Normalize(new Vector3(0.45f * MathF.Sin(2 * v + u),
                0.25f * MathF.Cos(2 * u - v), 1));
            var i = (y * size + x) * 4;
            pixels[i] = (byte)((normal.X * 0.5f + 0.5f) * 255);
            pixels[i + 1] = (byte)((normal.Y * 0.5f + 0.5f) * 255);
            pixels[i + 2] = (byte)((normal.Z * 0.5f + 0.5f) * 255);
            pixels[i + 3] = 255;
        }
        return new Texture(Device, size, size, pixels, srgb: false);
    }
}

public sealed class MirrorDemoBehaviour : Behaviour
{
    private Node[] _mirrors = [];
    private Node? _orb, _cube;
    private float _seconds;
    internal bool AnimateCamera { get; private set; } = true;

    public override void Start()
    {
        Node.Mirror = new MirrorPlane();
        _mirrors = [Node];
    }

    internal void Configure(Node floor, Node funhouse, Node orb, Node cube)
    {
        floor.Mirror = new MirrorPlane
        {
            Roughness = 0.48f, Tint = new(0.79f, 0.88f, 0.91f), UpdateInterval = 2,
        };
        funhouse.Mirror = new MirrorPlane
        {
            Distortion = 0.13f, Tint = new(0.91f, 0.97f, 1), FallbackColor = new(0.06f, 0.09f, 0.12f),
        };
        _mirrors = [Node, floor, funhouse];
        (_orb, _cube) = (orb, cube);
        Scene.MirrorBudget = 3;
    }

    internal void HandleKey(Key key)
    {
        if (key == Key.C) AnimateCamera = !AnimateCamera;
        var scale = key switch
        {
            Key.Number1 => 0.25f,
            Key.Number2 => 0.5f,
            Key.Number3 => 1,
            _ => 0,
        };
        foreach (var node in _mirrors)
        {
            if (node.Mirror is not { } mirror) continue;
            if (scale > 0) node.Mirror = mirror with { ResolutionScale = scale };
            if (key == Key.M) node.Mirror = mirror with { Enabled = !mirror.Enabled };
        }
    }

    public override void Update(Time time)
    {
        if (_orb is null || _cube is null) return;
        _seconds += time.Delta;
        _orb.Transform.Position = new(-1.75f + MathF.Sin(_seconds * 1.6f) * 0.57f,
            1.36f + MathF.Sin(_seconds * 2.4f) * 0.24f, 0.35f);
        _cube.Transform.Position = new(1.5f, 1.06f + MathF.Sin(_seconds * 2.2f) * 0.24f, 0.1f);
        _cube.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(_seconds, _seconds * 0.6f, 0.25f);
        if (!AnimateCamera) return;
        Scene.Camera.Position = new(0.35f + MathF.Sin(_seconds * 0.45f) * 0.82f,
            2.45f + MathF.Sin(_seconds * 0.60f) * 0.15f, 6.2f);
        Scene.Camera.LookAt(new(0, 1.48f, -1.2f));
    }

    public override void Stop()
    {
        foreach (var node in _mirrors) node.Mirror = null;
    }
}
