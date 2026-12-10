using System.Numerics;
using Vultured;
using Silk.NET.Input;

/// <summary>The custom-shader station: a dissolving crystal, a Fresnel hologram, toon water and a CRT post filter in GLSL.</summary>
internal sealed partial class MaterialsScene
{
    private CustomMaterial _dissolve = null!;
    private CustomPostPass _crt = null!;
    private bool _animateDissolve = true;

    private void AddShaders()
    {
        var shaders = ShaderDirectory();
        string Shader(string file) => Path.Combine(shaders, file);
        Vector3 At(float x, float y, float z = 0) => ShadersOrigin + new Vector3(x, y, z);

        var display = Paint(new(0.13f, 0.18f, 0.24f, 1), metallic: 0.28f, roughness: 0.33f);
        var trim = Paint(new(0.045f, 0.085f, 0.13f, 1), metallic: 0.35f, roughness: 0.3f);
        foreach (var x in new[] { -2.35f, 0, 2.35f })
        {
            Add("Display base", Shared.Cube, trim, At(x, 0.10f), new(2.07f, 0.20f, 2.22f));
            Add("Display top", Shared.Cube, display, At(x, 0.24f), new(1.93f, 0.10f, 2.08f));
        }

        _dissolve = Own(Renderer.CreateCustomMaterial(Shader("dissolve.glsl"),
            [new("threshold", ShaderParameterType.Float), new("rimColor", ShaderParameterType.Color), new("noiseMap", ShaderParameterType.Texture)],
            baseColor: new(0.28f, 0.075f, 0.021f, 1)));
        _dissolve.AlphaMode = AlphaMode.Mask;
        _dissolve.Metallic = 0.45f;
        _dissolve.Roughness = 0.32f;
        _dissolve.Parameters.SetColor("rimColor", new(3.8f, 0.55f, 0.04f, 1));
        var crystal = Add("Dissolve", Shared.Cube, _dissolve, At(-2.35f, 1.14f), new(1.23f));
        crystal.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(0.54f, 0.27f, 0.25f);

        var hologram = Own(Renderer.CreateCustomMaterial(Shader("hologram.glsl"),
            [new("tint", ShaderParameterType.Color), new("amplitude", ShaderParameterType.Float)]));
        hologram.AlphaMode = AlphaMode.Blend;
        hologram.VertexBoundsPadding = 0.14f;
        hologram.Parameters.SetColor("tint", new(0.03f, 0.75f, 1.4f, 1));
        hologram.Parameters.SetFloat("amplitude", 0.065f);
        Add("Hologram", Shared.Sphere, hologram, At(0, 1.23f), new(1.65f));
        Add("Hologram emitter", Shared.Cube, trim, At(0, 0.34f), new(1.0f, 0.12f, 1.0f));

        var water = Own(Renderer.CreateCustomMaterial(Shader("toon-water.glsl"),
            [new("flow", ShaderParameterType.Vector2), new("deep", ShaderParameterType.Color), new("foam", ShaderParameterType.Color)]));
        water.Parameters.SetVector("flow", new Vector2(0.15f, -0.09f));
        water.Parameters.SetColor("deep", new(0.018f, 0.37f, 0.51f, 1));
        water.Parameters.SetColor("foam", new(0.42f, 0.96f, 0.84f, 1));
        Add("Water tank", Shared.Cube, trim, At(2.35f, 0.42f), new(1.77f, 0.33f, 1.88f));
        Add("Toon water", Shared.Cube, water, At(2.35f, 0.72f), new(1.65f, 0.31f, 1.78f));

        var graph = Add("Surface graph", Shared.Cube, display, At(0, 0.9f, -1.6f), new(1.3f));
        Own(new SceneRuntime(App, Scene)).App.AddBehaviour<GraphStation>(graph);

        // The CRT filter covers the whole frame, so it starts off and C turns it on.
        _crt = Own(Renderer.CreateCustomPostPass(Shader("crt.glsl"), [new("strength", ShaderParameterType.Float)]));
        _crt.Stage = Options.CustomPostHdr ? CustomPostStage.BeforeToneMapping : CustomPostStage.AfterToneMapping;
        _crt.Parameters.SetFloat("strength", 0.21f);
        _crt.Enabled = false;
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

    private void UpdateShaders()
    {
        if (_animateDissolve) _dissolve.Parameters.SetFloat("threshold", 0.41f + 0.12f * MathF.Sin((float)Time.Total * 1.2f));
        DrawWorldLabel("DISSOLVE", ShadersOrigin + new Vector3(-2.35f, 0.28f, 1.16f));
        DrawWorldLabel("FRESNEL HOLOGRAM", ShadersOrigin + new Vector3(0, 0.28f, 1.16f));
        DrawWorldLabel("TOON WATER", ShadersOrigin + new Vector3(2.35f, 0.28f, 1.16f));
    }

    private void ShaderKeyDown(Key key)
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
