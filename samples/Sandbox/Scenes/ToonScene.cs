using System.Numerics;
using Vultured;
using Silk.NET.Input;

internal sealed class ToonScene : DemoScene
{
    private readonly List<(Node Node, Material Analytic, Material Textured, bool StartsTextured)> _parts = [];
    private int _ramp;
    private static readonly string[] RampNames = ["3 bande / texture", "2 bande", "5 bande", "texture"];

    public override string Name => "toon";
    public override string Description => "Due esploratori con ombre a gradini, rim light e contorni regolabili.";

    protected override void OnLoad()
    {
        PlaceCamera(new(3.2f, 3.2f, 9.5f), new(0, 1.45f, 0));
        Scene.Camera.FieldOfView = 0.62f;
        Scene.Lighting = Scene.Lighting with
        {
            SunDirection = new(0.85f, -0.85f, -0.45f),
            SunColor = new(4.0f, 3.4f, 2.85f),
            SkyZenith = new(0.09f, 0.26f, 0.50f),
            SkyHorizon = new(0.55f, 0.65f, 0.73f),
            CloudCoverage = 0,
            ShadowDistance = 35,
        };
        Scene.Rendering.Outlines.InvertedHull = true;
        Scene.Rendering.Outlines.ScreenSpace = true;
        Scene.Rendering.Fog.Enabled = true;
        Scene.Rendering.Fog.Density = 0.012f;

        var ramp = Own(new Texture(Device, 5, 1,
        [
             35,  18,  58, 255,   72,  43, 107, 255,  121, 105, 173, 255,
            213, 200, 245, 255,  255, 240, 218, 255,
        ], srgb: false, name: "Toon RGB ramp"));
        AddExplorer("Corallo", new(-1.45f, 0, 0.25f), 0.32f, new(0.83f, 0.16f, 0.065f, 1), ramp, false);
        AddExplorer("Turchese", new(1.45f, 0, -0.35f), 0.2f, new(0.035f, 0.46f, 0.49f, 1), ramp, true);

        AddTerrain();
        Scene.PointLights.Add(new PointLight(new(1, 2.8f, 3), new Vector3(0.50f, 0.77f, 1) * 1.8f, 6));
        var gobo = Own(new Texture(Device, 4, 1, [255, 200, 150, 255, 75, 50, 30, 255,
            255, 200, 150, 255, 75, 50, 30, 255], name: "Toon spot stripes"));
        var spot = new Vector3(-3.2f, 4.1f, 2.2f);
        Scene.SpotLights.Add(new SpotLight(spot, new Vector3(-1.4f, 1, 0) - spot,
            new Vector3(2.4f, 1.9f, 1.5f), Range: 7, Cookie: gobo));
        Scene.RectLights.Add(new RectLight(new(5.9f, 3.7f, 1.1f), Vector3.UnitZ * 0.7f, Vector3.UnitY * 0.6f,
            new(0.65f, 0.80f, 1), Intensity: 3, Range: 8));
    }

    private void AddExplorer(string name, Vector3 position, float yaw, Vector4 paint, Texture ramp, bool textured)
    {
        var explorer = Scene.Root.Add(new Node(name));
        explorer.Transform.Position = position;
        explorer.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
        var shell = Palette(paint, 2.7f, new Vector3(paint.Z, paint.X, paint.Y) * 0.036f);
        var cream = Palette(new(0.88f, 0.76f, 0.51f, 1), 1.6f, new(0.026f, 0.012f, 0.02f));
        var dark = Palette(new(0.025f, 0.046f, 0.076f, 1), 0, default);
        var glass = Palette(new(0.10f, 0.59f, 0.88f, 1), 0, default);
        glass.Analytic.EmissiveColor = glass.Textured.EmissiveColor = new(0.025f, 0.24f, 0.42f);

        Part("Torso", shell, new(0, 1.26f, 0), new(1.24f, 1.22f, 0.85f));
        Part("Pettorale", cream, new(0, 1.28f, 0.39f), new(0.62f, 0.66f, 0.2f));
        Part("Indicatore", glass, new(0, 1.4f, 0.49f), new(0.18f, 0.18f, 0.07f));
        Part("Testa", shell, new(0, 2.14f, 0), new(1.5f, 1.17f, 1.04f));
        Part("Visiera", dark, new(0, 2.16f, 0.435f), new(1.14f, 0.59f, 0.35f));
        Part("Antenna", cream, new(0.25f, 2.78f, -0.08f), new(0.12f, 0.55f, 0.12f));
        Part("Luce antenna", glass, new(0.25f, 3.05f, -0.08f), new(0.22f));
        foreach (var side in new[] { -1, 1 })
        {
            Part("Occhio", glass, new(side * 0.23f, 2.19f, 0.58f), new(0.16f, 0.22f, 0.085f));
            Part("Cuffia", cream, new(side * 0.68f, 2.13f, 0), new(0.31f, 0.52f, 0.61f));
            Part("Braccio", shell, new(side * 0.70f, 1.32f, 0.04f), new(0.36f, 0.74f, 0.4f))
                .Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, side * 0.35f);
            Part("Guanto", cream, new(side * 0.81f, 1.0f, 0.10f), new(0.34f, 0.34f, 0.42f));
            Part("Gamba", dark, new(side * 0.28f, 0.59f, -0.02f), new(0.36f, 0.81f, 0.44f));
            Part("Stivale", shell, new(side * 0.29f, 0.28f, 0.13f), new(0.53f, 0.45f, 0.76f));
        }

        (Material Analytic, Material Textured) Palette(Vector4 color, float width, Vector3 ink)
        {
            Material Create(Texture? texture)
            {
                var material = Own(Renderer.CreateMaterial(Shared.White, color, toonRamp: texture));
                material.ShadingModel = ShadingModel.Toon;
                material.OutlineWidth = width;
                material.OutlineColor = ink;
                material.Roughness = 0.28f;
                material.ToonRimStrength = width > 0 ? 0.23f : 0.04f;
                material.ToonSpecularStrength = 0.12f;
                return material;
            }
            return (Create(null), Create(ramp));
        }

        Node Part(string part, (Material Analytic, Material Textured) palette, Vector3 center, Vector3 scale)
        {
            var node = explorer.Add(new Node(part) { Mesh = Shared.Sphere, Material = textured ? palette.Textured : palette.Analytic });
            node.Transform.Position = center;
            node.Transform.Scale = scale;
            _parts.Add((node, palette.Analytic, palette.Textured, textured));
            return node;
        }
    }

    private void AddTerrain()
    {
        const int size = 65;
        var hills = new float[size * size];
        for (var z = 0; z < size; z++)
        for (var x = 0; x < size; x++)
        {
            var u = (x - 32) / 32f;
            var v = (z - 32) / 32f;
            var ridge = MathF.Max(0, 1f - MathF.Pow((v + 0.66f) / 0.46f, 2));
            hills[z * size + x] = ridge * (0.43f + 0.22f * MathF.Cos(u * 7f + v * 2f));
        }
        var field = Heightfield.FromNormalized(hills, size, 24, 4);
        var terrain = Own(new Terrain(Device, field, layers:
        [
            Layer("Prato", 105, 154, 127),
            Layer("Sentiero", 188, 148, 105),
            Layer("Roccia", 129, 126, 158),
            Layer("Cima", 212, 219, 224),
        ]));
        terrain.AutoPaint([new SplatRule(0), new SplatRule(2, MinSlopeDegrees: 28, SlopeBlend: 6)]);
        for (var x = -10f; x <= 10; x += 0.5f)
            terrain.Paint(1, new(x, 0.5f + 0.08f * x), radius: 1.7f, strength: 0.46f, falloff: 0.6f);
        Renderer.Terrain = terrain;

        static TerrainLayer Layer(string name, byte r, byte g, byte b) => new(name, [r, g, b, 180], 1, 0.2f, 0.9f);
    }

    public override void KeyDown(Key key)
    {
        switch (key)
        {
            case Key.H: Scene.Rendering.Outlines.InvertedHull = !Scene.Rendering.Outlines.InvertedHull; break;
            case Key.E: Scene.Rendering.Outlines.ScreenSpace = !Scene.Rendering.Outlines.ScreenSpace; break;
            case Key.V: Scene.Rendering.Fog.Enabled = !Scene.Rendering.Fog.Enabled; break;
            case Key.R:
                _ramp = (_ramp + 1) % RampNames.Length;
                foreach (var (node, analytic, textured, startsTextured) in _parts)
                {
                    analytic.ToonBands = _ramp switch { 1 => 2, 2 => 5, _ => 3 };
                    node.Material = _ramp == 3 || (_ramp == 0 && startsTextured) ? textured : analytic;
                }
                break;
        }
    }

    public override void Update(float deltaSeconds) => DrawHint(
        $"H  Sagoma {(Scene.Rendering.Outlines.InvertedHull ? "ON" : "OFF")}    E  Bordi {(Scene.Rendering.Outlines.ScreenSpace ? "ON" : "OFF")}    " +
        $"R  Rampa {RampNames[_ramp]}    V  Nebbia {(Scene.Rendering.Fog.Enabled ? "ON" : "OFF")}");
}
