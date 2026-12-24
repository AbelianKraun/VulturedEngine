using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>Custom shaders of a project on disk: what an export packs, what the editor lists and edits, and the browser's twins.</summary>
public sealed class ShaderCookTests : IDisposable
{
    private const string Rim = "Rim.shader.glsl", Twin = "Rim.shader.wgsl";
    private readonly string _path = Directory.CreateTempSubdirectory("vultured-shader-cook-").FullName;
    private readonly Workspace _project;
    private readonly ProjectAssets _assets;

    public ShaderCookTests()
    {
        _project = new Workspace(_path);
        Directory.CreateDirectory(_project.Assets);
        Directory.CreateDirectory(Path.Combine(_path, "Scenes"));
        _assets = new ProjectAssets(_project.Assets);
        _assets.CreateShader(Rim);
    }

    public void Dispose() => Directory.Delete(_path, recursive: true);

    private void Edit(string file, string old, string text)
    {
        var path = Path.Combine(_project.Assets, file);
        var source = File.ReadAllText(path);
        Assert.Contains(old, source);
        File.WriteAllText(path, source.Replace(old, text));
    }

    private SceneFile[] Content(params ReadOnlySpan<SurfaceSettings> surfaces)
    {
        var scene = SceneEditing.NewScene(demo: false);
        foreach (var surface in surfaces) scene.Root.Add(new Node("Cube") { Components = new() { MeshRenderer = new() { Mesh = "builtin:Cube" }, Surface = surface } });
        return [new("Main", scene, "")];
    }

    private BuildAsset[] Assets(SceneFile[] content) => [.. BuildDependencies.ForScene(content[0].Scene, _assets).Distinct()];

    private (BuildShaders Shaders, Dictionary<string, string> Entries, CookCache Cache) Cook(byte[]? scripts, params ReadOnlySpan<SurfaceSettings> surfaces)
    {
        var content = Content(surfaces);
        var entries = new Dictionary<string, string>();
        var cache = new CookCache(Path.Combine(_path, "Cook"));
        return (ShaderCook.Desktop(Assets(content), content, _assets, scripts, cache, entries, CancellationToken.None), entries, cache);
    }

    [Fact]
    public void An_export_packs_every_stage_the_player_asks_for_and_compiles_an_unchanged_shader_once()
    {
        SurfaceSettings[] surfaces = [new() { Shader = Rim }, new() { Graph = new([new(SurfaceOperator.Checker, Vector3.One, Factor: 8)], Color: 0) }];
        var (shaders, entries, cache) = Cook(null, surfaces);

        Assert.Equal((2, false), (shaders.Count, shaders.Compiler));
        Assert.Equal(shaders.Stages, entries.Count);
        Assert.Equal(entries.Count, cache.Misses);
        // The player looks for a stage by the hash of its text, under the name it has in the project.
        foreach (var (_, kind, glsl) in CustomShaderTemplate.Stages("anything", _assets.ReadShader(Rim)))
            Assert.True(ShaderCache.IsSpirv(File.ReadAllBytes(entries[PackageEntries.ShaderEntry(ShaderCache.Key(glsl, kind))])));

        var again = Cook(null, surfaces);
        Assert.Equal((entries.Count, 0), (again.Entries.Count, again.Cache.Misses));

        Edit(Rim, "parameters.strength);", "parameters.strength * 0.5);");
        Assert.InRange(Cook(null, surfaces).Cache.Misses, 1, entries.Count - 1);
    }

    [Fact]
    public void An_export_stops_at_a_shader_a_scene_uses_and_names_the_line()
    {
        Edit(Rim, "parameters.tint", "parameters.tnt");

        Assert.Equal(0, Cook(null, new SurfaceSettings()).Shaders.Count);
        var error = Assert.Throws<InvalidDataException>(() => Cook(null, new SurfaceSettings { Shader = Rim }));
        Assert.Contains($"Assets/{Rim}:6: error:", error.Message);
    }

    [Fact]
    public void The_compiler_stays_when_a_script_compiles_GLSL_of_its_own() =>
        // This assembly names SurfaceGraph.
        Assert.True(Cook(File.ReadAllBytes(typeof(ShaderCookTests).Assembly.Location)).Shaders.Compiler);

    [Fact]
    public void A_web_export_warns_about_a_missing_twin_and_stops_at_a_wrong_one()
    {
        var content = Content(new SurfaceSettings { Shader = Rim });
        Assert.Empty(ShaderCook.Web(Assets(content), content, _assets));

        Edit(Twin, "fn surface(", "fn surfaces(");
        Assert.Contains("its twin does not", Assert.Throws<InvalidDataException>(() => ShaderCook.Web(Assets(content), content, _assets).ToArray()).Message);

        File.Delete(Path.Combine(_project.Assets, Twin));
        var warning = Assert.Single(ShaderCook.Web(Assets(content), content, _assets));
        Assert.Contains(Twin, warning.Message);
        Assert.Equal("Cube", warning.Node);
    }

    [Fact]
    public void The_project_check_lists_shader_errors_by_line_until_they_are_fixed()
    {
        Assert.DoesNotContain(ProjectScan.Run(_project, []), problem => problem.Source == ProblemSource.Shaders);

        Edit(Rim, "parameters.tint", "parameters.tnt");
        var problems = ProjectScan.Run(_project, []).Where(problem => problem.Source == ProblemSource.Shaders).ToArray();
        Assert.All(problems, problem => Assert.Equal(($"Assets/{Rim}", 6, LogLevel.Error, false), (problem.File, problem.Line, problem.Level, problem.BlocksPlay)));
        Assert.Contains(problems, problem => problem.Message.Contains("tnt"));

        // What the renderer said about the same file goes away with the next check.
        var list = new ProblemList();
        list.Add(new(ProblemOrigin.Play, ProblemSource.Shaders, LogLevel.Error, "old") { File = $"Assets/{Rim}", Line = 6 });
        list.ReplaceScan([]);
        Assert.Empty(list.Items());
    }

    [Fact]
    public void Moving_a_shader_takes_its_twin_along_and_updates_its_users()
    {
        _assets.WriteMaterial("Glass.material.json", new() { Shader = Rim }, false);
        Directory.CreateDirectory(Path.Combine(_project.Assets, "Shaders"));

        _assets.MoveAsset(Rim, "Shaders/Edge.shader.glsl");

        Assert.True(File.Exists(Path.Combine(_project.Assets, "Shaders", "Edge.shader.wgsl")));
        Assert.Equal("Shaders/Edge.shader.glsl", _assets.ReadMaterial("Glass.material.json").Shader);
        Assert.Equal(["Assets/Glass.material.json"], _assets.ReferencesTo("Shaders/Edge.shader.glsl"));
    }

    [Fact]
    public void Editing_a_parameter_of_several_objects_leaves_their_other_overrides()
    {
        _assets.WriteMaterial("Glass.material.json", new() { Shader = Rim }, false);
        Node Cube(ShaderValues values) => new("Cube")
        {
            Components = new() { MeshRenderer = new() { Mesh = "builtin:Cube", Material = MaterialAssets.Prefix + "Glass.material.json", Overrides = new() { ShaderParameters = values } } },
        };
        Node[] cubes = [Cube(new ShaderValues().With("strength", 0.1f)), Cube(new ShaderValues().With("strength", 0.2f).With("tint", Vector4.UnitW))];
        var scene = SceneEditing.NewScene(demo: false);
        foreach (var cube in cubes) scene.Root.Add(cube);
        var card = new ComponentCard([.. cubes.Select(cube => cube.Id)], ComponentEditing.Find("meshRenderer"));
        Assert.Contains("overrides.shaderParameters.strength", card.Mixed(cubes));

        JsonNode Overrides(float strength) => new JsonObject { ["shaderParameters"] = new JsonObject { ["strength"] = strength } };
        Assert.True(card.Edit(cubes, "overrides", Overrides(0.9f), _assets, new EditHistory(scene)));

        Assert.All(cubes, cube => Assert.Equal(0.9f, Set(cube)!["strength"].Vector.X));
        Assert.Equal(Vector4.UnitW, Set(cubes[1])!["tint"].Vector);

        // Null takes one value away.
        ComponentEditing.Find("meshRenderer").Set(cubes[1], new() { ["overrides"] = new JsonObject { ["shaderParameters"] = new JsonObject { ["strength"] = null } } }, _assets);
        Assert.Equal(["tint"], Set(cubes[1])!.Keys);

        static ShaderValues? Set(Node node) => node.Components!.MeshRenderer!.Overrides!.ShaderParameters;
    }

    [Fact]
    public async Task The_tools_refuse_a_parameter_the_shader_of_an_object_does_not_have()
    {
        _assets.WriteMaterial("Glass.material.json", new() { Shader = Rim }, false);
        var scene = SceneEditing.NewScene(demo: false);
        var (cube, bare) = (new Node("Cube") { Components = new() { MeshRenderer = new() { Mesh = "builtin:Cube", Material = MaterialAssets.Prefix + "Glass.material.json" } } },
            new Node("Bare") { Components = new() { MeshRenderer = new() { Mesh = "builtin:Cube" } } });
        scene.Root.Add(cube);
        scene.Root.Add(bare);
        _project.Save("Main", scene, null);

        Assert.Contains("'typo'", (await Refused(cube, "meshRenderer", """{"overrides":{"shaderParameters":{"typo":3}}}""")).Message);
        Assert.Contains("'typo'", (await Refused(bare, "material", $$$"""{"shader":"{{{Rim}}}","shaderParameters":{"typo":3}}""")).Message);
        Assert.Contains("no custom shader", (await Refused(bare, "meshRenderer", """{"overrides":{"shaderParameters":{"strength":1}}}""")).Message);
        await Set(cube, "meshRenderer", """{"overrides":{"shaderParameters":{"strength":0.75}}}""");
        await Set(bare, "material", $$$"""{"shader":"{{{Rim}}}","shaderParameters":{"strength":0.25}}""");
        await Set(cube, "meshRenderer", """{"overrides":{"shaderParameters":{"strength":null}}}""");

        Task<object> Set(Node node, string component, string settings) => new EditorTools(_project).Execute("component_set",
            JsonSerializer.SerializeToElement(new { scene = "Main", nodeId = node.Id, component, settings = JsonNode.Parse(settings) }), CancellationToken.None);
        Task<ArgumentException> Refused(Node node, string component, string settings) => Assert.ThrowsAnyAsync<ArgumentException>(() => Set(node, component, settings));
    }

    [Theory]
    [InlineData("dissolve")]
    [InlineData("hologram")]
    [InlineData("wobble")]
    public void The_Sandbox_shaders_compile_and_their_twins_match(string name)
    {
        var folder = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(folder, "samples", "Sandbox", "Assets"))) folder = Path.GetDirectoryName(folder)!;
        var sandbox = new ProjectAssets(Path.Combine(folder, "samples", "Sandbox", "Assets"));
        var key = $"Shaders/{name}.shader.glsl";

        Assert.Empty(ShaderCook.Check(key, sandbox));
        Assert.Empty(WebShader.Problems(sandbox.ReadShader(key), sandbox.ReadText(ShaderAsset.WebTwin(key))));
    }

    [Fact]
    public void A_twin_keeps_its_own_names_apart_from_the_engine_s()
    {
        var asset = ShaderAsset.Parse("a.shader.glsl", "#pragma parameter texture mask\nvoid surface(inout SurfaceInput i, inout SurfaceOutput o) {}");
        var module = WebShader.Module(asset, "fn luminance(c: vec3f) -> f32 { return c.x; }\nfn surface(i: ptr<function, SurfaceInput>, o: ptr<function, SurfaceOutput>) { (*o).alpha = luminance((*o).albedo); }");

        Assert.Contains("fn user_luminance(", module);
        Assert.Contains("= user_luminance((*o).albedo)", module);
        Assert.Contains("var user_mask: texture_2d<f32>", module);
        Assert.Contains("fn custom_surface(", module);
    }
}
