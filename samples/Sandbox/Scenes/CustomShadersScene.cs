using System.Numerics;
using Vultured;
using Silk.NET.Input;

internal sealed class CustomShadersScene : DemoScene
{
    private CustomMaterial _dissolve = null!;
    private CustomPostPass _crt = null!;
    private bool _animateDissolve = true;

    public override string Name => "custom-shaders";
    public override string Description => "Dissolvenza, ologramma, acqua toon e filtro CRT in GLSL con ricarica a caldo.";

    protected override void OnLoad()
    {
        var shaders = ShaderDirectory();
        string Shader(string file) => Path.Combine(shaders, file);

        PlaceCamera(new(0, 2.85f, 6.7f), new(0, 0.95f, 0));
        Scene.Lighting = Lighting.Default with { CloudCoverage = 0 };
        SetSun(direction: new Vector3(-0.65f, -0.8f, -0.4f));
        Scene.Rendering.ScreenSpace.AmbientOcclusion = true;
        Scene.Rendering.ScreenSpace.Reflections = true;
        var display = Paint(new(0.13f, 0.18f, 0.24f, 1), metallic: 0.28f, roughness: 0.33f);
        var trim = Paint(new(0.045f, 0.085f, 0.13f, 1), metallic: 0.35f, roughness: 0.3f);
        AddGround(new(0.23f, 0.29f, 0.37f, 1), checkered: false);
        foreach (var x in new[] { -2.35f, 0, 2.35f })
        {
            Add("Display base", Shared.Cube, trim, new(x, 0.10f, 0), new(2.07f, 0.20f, 2.22f));
            Add("Display top", Shared.Cube, display, new(x, 0.24f, 0), new(1.93f, 0.10f, 2.08f));
        }

        _dissolve = Own(Renderer.CreateCustomMaterial(Shader("dissolve.glsl"),
            [new("threshold", ShaderParameterType.Float), new("rimColor", ShaderParameterType.Color), new("noiseMap", ShaderParameterType.Texture)],
            baseColor: new(0.28f, 0.075f, 0.021f, 1)));
        _dissolve.AlphaMode = AlphaMode.Mask;
        _dissolve.Metallic = 0.45f;
        _dissolve.Roughness = 0.32f;
        _dissolve.Parameters.SetColor("rimColor", new(3.8f, 0.55f, 0.04f, 1));
        var crystal = Add("Dissolve", Shared.Cube, _dissolve, new(-2.35f, 1.14f, 0), new(1.23f));
        crystal.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(0.54f, 0.27f, 0.25f);

        var hologram = Own(Renderer.CreateCustomMaterial(Shader("hologram.glsl"),
            [new("tint", ShaderParameterType.Color), new("amplitude", ShaderParameterType.Float)]));
        hologram.AlphaMode = AlphaMode.Blend;
        hologram.VertexBoundsPadding = 0.14f;
        hologram.Parameters.SetColor("tint", new(0.03f, 0.75f, 1.4f, 1));
        hologram.Parameters.SetFloat("amplitude", 0.065f);
        Add("Hologram", Shared.Sphere, hologram, new(0, 1.23f, 0), new(1.65f));
        Add("Hologram emitter", Shared.Cube, trim, new(0, 0.34f, 0), new(1.0f, 0.12f, 1.0f));

        var water = Own(Renderer.CreateCustomMaterial(Shader("toon-water.glsl"),
            [new("flow", ShaderParameterType.Vector2), new("deep", ShaderParameterType.Color), new("foam", ShaderParameterType.Color)]));
        water.Parameters.SetVector("flow", new Vector2(0.15f, -0.09f));
        water.Parameters.SetColor("deep", new(0.018f, 0.37f, 0.51f, 1));
        water.Parameters.SetColor("foam", new(0.42f, 0.96f, 0.84f, 1));
        Add("Water tank", Shared.Cube, trim, new(2.35f, 0.42f, 0), new(1.77f, 0.33f, 1.88f));
        Add("Toon water", Shared.Cube, water, new(2.35f, 0.72f, 0), new(1.65f, 0.31f, 1.78f));

        _crt = Own(Renderer.CreateCustomPostPass(Shader("crt.glsl"), [new("strength", ShaderParameterType.Float)]));
        _crt.Stage = Options.CustomPostHdr ? CustomPostStage.BeforeToneMapping : CustomPostStage.AfterToneMapping;
        _crt.Parameters.SetFloat("strength", 0.21f);
        _dissolve.Parameters.SetTexture("noiseMap", Own(CreateNoise(Device)));
        Scene.Rendering.CustomPostProcessing.Add(_crt);
    }

    private string ShaderDirectory()
    {
        if (Options.CustomShaderDirectory is { } directory) return directory;
        var source = Path.Combine(Environment.CurrentDirectory, "samples", "Sandbox", "Assets", "Shaders");
        return File.Exists(Path.Combine(source, "dissolve.glsl")) ? source
            : Path.Combine(AppContext.BaseDirectory, "Assets", "Shaders");
    }

    public override void Update(float deltaSeconds)
    {
        if (_animateDissolve) _dissolve.Parameters.SetFloat("threshold", 0.41f + 0.12f * MathF.Sin((float)Time.Total * 1.2f));
        DrawWorldLabel("DISSOLVE", new(-2.35f, 0.28f, 1.16f));
        DrawWorldLabel("FRESNEL HOLOGRAM", new(0, 0.28f, 1.16f));
        DrawWorldLabel("TOON WATER", new(2.35f, 0.28f, 1.16f));
        DrawHint($"C  CRT {(_crt.Enabled ? "ON" : "OFF")}    H  {(_crt.Stage == CustomPostStage.BeforeToneMapping ? "HDR" : "LDR")}    P  Dissolve {(_animateDissolve ? "ON" : "PAUSED")}");
    }

    public override void KeyDown(Key key)
    {
        if (key == Key.C) _crt.Enabled = !_crt.Enabled;
        if (key == Key.H) _crt.Stage = _crt.Stage == CustomPostStage.AfterToneMapping
            ? CustomPostStage.BeforeToneMapping : CustomPostStage.AfterToneMapping;
        if (key == Key.P) _animateDissolve = !_animateDissolve;
    }

    private static Texture CreateNoise(GraphicsDevice device)
    {
        const int size = 128, cells = 16, step = size / cells;
        var random = new Random(734);
        var grid = new float[cells * cells];
        for (var i = 0; i < grid.Length; i++) grid[i] = random.NextSingle();
        float At(int x, int y) => grid[y % cells * cells + x % cells];
        static float Smooth(float t) => t * t * (3 - 2 * t);
        var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var u = Smooth((x % step) / (float)step);
            var v = Smooth((y % step) / (float)step);
            var left = x / step;
            var top = y / step;
            var value = float.Lerp(float.Lerp(At(left, top), At(left + 1, top), u),
                float.Lerp(At(left, top + 1), At(left + 1, top + 1), u), v);
            var index = (y * size + x) * 4;
            pixels[index] = pixels[index + 1] = pixels[index + 2] = (byte)(value * 255);
            pixels[index + 3] = 255;
        }
        return new Texture(device, size, size, pixels, srgb: false, name: "Dissolve noise");
    }
}
