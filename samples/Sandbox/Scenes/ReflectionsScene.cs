using System.Numerics;
using Vultured;
using Silk.NET.Input;

/// <summary>
/// Reflections and global illumination in four stations under one sun: a ray-traced room (RT shadows, RT reflections
/// and DDGI probes) on the left, PBR materials on a glossy floor with GTAO and SSR in the middle, and a bathroom with
/// three planar mirrors (wall, satin floor, warped glass) on the right. X enters the Reflection probe gallery. V moves the camera between the overview and
/// each station.
/// </summary>
internal sealed partial class ReflectionsScene : DemoScene
{
    private static readonly Vector3 RoomOrigin = new(-10.5f, 0, 0);
    private static readonly Vector3 MaterialsOrigin = new(0, 0, 0.5f);
    private static readonly Vector3 BathroomOrigin = new(11f, 0, 0);

    private static readonly (string Name, Vector3 Position, Vector3 Target)[] Views =
    [
        ("Overview", new(0, 8.5f, 17.5f), new(0, 1, -1.5f)),
        ("Ray-traced room", RoomOrigin + new Vector3(-0.18f, 1.75f, 4.4f), RoomOrigin + new Vector3(0, 1.62f, -1.8f)),
        ("Screen space", MaterialsOrigin + new Vector3(4.6f, 2.7f, 5.2f), MaterialsOrigin + new Vector3(0, 0.3f, 0.8f)),
        ("Mirrors", BathroomOrigin + new Vector3(0.35f, 2.45f, 6.2f), BathroomOrigin + new Vector3(0, 1.48f, -1.2f)),
    ];

    private Node _sphere = null!;
    private Node _cube = null!;
    private Mesh _deformingMesh = null!;
    private Vertex[] _rest = [];
    private Vertex[] _deformed = [];
    private SceneRuntime _runtime = null!;
    private MirrorDemoBehaviour _mirrors = null!;
    private int _view;

    public override string Name => "reflections";
    public override string Description =>
        "Reflections: a ray-traced room with DDGI, PBR materials with GTAO and SSR, a bathroom with three planar mirrors, and two rooms with box-projected reflection probes.";
    public override bool FreeCamera => Options.Frames is null && !_mirrors.AnimateCamera;

    protected override void OnLoad()
    {
        Scene.Rendering.RayTracing.Shadows = true;
        Scene.Rendering.RayTracing.DiffuseGlobalIllumination = true;
        Scene.Rendering.RayTracing.Reflections = true;
        Scene.Rendering.RayTracing.Probes = new ProbeGrid(RoomOrigin + new Vector3(-2.7f, 0.42f, -4.1f), 0.9f, 7, 4, 7);
        Scene.Rendering.ScreenSpace.AmbientOcclusion = true;
        Scene.Rendering.ScreenSpace.Reflections = true;
        // The sun comes from the left, through the room's window and over the bathroom's left wall.
        SetSun(Vector3.Normalize(new(0.65f, -0.75f, -0.55f)), new(3.4f, 3.1f, 2.65f));
        Scene.Lighting = new Lighting(new(0.13f, 0.19f, 0.32f), new(0.19f, 0.20f, 0.23f), new(0.04f))
        {
            CloudCoverage = 0.15f,
            ShadowDistance = 45,
        };
        Add("Ground", Shared.Ground, Paint(new(0.45f, 0.47f, 0.45f, 1), roughness: 0.95f, albedo: Shared.White),
            new(0, -0.06f, 0), new(2.6f, 1, 2.6f));

        BuildRoom(RoomOrigin);
        BuildMaterials(MaterialsOrigin);
        BuildBathroom(BathroomOrigin);
        AddProbeGallery();
        SetView(0);
    }

    /// <summary>A room with a red and a green wall, a window, a glossy floor, a moving sphere and a deforming cube.</summary>
    private void BuildRoom(Vector3 o)
    {
        Scene.CreatePointLight("Point light", o + new Vector3(-0.7f, 3.0f, -1.6f), new() { Color = new(18f, 14f, 10f), Range = 8, CastShadows = true });

        var plaster = Paint(new(0.70f, 0.68f, 0.62f, 1), roughness: 0.86f);
        var red = Paint(new(0.68f, 0.055f, 0.045f, 1), roughness: 0.9f);
        var green = Paint(new(0.07f, 0.51f, 0.19f, 1), roughness: 0.9f);
        var floor = Paint(new(0.39f, 0.42f, 0.47f, 1), metallic: 0.51f, roughness: 0.12f);
        Add("Glossy floor", Shared.Cube, floor, o + new Vector3(0, -0.1f, -1.5f), new(6.2f, 0.2f, 6.2f));
        Add("Ceiling", Shared.Cube, plaster, o + new Vector3(0, 3.7f, -1.5f), new(6.2f, 0.2f, 6.2f));
        Add("Back wall", Shared.Cube, plaster, o + new Vector3(0, 1.8f, -4.5f), new(6.2f, 3.6f, 0.2f));
        Add("Red wall", Shared.Cube, red, o + new Vector3(3, 1.8f, -1.5f), new(0.2f, 3.6f, 6.2f));

        // Four pieces leave a real opening across y=[1.6, 3.15], z=[-2.7, -0.3], facing the sun.
        Add("Window sill wall", Shared.Cube, green, o + new Vector3(-3, 0.8f, -1.5f), new(0.2f, 1.6f, 6.2f));
        Add("Window lintel", Shared.Cube, green, o + new Vector3(-3, 3.375f, -1.5f), new(0.2f, 0.45f, 6.2f));
        Add("Window rear jamb", Shared.Cube, green, o + new Vector3(-3, 2.375f, -3.65f), new(0.2f, 1.55f, 1.9f));
        Add("Window front jamb", Shared.Cube, green, o + new Vector3(-3, 2.375f, 0.65f), new(0.2f, 1.55f, 1.9f));
        Add("Window mullion", Shared.Cube, plaster, o + new Vector3(-3, 2.375f, -1.5f), new(0.12f, 1.55f, 0.065f));

        Add("Plinth", Shared.Cube, plaster, o + new Vector3(-0.9f, 0.65f, -2.6f), new(1.0f, 1.3f, 1.0f));
        _sphere = Add("Moving sphere", Shared.Sphere, Paint(new(0.82f, 0.62f, 0.26f, 1), 0.9f, 0.19f),
            o + new Vector3(1.0f, 0.66f, -1.6f), new(1.3f));
        var mesh = MeshData.Cube();
        _rest = mesh.Vertices.ToArray();
        _deformed = new Vertex[_rest.Length];
        _deformingMesh = Own(Mesh.CreateEditable(Device, mesh, MeshUsage.Dynamic));
        _cube = Add("Rotating and deforming cube", _deformingMesh, Paint(new(0.14f, 0.32f, 0.62f, 1), 0.2f, 0.25f),
            o + new Vector3(-0.9f, 1.66f, -2.6f), new(0.66f));
    }

    /// <summary>
    /// PBR materials on a glossy checker floor, for GTAO and SSR: a metallic-roughness row of spheres, a normal-mapped
    /// cube, two glass panes, a squashed sphere, the round primitives and the glTF pyramid.
    /// </summary>
    private void BuildMaterials(Vector3 o)
    {
        Add("Glossy floor", Shared.Ground, Paint(new(0.38f, 0.43f, 0.52f, 1), metallic: 0.65f, roughness: 0.12f, albedo: Shared.Checker),
            o, new(0.4f, 1, 0.4f));

        // A row of spheres going from matte to mirror-like, plastic in front and metal behind.
        for (var i = 0; i < 5; i++)
        foreach (var metallic in (ReadOnlySpan<float>)[0f, 1f])
            Add($"Ball {i} m{metallic}", Shared.Sphere,
                Paint(new Vector4(0.95f, 0.7f, 0.3f, 1), metallic, 1f - i / 4f * 0.9f),
                o + new Vector3(-2f + i, 0.35f, 2.6f - metallic * 0.9f), new Vector3(0.7f));

        var bumpy = Own(Renderer.CreateMaterial(Shared.Checker, normalMap: Shared.Bumps));
        bumpy.Roughness = 0.35f;
        Add("Normal-mapped cube", Shared.Cube, bumpy, o + new Vector3(0, 0.5f, 0));

        // Two overlapping glass panes: they must blend in back-to-front order from any side.
        foreach (var (z, tint) in (ReadOnlySpan<(float, Vector4)>)
                 [(1.2f, new Vector4(0.2f, 0.8f, 0.4f, 0.45f)), (1.7f, new Vector4(0.9f, 0.3f, 0.8f, 0.45f))])
        {
            var glass = Paint(tint, roughness: 0.1f);
            glass.AlphaMode = AlphaMode.Blend;
            Add("Glass", Shared.Cube, glass, o + new Vector3(2.6f, 0.6f, z), new Vector3(1.2f, 1.2f, 0.05f));
        }

        // Squashed in Y and stretched in X: its shading stays smooth only with the inverse-transpose normal matrix.
        Add("Stretched sphere", Shared.Sphere, Paint(new Vector4(0.3f, 0.6f, 0.95f, 1), roughness: 0.3f),
            o + new Vector3(0.5f, 0.3f, 1.15f), new Vector3(1.2f, 0.3f, 0.45f));

        var primitives = new (string Name, MeshData Data, float Height, Vector4 Color, float Metallic, float Roughness, float X)[]
        {
            ("Cylinder", MeshData.Cylinder(), 1f, new Vector4(0.2f, 0.7f, 0.9f, 1), 0f, 0.4f, -1.5f),
            ("Cone", MeshData.Cone(), 1f, new Vector4(0.3f, 0.85f, 0.3f, 1), 0f, 0.6f, 0f),
            ("Capsule", MeshData.Capsule(radius: 0.3f, height: 1.2f), 1.2f, new Vector4(0.9f, 0.8f, 0.2f, 1), 1f, 0.3f, 1.5f),
        };
        foreach (var (name, data, height, color, metallic, roughness, x) in primitives)
            Add(name, Own(Mesh.Create(Device, data)), Paint(color, metallic, roughness), o + new Vector3(x, height / 2, -1.8f));

        // The pyramid comes from the asset cache; disposing the manager frees it with the scene.
        var assets = Own(new AssetManager(Device, Renderer));
        var pyramidPath = Path.Combine(AppContext.BaseDirectory, "Assets", "pyramid.gltf");
        var pyramid = Own(assets.AcquireModel(pyramidPath)).Asset;
        pyramid.Root.Transform.Position = o + new Vector3(-2f, 0, 0.6f);
        Scene.Root.Add(pyramid.Root);
        var tip = Scene.Root.Add(new Node("Resolved tip", assets.ResolveMesh(pyramidPath + "#Tip"), assets.ResolveMaterial(pyramidPath + "#Tip")));
        tip.Transform.Position = o + new Vector3(-3.2f, 0.2f, 0.6f);
        tip.Transform.Scale = new Vector3(0.35f);
    }

    /// <summary>A tiled bathroom with a vanity mirror, a satin floor mirror and a warped funhouse mirror.</summary>
    private void BuildBathroom(Vector3 o)
    {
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
            Add(name, Shared.Cube, material, o + position, size);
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
            var node = Add(name, quad, material, o + position, new(width, 1, height));
            node.Transform.Rotation = vertical;
            return node;
        }

        var wall = WallMirror("Vanity mirror", new(-1.65f, 2.23f, -2.45f), 3.15f, 1.57f, glass);
        var funhouse = WallMirror("Funhouse mirror", new(2.40f, 1.97f, -2.45f), 1.84f, 2.10f, warpedGlass);
        Block("Floor mirror frame", frame, new(0.25f, 0.002f, 0.55f), new(2.98f, 0.036f, 2.13f));
        var floor = Add("Satin floor mirror", quad, glass, o + new Vector3(0.25f, 0.023f, 0.55f), new(2.84f, 1, 1.99f));

        Block("Vanity cabinet", cabinet, new(-1.65f, 0.53f, -2.04f), new(3.04f, 0.72f, 0.86f));
        Block("Porcelain countertop", white, new(-1.65f, 0.94f, -1.99f), new(3.19f, 0.13f, 1.04f));
        foreach (var x in new[] { -2.38f, -0.92f })
        {
            Block("Drawer front", cabinet, new(x, 0.59f, -1.585f), new(1.40f, 0.31f, 0.052f));
            Block("Drawer pull", frame, new(x, 0.68f, -1.54f), new(0.39f, 0.037f, 0.044f));
            Add("Basin", Shared.Sphere, white, o + new Vector3(x, 1.04f, -1.91f), new(1.03f, 0.16f, 0.67f));
            Add("Basin inset", Shared.Sphere, cabinet, o + new Vector3(x, 1.11f, -1.91f), new(0.76f, 0.06f, 0.44f));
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
        AddPointLight(o + new Vector3(-1.65f, 3.11f, -1.98f), new(15, 11, 6), range: 7);
        AddPointLight(o + new Vector3(2.4f, 3.11f, -1.98f), new(13, 9, 6), range: 7);

        // The tall shelf sits behind the station's camera and can be seen in the wall mirrors.
        Block("Rear shelf", cabinet, new(-2.20f, 1.20f, 6.7f), new(2.1f, 2.4f, 0.5f));
        Block("Folded coral linen", coral, new(-2.6f, 2.54f, 6.7f), new(0.65f, 0.23f, 0.63f));
        Block("Folded ochre linen", ochre, new(-1.8f, 2.52f, 6.7f), new(0.64f, 0.20f, 0.63f));
        var orb = Add("Moving coral sphere", Shared.Sphere, coral, o + new Vector3(-1.75f, 1.36f, 0.35f), new(0.69f));
        var cube = Add("Moving ochre cube", Shared.Cube, ochre, o + new Vector3(1.5f, 1.06f, 0.1f), new(0.57f));
        Scene.Emitters.Add(new ParticleEmitter(100, seed: 29)
        {
            Position = o + new Vector3(-0.9f, 1.1f, -1.75f),
            Gravity = new(0, -0.2f, 0),
            Rate = 12, SpeedMin = 0.2f, SpeedMax = 0.5f,
            StartSize = 0.046f, EndSize = 0.16f, StartColor = new(0.7f, 0.89f, 1, 0.42f),
        });

        _runtime = Own(new SceneRuntime(App, Scene));
        _mirrors = _runtime.App.AddBehaviour<MirrorDemoBehaviour>(wall);
        _mirrors.Configure(o, floor, funhouse, orb, cube);
    }

    private void SetView(int index)
    {
        _view = index;
        var (_, position, target) = Views[index];
        PlaceCamera(position, target);
        Renderer.ResetScreenSpaceHistory();
    }

    public override void KeyDown(Key key)
    {
        var rayTracing = Scene.Rendering.RayTracing;
        var screenSpace = Scene.Rendering.ScreenSpace;
        switch (key)
        {
            case Key.V when _gallery.IsShown: _gallery.Show(false); break;
            case Key.V: SetView((_view + 1) % Views.Length); break;
            case Key.B: rayTracing.Shadows = !rayTracing.Shadows; break;
            case Key.R: rayTracing.Reflections = !rayTracing.Reflections; break;
            case Key.G: rayTracing.DiffuseGlobalIllumination = !rayTracing.DiffuseGlobalIllumination; break;
            case Key.P: rayTracing.DebugProbes = !rayTracing.DebugProbes; break;
            case Key.O: screenSpace.AmbientOcclusion = !screenSpace.AmbientOcclusion; break;
            case Key.S: screenSpace.Reflections = !screenSpace.Reflections; break;
            case Key.F: Scene.Rendering.Fog.Enabled = !Scene.Rendering.Fog.Enabled; break;
            default: _mirrors.HandleKey(key); break;
        }
    }

    public override void Update(float deltaSeconds)
    {
        var t = (float)Time.Total;
        _sphere.Transform.Position = RoomOrigin + new Vector3(1.1f - 0.52f * MathF.Sin(t * 0.95f), 0.65f + 0.15f * MathF.Sin(t * 2f), -1.7f);
        _cube.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(-t * 0.8f, 0.13f, -0.12f);
        var stretch = new Vector3(1, 1 + 0.19f * MathF.Sin(t * 2.4f), 1);
        for (var i = 0; i < _rest.Length; i++)
        {
            var vertex = _rest[i];
            _deformed[i] = vertex with { Position = vertex.Position * stretch };
        }
        _deformingMesh.SetVertices(_deformed);
        _runtime.Update(Time);

        if (_gallery.IsShown)
        {
            DrawHint("X  Leave    J  Box projection    K  Probes    L  Repaint and capture    N  Realtime");
            DrawHint(_gallery.Status, line: 1);
            return;
        }
        var ray = Scene.Rendering.RayTracing;
        var screenSpace = Scene.Rendering.ScreenSpace;
        string OnOff(bool on) => on ? "ON" : "OFF";
        var gi = Renderer.SupportsRayMaterials && ray.DiffuseGlobalIllumination;
        DrawHint($"V  View: {Views[_view].Name}    B  RT shadows {OnOff(Renderer.SupportsRayQuery && ray.Shadows)}    " +
            $"R  RT reflections {OnOff(Renderer.SupportsRayMaterials && ray.Reflections)}    G  DDGI {OnOff(gi)}    " +
            $"P  Probes {OnOff(ray.DebugProbes && gi)}\nO  GTAO {OnOff(screenSpace.AmbientOcclusion)}    S  SSR {OnOff(screenSpace.Reflections)}    " +
            "1 / 2 / 3  Mirror resolution 25 / 50 / 100%    M  Mirrors    C  Auto camera    F  Fog    X  Probe gallery");
    }

    protected override void OnUnload()
    {
        Scene.Rendering.Fog.Enabled = false;
        Renderer.ResetScreenSpaceHistory();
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
    private Vector3 _origin;
    private float _seconds;
    internal bool AnimateCamera { get; private set; }

    public override void Start()
    {
        Node.Mirror = new MirrorPlane();
        _mirrors = [Node];
    }

    internal void Configure(Vector3 origin, Node floor, Node funhouse, Node orb, Node cube)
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
        (_origin, _orb, _cube) = (origin, orb, cube);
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
        _orb.Transform.Position = _origin + new Vector3(-1.75f + MathF.Sin(_seconds * 1.6f) * 0.57f,
            1.36f + MathF.Sin(_seconds * 2.4f) * 0.24f, 0.35f);
        _cube.Transform.Position = _origin + new Vector3(1.5f, 1.06f + MathF.Sin(_seconds * 2.2f) * 0.24f, 0.1f);
        _cube.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(_seconds, _seconds * 0.6f, 0.25f);
        if (!AnimateCamera) return;
        Scene.MainCamera.Position = _origin + new Vector3(0.35f + MathF.Sin(_seconds * 0.45f) * 0.82f,
            2.45f + MathF.Sin(_seconds * 0.60f) * 0.15f, 6.2f);
        Scene.MainCamera.LookAt(_origin + new Vector3(0, 1.48f, -1.2f));
    }

    public override void Stop()
    {
        foreach (var node in _mirrors) node.Mirror = null;
    }
}
