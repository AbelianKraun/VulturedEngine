using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Silk.NET.Shaderc;
using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

public sealed class ShaderAssetTests : IDisposable
{
    private const string Glow = """
        #pragma parameter float strength = 0.5 range(0, 2)
        #pragma parameter color tint = (1, 0.5, 0.25)
        #pragma parameter vec2 speed = (0.1, -2)
        #pragma parameter toggle striped = true
        #pragma parameter texture mask
        #pragma bounds 0.25
        void surface(inout SurfaceInput i, inout SurfaceOutput o) {
            o.emissive = parameters.tint.rgb * parameters.strength * texture(mask, i.uv + parameters.speed * shaderTime).r;
            if (parameters.striped) o.alpha = step(0.5, fract(i.uv.y * 8.0));
        }
        """;

    private readonly string _directory = Directory.CreateTempSubdirectory("vultured-shaders-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static T Fake<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));

    private static AppServices Services() =>
        new(null!, null!, null!, null!, null!, null!, null!, null!, null!, _ => { }, null!, null!, null!, null!);

    /// <summary>A material with a shader asset, without a GPU: the "pipelines" are only its declarations.</summary>
    private static CustomMaterial Material(string source, string? path = null)
    {
        var shader = new WatchedShader<CustomMeshPipelines>(path ?? "Glow.shader.glsl", Build, _ => { },
            text => new() { Asset = ShaderAsset.Parse("Glow.shader.glsl", text), CompileWeighted = null! }, path is null ? () => source : null);
        return new(Fake<Texture>(), null, Vector4.One, default, null!, shader, new ShaderParameters(new ShaderLayout([]), editable: true), _ => { });

        static CustomMeshPipelines Build(string text)
        {
            var asset = ShaderAsset.Parse("Glow.shader.glsl", text);
            return asset.Problems.Length > 0 ? throw new VulkanException(string.Join('\n', asset.Problems)) : new() { Asset = asset, CompileWeighted = null! };
        }
    }

    private static List<RenderItem> Items(Scene scene)
    {
        var items = new List<RenderItem>();
        scene.CollectRenderItems(items);
        return items;
    }

    private static int Draws(Scene scene)
    {
        var batches = new List<DrawBatch<RenderItem>>();
        DrawBatching.Build<RenderItem>(CollectionsMarshal.AsSpan(Items(scene)), DrawBatching.SameMeshAndMaterial, batches, 0);
        return batches.Count;
    }

    [Fact]
    public void A_shader_declares_its_parameters_with_defaults_and_ranges()
    {
        var asset = ShaderAsset.Parse("Glow.shader.glsl", Glow);

        Assert.Empty(asset.Problems);
        Assert.Equal((false, 0.25f), (asset.Unlit, asset.BoundsPadding));
        Assert.Equal([
            new("strength", ShaderParameterType.Float) { Default = new(0.5f, 0, 0, 0), Minimum = 0, Maximum = 2 },
            new("tint", ShaderParameterType.Color) { Default = new(1, 0.5f, 0.25f, 1) },
            new("speed", ShaderParameterType.Vector2) { Default = new(0.1f, -2, 0, 0) },
            new("striped", ShaderParameterType.Toggle) { Default = Vector4.UnitX },
            new ShaderParameter("mask", ShaderParameterType.Texture),
        ], asset.Layout.Definitions);
    }

    [Theory]
    [InlineData("#pragma parameter half x", "Unknown parameter type 'half'")]
    [InlineData("#pragma parameter float", "Write a parameter as")]
    [InlineData("#pragma parameter float 2x", "Invalid GLSL parameter name '2x'")]
    [InlineData("#pragma parameter vec3 x = (1, 2)", "The default needs 3 numbers")]
    [InlineData("#pragma parameter float x = big", "'big' is not a number")]
    [InlineData("#pragma parameter toggle x = 1", "true or false")]
    [InlineData("#pragma parameter float x range(1, 0)", "lowest value to its highest")]
    [InlineData("#pragma parameter vec2 x range(0, 1)", "Only a float has a range")]
    [InlineData("#pragma parameter texture x = 1", "no default")]
    [InlineData("#pragma unlti", "Unknown #pragma 'unlti'")]
    [InlineData("#pragma parameter float ok", "Duplicate shader parameter 'ok'")]
    public void A_wrong_declaration_is_reported_with_its_line_and_the_others_stand(string line, string expected)
    {
        var asset = ShaderAsset.Parse("Assets/A.shader.glsl", $"/* #pragma parameter float hidden\n*/\n#pragma parameter float ok\n// #pragma nonsense\n{line}\n");

        Assert.StartsWith("Assets/A.shader.glsl:5: error: ", Assert.Single(asset.Problems));
        Assert.Contains(expected, asset.Problems[0]);
        Assert.Equal("ok", Assert.Single(asset.Layout.Definitions).Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_shader_asset_compiles_for_every_pass(bool unlit)
    {
        var source = (unlit ? "#pragma unlit\n" : "") + Glow + """

            vec3 vertexOffset(VertexInput i) { return i.normal * parameters.strength * sin(shaderTime); }
            vec2 vertexUv(VertexInput i, vec2 uv) { return uv * 2.0 + i.position.xy; }
            """;
        var asset = ShaderAsset.Parse("Glow.shader.glsl", source);
        Assert.Equal(unlit, asset.Unlit);
        Compile(CustomShaderTemplate.MeshVertex(source, asset.Layout), ShaderKind.VertexShader);
        Compile(CustomShaderTemplate.MeshVertex(source, asset.Layout, skinned: true), ShaderKind.VertexShader);
        Compile(CustomShaderTemplate.MeshVertex(source, asset.Layout, shadow: true), ShaderKind.VertexShader);
        Compile(CustomShaderTemplate.MeshVertex(source, asset.Layout, shadow: true, opaque: true), ShaderKind.VertexShader);
        Compile(CustomShaderTemplate.MeshFragment(source, asset.Layout, unlit: asset.Unlit), ShaderKind.FragmentShader);
        Compile(CustomShaderTemplate.MeshFragment(source, asset.Layout, prepass: true), ShaderKind.FragmentShader);
        Compile(CustomShaderTemplate.MeshFragment(source, asset.Layout, shadow: true), ShaderKind.FragmentShader);
        Compile(CustomShaderTemplate.MeshFragment(CustomShaderTemplate.ErrorSurface, new([]), unlit: true), ShaderKind.FragmentShader);

        static void Compile(string glsl, ShaderKind kind) => Assert.True(ShaderCache.IsSpirv(ShaderCompiler.CompileSource(glsl, kind, "test")));
    }

    [Fact]
    public void An_instance_follows_its_parent_in_each_parameter_it_has_not_set()
    {
        var parent = Material(Glow);
        var middle = new Material(parent);
        var leaf = new Material(middle);
        Assert.Equal((0.5f, new Vector2(0.1f, -2), true), (leaf.Parameters!.GetFloat("strength"), leaf.Parameters.GetVector2("speed"), leaf.Parameters.GetToggle("striped")));
        Assert.Same(parent.Parameters, leaf.Parameters.Drawn);

        middle.Parameters!.Set("strength", 1.5f);
        leaf.Parameters.Set("striped", false);
        parent.Parameters.SetVector("speed", new Vector2(3, 4));
        Assert.Equal((1.5f, new Vector2(3, 4), false), (leaf.Parameters.GetFloat("strength"), leaf.Parameters.GetVector2("speed"), leaf.Parameters.GetToggle("striped")));
        Assert.Equal((0.5f, true), (parent.Parameters.GetFloat("strength"), parent.Parameters.GetToggle("striped")));
        // The uniform block follows: strength at 0, tint at 16, speed at 32, striped at 40.
        Assert.Equal((1.5f, 3f, 0), (Read<float>(leaf, 0), Read<float>(leaf, 32), Read<int>(leaf, 40)));

        middle.Parameters.Reset("strength");
        leaf.Parameters.ResetAll();
        Assert.Equal((0.5f, 1), (Read<float>(leaf, 0), Read<int>(leaf, 40)));

        static T Read<T>(Material material, int offset) where T : struct => MemoryMarshal.Read<T>(material.Parameters!.Data.AsSpan(offset));
    }

    [Fact]
    public void A_node_sets_a_parameter_for_itself_and_draws_apart()
    {
        var material = Material(Glow);
        var mesh = Fake<Mesh>();
        var scene = new Scene();
        var plain = scene.Root.Add(new Node("Plain", mesh, material));
        var node = scene.Root.Add(new Node("Bright", mesh, material));
        var app = Services();
        Assert.Equal(1, Draws(scene));

        app.SetShaderParameter(node, "strength", 2f);
        app.SetShaderParameter(node, "tint", new Vector4(0, 1, 0, 1));
        Assert.Equal(2, Draws(scene));
        var items = Items(scene);
        Assert.Equal((0.5f, 2f), (items[0].Parameters!.GetFloat("strength"), items[1].Parameters!.GetFloat("strength")));
        Assert.Equal((2f, 0.5f), (app.GetShaderParameter(node, "strength")!.Value.Vector.X, app.GetShaderParameter(plain, "strength")!.Value.Vector.X));
        Assert.Null(app.GetShaderParameter(node, "missing"));
        Assert.Same(items[1].Parameters, Items(scene)[1].Parameters);

        // The material still reaches the node in what it did not set.
        material.Parameters.SetVector("speed", new Vector2(7, 7));
        Assert.Equal(new Vector2(7, 7), Items(scene)[1].Parameters!.GetVector2("speed"));

        app.ResetShaderParameter(node, "strength");
        app.ResetShaderParameter(node, "tint");
        Assert.Null(app.GetMaterialOverrides(node));
        Assert.Equal(1, Draws(scene));
    }

    [Fact]
    public void A_file_that_breaks_draws_the_error_shader_and_recovers_with_its_values()
    {
        var path = Path.Combine(_directory, "Glow.shader.glsl");
        File.WriteAllText(path, Glow);
        var material = Material(Glow, path);
        material.Parameters.Set("strength", 1.25f);

        Edit("#pragma parameter float strength\n#pragma parameter flota other\n", 1);
        Assert.Contains("Glow.shader.glsl:2: error: Unknown parameter type 'flota'", material.ShaderError);
        Assert.Equal(2, material.ShaderVersion);
        material.Parameters.Set("other", 1f); // A warning, not an exception, while the file is edited.

        Edit("#pragma parameter vec4 first = (9, 9, 9, 9)\n#pragma parameter float strength\n#pragma bounds 2", 2);
        Assert.Null(material.ShaderError);
        Assert.Equal((1.25f, 2f), (material.Parameters.GetFloat("strength"), material.VertexBoundsPadding));
        Assert.Equal([9, 9, 9, 9, 1.25f, 0, 0, 0], MemoryMarshal.Cast<byte, float>(material.Parameters.Data).ToArray());

        void Edit(string source, int seconds)
        {
            File.WriteAllText(path, source);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(seconds));
            material.Prepare();
        }
    }

    [Fact]
    public void A_missing_file_reports_itself_instead_of_throwing()
    {
        var material = Material("", Path.Combine(_directory, "nowhere", "Lost.shader.glsl"));
        Assert.Contains("Lost.shader.glsl", material.ShaderError);
        Assert.Empty(material.Parameters.Definitions);
    }

    [Fact]
    public void Values_are_plain_JSON()
    {
        var values = new ShaderValues().With("strength", 2f).With("on", true).With("speed", new Vector2(1, 2)).With("tint", new Vector4(1, 0, 0, 1))
            .With("mask", ShaderValue.FromImage("Noise.png")).With("live", ShaderValue.FromTexture(null));
        var json = JsonSerializer.Serialize(values, Workspace.Json);

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"strength":2,"on":true,"speed":{"x":1,"y":2},"tint":{"x":1,"y":0,"z":0,"w":1},"mask":"Noise.png"}"""), JsonNode.Parse(json)), json);
        Assert.Equal(values.Without("live"), JsonSerializer.Deserialize<ShaderValues>(json, Workspace.Json));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ShaderValues>("""{"a":{"x":1,"y":"2"}}""", Workspace.Json));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ShaderValues>("""{"a":{"x":1}}""", Workspace.Json));
    }

    [Fact]
    public void A_material_file_keeps_its_own_values_and_inherits_the_rest()
    {
        var assets = NewProject();
        assets.WriteMaterial("Base.material.json", new() { Shader = "Glow.shader.glsl", ShaderParameters = Values(("strength", 1), ("mask", ShaderValue.FromImage(null))) }, false);
        assets.WriteMaterial("Child.material.json", new() { Parent = "Base.material.json", ShaderParameters = Values(("striped", false)) }, false);

        var child = assets.ReadMaterial("Child.material.json");
        Assert.Equal("Glow.shader.glsl", child.Shader);
        Assert.Equal(MaterialProperties.ShaderParameters, child.Overridden);
        Assert.Equal(Values(("striped", false)), child.ShaderParameters);
        Assert.Equal(1, child.AllShaderParameters!["strength"].Vector.X);
        var file = JsonNode.Parse(File.ReadAllText(assets.TextureFile("Child.material.json")))!.AsObject();
        Assert.Equal(["parent", "shaderParameters"], file.Select(entry => entry.Key).Order());

        // What an export stores keeps the two apart too.
        var stream = new MemoryStream();
        NativeAssetFile.Write(stream, new MaterialAsset(child));
        stream.Position = 0;
        var packed = ((MaterialAsset)NativeAssetFile.Read(stream)).Surface;
        Assert.Equal((child.ShaderParameters, child.InheritedShaderParameters, child.Shader), (packed.ShaderParameters, packed.InheritedShaderParameters, packed.Shader));

        var reverted = assets.RevertMaterial("Child.material.json", MaterialProperties.ShaderParameters);
        Assert.Null(reverted.ShaderParameters);
        Assert.Equal(MaterialProperties.None, reverted.Overridden);
    }

    [Fact]
    public void A_material_refuses_values_its_shader_does_not_declare()
    {
        var assets = NewProject();
        Assert.Contains("has no parameter 'power'", Write(new() { Shader = "Glow.shader.glsl", ShaderParameters = Values(("power", 1)) }).Message);
        Assert.Contains("is a Color, not a Float", Write(new() { Shader = "Glow.shader.glsl", ShaderParameters = Values(("tint", 1)) }).Message);
        Assert.Contains(".shader.glsl", Write(new() { Shader = "Glow.glsl" }).Message);

        ArgumentException Write(SurfaceSettings settings) => Assert.Throws<ArgumentException>(() => assets.WriteMaterial("Bad.material.json", settings, false));
    }

    [Fact]
    public void A_material_can_be_saved_after_its_shader_renames_a_parameter()
    {
        var assets = NewProject();
        const string key = "Glass.material.json";
        assets.WriteMaterial(key, new() { Shader = "Glow.shader.glsl", ShaderParameters = Values(("strength", 1), ("striped", false)) }, false);
        var file = assets.TextureFile("Glow.shader.glsl");
        var source = File.ReadAllText(file);
        File.WriteAllText(file, source.Replace("strength", "power"));

        var saved = assets.ReadMaterial(key);
        assets.WriteMaterial(key, saved with { Roughness = 0.2f, ShaderParameters = saved.ShaderParameters!.With("power", 2) }, true);
        Assert.Equal((0.2f, 2), (assets.ReadMaterial(key).Roughness, assets.ReadMaterial(key).ShaderParameters!["power"].Vector.X));
        // A new value for the name that is gone is still a mistake.
        Assert.Contains("'strength'", Assert.Throws<ArgumentException>(() => assets.WriteMaterial(key, saved with { ShaderParameters = Values(("strength", 3)) }, true)).Message);

        File.WriteAllText(file, source);
        Assert.Equal(1, assets.ReadMaterial(key).ShaderParameters!["strength"].Vector.X);
    }

    [Fact]
    public void An_unchanged_shader_compiles_once()
    {
        var source = $"#version 450\nvoid main() {{ gl_Position = vec4({Random.Shared.Next(1, 1 << 20)}); }}";
        var previous = ShaderCache.Directory;
        ShaderCache.Directory = Path.Combine(_directory, "cache");
        try
        {
            var first = ShaderCompiler.CompileSource(source, ShaderKind.VertexShader, "cached");
            var file = Assert.Single(Directory.GetFiles(ShaderCache.Directory), file => Path.GetFileNameWithoutExtension(file) == ShaderCache.Key(source, ShaderKind.VertexShader));
            Assert.Equal(first, ShaderCompiler.CompileSource(source, ShaderKind.VertexShader, "again"));
            Assert.NotEqual(ShaderCache.Key(source, ShaderKind.VertexShader), ShaderCache.Key(source + " ", ShaderKind.VertexShader));

            File.WriteAllText(file, "cut off");
            Assert.Equal(first, ShaderCompiler.CompileSource(source, ShaderKind.VertexShader, "damaged"));
        }
        finally { ShaderCache.Directory = previous; }
    }

    [Fact]
    public async Task A_shader_compiles_while_the_folder_of_the_cache_changes()
    {
        var previous = ShaderCache.Directory;
        var (folder, key) = (Path.Combine(_directory, "moving"), new string('a', 64));
        byte[] spirv = [3, 2, 35, 7, .. new byte[16]];
        using var stop = new CancellationTokenSource();
        // A project opens and closes on one thread while another one compiles.
        using var started = new ManualResetEventSlim();
        var project = Task.Run(() =>
        {
            for (var open = true; !stop.IsCancellationRequested; open = !open)
            {
                ShaderCache.Directory = open ? folder : null;
                started.Set();
            }
        });
        try
        {
            started.Wait();
            for (var index = 0; index < 2000; index++)
            {
                ShaderCache.Store(key, spirv);
                Assert.True(ShaderCache.Find(key) is null or { Length: 20 });
            }
        }
        finally
        {
            await stop.CancelAsync();
            await project;
            ShaderCache.Directory = previous;
        }
    }

    private static ShaderValues Values(params ReadOnlySpan<(string Name, ShaderValue Value)> values)
    {
        var all = new ShaderValues();
        foreach (var (name, value) in values) all = all.With(name, value);
        return all;
    }

    private ProjectAssets NewProject()
    {
        File.WriteAllText(Path.Combine(_directory, "Glow.shader.glsl"), Glow);
        return new ProjectAssets(_directory);
    }
}
