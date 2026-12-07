using System.Numerics;
using Vultured;
using Silk.NET.Input;

internal sealed class DisplacementScene : DemoScene
{
    private SceneRuntime _runtime = null!;
    private DisplacementDemo _demo = null!;

    public override string Name => "displacement";
    public override string Description => "POM, hardware tessellation and flat meshes with procedural masonry";

    protected override void OnLoad()
    {
        PlaceCamera(new(0.24f, 3.15f, 6.05f), new(0, 0.92f, -0.36f));
        Scene.Rendering.ScreenSpace.AmbientOcclusion = true;
        Scene.Rendering.ScreenSpace.Reflections = true;
        Scene.Rendering.PostProcessing.MotionBlur = true;
        _runtime = Own(new SceneRuntime(App, Scene));
        _demo = _runtime.App.AddBehaviour<DisplacementDemo>(Scene.Root);
    }

    public override void Update(float deltaSeconds)
    {
        _runtime.Update(Time);
        for (var i = 0; i < 3; i++)
            DrawWorldLabel(_demo.Label(i), new(DisplacementDemo.BayX(i), 2.45f, -1.6f));
        DrawHint($"1 Compare   2 None   3 POM   4 Tessellation   - / + Height ({_demo.Height:F2} m)");
    }

    public override void KeyDown(Key key)
    {
        switch (key)
        {
            case Key.Number1: _demo.Select(null); break;
            case Key.Number2: _demo.Select(DisplacementMode.None); break;
            case Key.Number3: _demo.Select(DisplacementMode.Parallax); break;
            case Key.Number4: _demo.Select(DisplacementMode.Tessellation); break;
            case Key.Minus: _demo.ChangeHeight(-0.02f); break;
            case Key.Equal: _demo.ChangeHeight(0.02f); break;
        }
    }

    protected override void OnUnload()
    {
        Renderer.ResetScreenSpaceHistory();
    }
}

/// <summary>Creates scene-owned height materials and changes their displacement through App and Scene.</summary>
public sealed class DisplacementDemo : Behaviour
{
    private readonly Material[,] _surfaces = new Material[3, 2];
    private readonly Node[] _markers = new Node[3];
    private static readonly DisplacementMode[] Comparison =
        [DisplacementMode.Parallax, DisplacementMode.Tessellation, DisplacementMode.None];

    public float Height { get; private set; } = 0.115f;
    internal static float BayX(int index) => (index - 1) * 2.8f;

    public override void Start()
    {
        var floorMaps = CreateMasonry(wall: false);
        var wallMaps = CreateMasonry(wall: true);
        var floor = App.Own(Mesh.Create(App.Graphics, Panel(2.62f, 3.35f, 2, 2.5f, wall: false)));
        var wall = App.Own(Mesh.Create(App.Graphics, Panel(2.62f, 2.15f, 2, 1, wall: true)));
        var cube = App.Own(Mesh.Create(App.Graphics, MeshData.Cube()));
        var sphere = App.Own(Mesh.Create(App.Graphics, MeshData.Sphere(0.22f)));
        var white = App.Own(Texture.SolidColor(App.Graphics, Vector4.One));
        var trim = App.CreateMaterial(Vector4.One, white);
        trim.BaseColor = new(0.042f, 0.052f, 0.058f, 1);
        trim.Roughness = 0.75f;
        var marker = App.CreateMaterial(Vector4.One, white);
        marker.BaseColor = new(0.80f, 0.38f, 0.07f, 1);
        marker.Metallic = 0.8f;
        marker.Roughness = 0.24f;

        for (var i = 0; i < 3; i++)
        {
            var x = BayX(i);
            _surfaces[i, 0] = Surface(floorMaps);
            _surfaces[i, 1] = Surface(wallMaps);
            _surfaces[i, 1].AlphaMode = AlphaMode.Mask;
            _surfaces[i, 1].Layers = new MaterialLayers { ClearCoat = 0.18f, ClearCoatRoughness = 0.48f };
            Add($"Cobblestones {i + 1}", floor, _surfaces[i, 0], new(x, 0, 0));
            Add($"Brick wall {i + 1}", wall, _surfaces[i, 1], new(x, 1.075f, -1.65f));
            Add($"Base {i + 1}", cube, trim, new(x, -0.16f, 0), new(2.72f, 0.20f, 3.44f));
            Add($"Wall backing {i + 1}", cube, trim, new(x, 1.08f, -1.77f), new(2.72f, 2.26f, 0.11f));
            _markers[i] = Add($"Shadow caster {i + 1}", sphere, marker, new(x, 0.34f, 0.35f));
        }
        Add("Studio floor", cube, trim, new(0, -0.35f, 0), new(25, 0.12f, 25));
        Scene.Lighting = Lighting.Default with { CloudCoverage = 0 };
        var sun = App.GetLight(Scene.SunNode!)!;
        sun.Color = new Vector3(3.2f, 2.85f, 2.5f);
        sun.Intensity = 1;
        Select(null);
    }

    public override void Update(Time time)
    {
        var seconds = (float)time.Total;
        Scene.SunNode!.PointAlong(Vector3.Normalize(new Vector3(-1.0f + 0.65f * MathF.Sin(seconds * 0.7f), -0.50f, -0.65f)));
        for (var i = 0; i < 3; i++)
            _markers[i].Transform.Position = new(BayX(i) + 0.55f * MathF.Sin(seconds * 1.1f), 0.34f, 0.48f);
    }

    public void Select(DisplacementMode? mode)
    {
        for (var i = 0; i < 3; i++)
        for (var surface = 0; surface < 2; surface++)
            _surfaces[i, surface].Displacement = new DisplacementSettings
            {
                Mode = mode ?? Comparison[i],
                HeightScale = Height,
                MidLevel = 0.55f,
                MaxTessellationFactor = 48,
                ParallaxDepthWrite = true,
            };
    }

    public void ChangeHeight(float delta)
    {
        Height = Math.Clamp(Height + delta, 0.01f, 0.25f);
        foreach (var surface in _surfaces)
            surface.Displacement = surface.Displacement with { HeightScale = Height };
    }

    internal string Label(int index) => _surfaces[index, 0].Displacement.Mode switch
    {
        DisplacementMode.Parallax => "PARALLAX OCCLUSION",
        DisplacementMode.Tessellation => App.SupportsTessellation ? "HARDWARE TESSELLATION" : "TESSELLATION (POM FALLBACK)",
        _ => "NORMAL MAP ONLY",
    };

    private Material Surface((Texture Color, Texture Normal, Texture Height) maps)
    {
        var material = App.CreateMaterial(Vector4.One, maps.Color, maps.Normal, maps.Height);
        material.Roughness = 0.78f;
        material.NormalStrength = 0.6f;
        return material;
    }

    private Node Add(string name, Mesh mesh, Material material, Vector3 position, Vector3? size = null)
    {
        var node = Node.Add(new Node(name, mesh, material));
        node.Transform.Position = position;
        if (size is { } scale) node.Transform.Scale = scale;
        return node;
    }

    private static MeshData Panel(float width, float height, float repeatX, float repeatY, bool wall)
    {
        const int columns = 8, rows = 8;
        var data = new MeshData();
        for (var y = 0; y <= rows; y++)
        for (var x = 0; x <= columns; x++)
        {
            var u = (float)x / columns;
            var v = (float)y / rows;
            var position = wall ? new Vector3((u - 0.5f) * width, (v - 0.5f) * height, 0)
                : new Vector3((u - 0.5f) * width, 0, (0.5f - v) * height);
            data.Vertices.Add(new Vertex(position, wall ? Vector3.UnitZ : Vector3.UnitY, new(u * repeatX, v * repeatY), default));
            if (x == columns || y == rows) continue;
            var a = (uint)(y * (columns + 1) + x);
            var b = a + columns + 1;
            data.Indices.AddRange([a, a + 1, b, a + 1, b + 1, b]);
        }
        data.ComputeTangents();
        return data;
    }

    private (Texture Color, Texture Normal, Texture Height) CreateMasonry(bool wall)
    {
        const int size = 256;
        var color = new byte[size * size * 4];
        var normal = new byte[color.Length];
        var height = new byte[color.Length];
        var columns = wall ? 4 : 5;
        var rows = wall ? 8 : 5;
        var name = wall ? "Brick" : "Cobblestone";
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var uv = (new Vector2(x, y) + new Vector2(0.5f)) / size;
            var (h, brick, grain) = Sample(uv);
            var index = (y * size + x) * 4;
            var tint = wall ? new Vector3(0.67f, 0.32f, 0.22f) : new Vector3(0.46f, 0.49f, 0.50f);
            var stone = tint * (0.76f + brick * 0.32f + grain * 0.13f);
            var mortar = wall ? new Vector3(0.26f, 0.24f, 0.21f) : new Vector3(0.18f, 0.19f, 0.19f);
            var rgb = Vector3.Lerp(mortar, stone, Smooth(0.14f, 0.43f, h));
            Store(color, index, rgb);
            Store(height, index, new Vector3(h));

            var du = Sample(uv + new Vector2(1f / size, 0)).Height - Sample(uv - new Vector2(1f / size, 0)).Height;
            var dv = Sample(uv + new Vector2(0, 1f / size)).Height - Sample(uv - new Vector2(0, 1f / size)).Height;
            var n = Vector3.Normalize(new Vector3(-du * 2, -dv * 2, 1));
            Store(normal, index, n * 0.5f + new Vector3(0.5f));
        }

        return (App.Own(new Texture(App.Graphics, size, size, color, name: name + " color")),
            App.Own(new Texture(App.Graphics, size, size, normal, srgb: false, name: name + " normal")),
            App.Own(new Texture(App.Graphics, size, size, height, srgb: false, name: name + " height")));

        (float Height, float Brick, float Grain) Sample(Vector2 uv)
        {
            var row = (int)MathF.Floor(uv.Y * rows);
            var u = uv.X * columns + (wall ? (row & 1) * 0.5f : 0f);
            var col = (int)MathF.Floor(u);
            var cell = new Vector2(u - col, uv.Y * rows - row) - new Vector2(0.5f);
            var brick = Hash(Wrap(col, columns), Wrap(row, rows));
            var grain = Hash(Wrap((int)MathF.Floor(uv.X * size), size), Wrap((int)MathF.Floor(uv.Y * size), size));
            var shape = wall ? Math.Max(Math.Abs(cell.X), Math.Abs(cell.Y))
                : Vector2.Max(Vector2.Abs(cell) - new Vector2(0.27f), Vector2.Zero).Length() + 0.27f;
            var bevel = Smooth(0.48f, wall ? 0.37f : 0.29f, shape);
            return (0.08f + bevel * (0.63f + brick * 0.21f) + grain * 0.012f, brick, grain);
        }

        static int Wrap(int i, int period) => (i % period + period) % period;
        static float Hash(int x, int y)
        {
            var value = unchecked((uint)(x * 374761393 + y * 668265263 + 71));
            value = (value ^ (value >> 13)) * 1274126177u;
            return ((value ^ (value >> 16)) & 65535) / 65535f;
        }
        static float Smooth(float a, float b, float value)
        {
            var t = Math.Clamp((value - a) / (b - a), 0, 1);
            return t * t * (3 - 2 * t);
        }
        static void Store(byte[] pixels, int i, Vector3 value)
        {
            pixels[i] = (byte)(Math.Clamp(value.X, 0, 1) * 255);
            pixels[i + 1] = (byte)(Math.Clamp(value.Y, 0, 1) * 255);
            pixels[i + 2] = (byte)(Math.Clamp(value.Z, 0, 1) * 255);
            pixels[i + 3] = 255;
        }
    }
}
