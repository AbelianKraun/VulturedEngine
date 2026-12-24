using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>Levels of detail from the import of a model file to the level a script sees drawn.</summary>
public sealed class MeshLodSceneTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("vultured lods ");
    private readonly Workspace _project;
    private readonly ProjectAssets _assets;

    public MeshLodSceneTests()
    {
        _project = new(Path.Combine(_root.FullName, "Game"));
        _project.Initialize("Game", demo: false);
        _assets = new(_project.Assets);
    }

    public void Dispose() => _root.Delete(recursive: true);

    /// <summary>A wavy sheet of two materials that meet along x = 0.5, each a part of one mesh.</summary>
    private string Sheet(int cells = 40)
    {
        var text = new StringBuilder("mtllib none.mtl\no Sheet\n");
        for (var z = 0; z <= cells; z++)
            for (var x = 0; x <= cells; x++)
            {
                var (u, v) = ((float)x / cells, (float)z / cells);
                text.AppendLine(CultureInfo.InvariantCulture, $"v {u} {0.06f * MathF.Sin(u * 7) * MathF.Cos(v * 6)} {v}");
            }
        foreach (var left in (bool[])[true, false])
        {
            text.AppendLine(left ? "usemtl left" : "usemtl right");
            for (var z = 0; z < cells; z++)
                for (var x = left ? 0 : cells / 2; x < (left ? cells / 2 : cells); x++)
                {
                    var a = z * (cells + 1) + x + 1;
                    var b = a + cells + 1;
                    text.AppendLine(CultureInfo.InvariantCulture, $"f {a} {b} {a + 1}\nf {a + 1} {b} {b + 1}");
                }
        }
        var path = Path.Combine(_root.FullName, "sheet.obj");
        File.WriteAllText(path, text.ToString());
        File.WriteAllText(Path.Combine(_root.FullName, "none.mtl"), "newmtl left\nKd 1 0 0\nnewmtl right\nKd 0 0 1\n");
        return path;
    }

    private static ImportedModel Import(string path, ModelImportSettings? settings) =>
        ((ModelAsset)new ModelImporter().Import(path, new ImportRecipe(Lossless: true, Model: settings))).Model;

    private static byte[] Cook(ImportedModel model)
    {
        using var file = new MemoryStream();
        NativeAssetFile.Write(file, new ModelAsset(model));
        return file.ToArray();
    }

    [Fact]
    public void Parts_of_a_mesh_keep_the_same_edge_where_they_meet()
    {
        var model = Import(Sheet(), new() { Normals = ModelVectors.Calculate, SmoothingAngle = 180, Weld = true, LodLevels = 4, LodMaxDeviation = 0.05f });
        var parts = model.Meshes.SelectMany(mesh => mesh.Primitives).Select(part => part.Data).ToArray();
        Assert.Equal(2, parts.Length);
        var full = Edge(parts[0], parts[0].Indices);
        Assert.Equal(41, full.Count);
        foreach (var part in parts)
        {
            Assert.True(part.Lods.Count >= 2, $"{part.Lods.Count} levels");
            foreach (var lod in part.Lods) Assert.Equal(full, Edge(part, lod.Indices));
        }

        static HashSet<Vector3> Edge(MeshData data, IEnumerable<uint> indices) =>
            [.. indices.Select(index => data.Vertices[(int)index].Position).Where(position => position.X == 0.5f)];
    }

    [Fact]
    public void A_cooked_model_keeps_its_levels_and_one_without_them_is_written_as_before()
    {
        var path = Sheet();
        var model = Import(path, new() { Normals = ModelVectors.Calculate, SmoothingAngle = 180, Weld = true, LodLevels = 2 });
        using var file = new MemoryStream(Cook(model));
        var read = ((ModelAsset)NativeAssetFile.Read(file)).Model;
        var (source, copy) = (model.Meshes[0].Primitives[1].Data, read.Meshes[0].Primitives[1].Data);
        Assert.Equal(2, copy.Lods.Count);
        Assert.Equal(source.Lods.Select(lod => (lod.Error, lod.ScreenSize)), copy.Lods.Select(lod => (lod.Error, lod.ScreenSize)));
        Assert.Equal(source.Lods[1].Indices, copy.Lods[1].Indices);
        Assert.Equal(source.Indices, copy.Indices);

        // A file from before the feature has no word about levels in its header.
        var plain = Import(path, null);
        Assert.All(plain.Meshes.SelectMany(mesh => mesh.Primitives), part => Assert.Empty(part.Data.Lods));
        Assert.DoesNotContain("\"lods\"", Encoding.Latin1.GetString(Cook(plain)), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_new_file_gets_levels_an_old_asset_does_not_and_the_report_counts_them()
    {
        var path = Sheet();
        var report = await Call("asset_model_report", new { source = path, settings = new { normals = "Calculate", smoothingAngle = 180, weld = true } });
        var triangles = report.GetProperty("meshes")[0].GetProperty("lodTriangles");
        Assert.Equal(3, triangles.GetArrayLength());
        Assert.InRange(triangles[0].GetInt32(), 1200, 1700);
        Assert.True(triangles[2].GetInt32() < triangles[1].GetInt32());

        var key = _assets.ImportFile(path, "");
        Assert.Equal(3, _assets.ImportSettings(key).Model!.LodLevels);

        // An asset imported before the feature has no model settings, and changing another setting gives it no levels.
        _assets.SetImportSettings(key, _assets.ImportSettings(key) with { Model = null });
        Assert.All(_assets.Read(key).Meshes[0].Primitives, part => Assert.Empty(part.Data.Lods));
        await Call("asset_model_configure", new { asset = key, settings = new { normals = "Calculate", smoothingAngle = 180, weld = true } });
        Assert.Equal(0, _assets.ImportSettings(key).Model!.LodLevels);
        await Call("asset_model_configure", new { asset = key, settings = new { lodLevels = 1, lodReduction = 0.25 } });
        Assert.InRange(Assert.Single(_assets.Read(key).Meshes[0].Primitives[0].Data.Lods).Triangles, 380, 480);
        await Assert.ThrowsAsync<ArgumentException>(() => Call("asset_model_configure", new { asset = key, settings = new { lodReduction = 2 } }));
    }

    private async Task<JsonElement> Call(string operation, object arguments)
    {
        var json = JsonSerializer.SerializeToElement(arguments, Workspace.Json);
        return JsonSerializer.SerializeToElement(await new EditorTools(_project).Execute(operation, json, CancellationToken.None), Workspace.Json);
    }

    private static readonly QualityTier Tier = new("Test");

    /// <summary>A ball of radius 1 with three levels in front of a camera, in a scene that a script changes.</summary>
    private sealed class Stage : IDisposable
    {
        private readonly ScriptSession _session;
        private readonly Mesh _mesh;

        public Stage(Behaviour? script = null, MeshData? ball = null)
        {
            if (ball is null)
            {
                ball = MeshData.Sphere(1, 64, 32);
                ball.GenerateLods();
            }
            _mesh = new Mesh(null, ball, MeshUsage.Static);
            Node = Scene.Root.Add(new Node("Ball"));
            Node.AddMeshRenderer(_mesh);
            _session = new(Scene, null!, null!, null);
            if (script is not null) _session.Add(Node, script);
        }

        public Scene Scene { get; } = new();
        public Node Node { get; }
        public Camera Camera { get; } = new() { Position = new(0, 0, 200) };
        public MeshRenderer Ball => Node.MeshRenderer!;
        public int Last => _mesh.Lods.Count;

        /// <summary>One frame, with the ball this far from the camera.</summary>
        public int At(float distance, QualityTier? tier = null)
        {
            Camera.Position = new(0, 0, distance);
            Camera.LookAt(default);
            var time = new Time();
            time.Advance(1.0 / 60);
            _session.Update(time);
            SceneLods.Choose([Scene], Camera, [], tier ?? Tier);
            return Ball.Lod;
        }

        public void Dispose()
        {
            _session.Dispose();
            _mesh.Dispose();
        }
    }

    private sealed class Script(Action<Behaviour> update) : Behaviour
    {
        public override void Update(Time time) => update(this);
    }

    [Fact]
    public void The_level_gets_simpler_with_distance_and_the_drawn_range_follows()
    {
        using var stage = new Stage();
        Assert.Equal(0, stage.At(2.5f));
        var levels = Enumerable.Range(1, 60).Select(step => stage.At(step * 5)).ToArray();
        Assert.Equal(levels.Order(), levels);
        Assert.Equal(stage.Last, levels[^1]);
        Assert.Equal(0, stage.At(2.5f));
    }

    [Fact]
    public void A_script_reads_the_levels_and_forces_one()
    {
        int? forced = 1;
        var triangles = 0;
        using var stage = new Stage(new Script(script =>
        {
            var renderer = script.Node.MeshRenderer!;
            renderer.ForcedLod = forced;
            triangles = renderer.Mesh!.Lods[0].Triangles;
        }));
        Assert.Equal((1, 1), (stage.At(2.5f), stage.At(900)));
        Assert.InRange(triangles, 1500, 2300);
        forced = 0;
        Assert.Equal(0, stage.At(900));
        forced = 50;
        Assert.Equal(stage.Last, stage.At(2.5f));
        forced = null;
        Assert.Equal(0, stage.At(2.5f));
    }

    [Fact]
    public void A_morphing_mesh_draws_all_its_vertices_until_the_weights_are_back_at_zero()
    {
        var ball = MeshData.Sphere(1, 64, 32);
        ball.AddMorphTarget("bump", vertex => vertex.Position * 1.5f);
        ball.GenerateLods();
        Assert.Equal(3, ball.Lods.Count);
        var weight = 0f;
        using var stage = new Stage(new Script(script => script.Node.Runtime.MorphTargets["bump"] = weight), ball);
        Assert.Equal(stage.Last, stage.At(900));
        weight = 0.5f;
        Assert.Equal(0, stage.At(900));
        stage.Ball.ForcedLod = 2;
        Assert.Equal(2, stage.At(900));
        stage.Ball.ForcedLod = null;
        weight = 0;
        Assert.Equal(stage.Last, stage.At(900));
    }

    [Fact]
    public void The_scene_the_tier_and_the_renderer_each_bias_the_choice()
    {
        const float distance = 16;
        float scene = 1, renderer = 1;
        using var stage = new Stage(new Script(script => (script.Scene.Rendering.LodBias, script.Node.MeshRenderer!.LodBias) = (scene, renderer)));
        var level = stage.At(distance);
        Assert.InRange(level, 1, stage.Last - 1);
        scene = 0.1f;
        Assert.True(stage.At(distance) > level);
        renderer = 10;
        Assert.Equal(level, stage.At(distance));
        (scene, renderer) = (1, 100);
        Assert.Equal(0, stage.At(distance));
        renderer = 1;
        Assert.True(stage.At(distance, Tier with { LodBias = 0.25f }) > level);
        Assert.True(stage.At(distance, Tier with { LodBias = 4 }) < level);
    }

    [Fact]
    public void Shadows_take_the_same_level_or_a_simpler_one()
    {
        var offset = 0;
        using var stage = new Stage(new Script(script => script.Scene.Rendering.ShadowLodOffset = offset));
        stage.At(2.5f);
        Assert.Equal(0, stage.Ball.ShadowLod);
        offset = 2;
        Assert.Equal((0, 2), (stage.At(2.5f), stage.Ball.ShadowLod));
        Assert.Equal((stage.Last, stage.Last), (stage.At(900), stage.Ball.ShadowLod));
    }

    [Fact]
    public void The_nearest_of_the_cameras_that_draw_decides()
    {
        using var stage = new Stage();
        var (far, near) = (new Camera { Position = new(0, 0, 900) }, new Camera { Position = new(0, 0, 2.5f) });
        Assert.Equal(stage.Last, Choose(new View(far)));
        Assert.Equal(0, Choose(new View(far), new View(near)));

        int Choose(params View[] views)
        {
            SceneLods.Choose([stage.Scene], near, views, Tier);
            return stage.Ball.Lod;
        }
    }

    [Fact]
    public void An_orthographic_camera_goes_by_its_height_and_not_by_the_distance()
    {
        using var stage = new Stage();
        (stage.Camera.Projection, stage.Camera.OrthographicSize) = (ProjectionMode.Orthographic, 1);
        Assert.Equal(0, stage.At(900));
        stage.Camera.OrthographicSize = 400;
        Assert.Equal(stage.Last, stage.At(3));
    }

    [Fact]
    public void A_scene_keeps_the_bias_the_shadow_offset_and_a_forced_level()
    {
        var scene = new Scene();
        (scene.Rendering.LodBias, scene.Rendering.ShadowLodOffset) = (0.5f, 2);
        scene.Root.Add(new Node("Ball") { Components = new() { MeshRenderer = new() { Mesh = "builtin:Sphere", LodBias = 3, ForcedLod = 1 } } });
        var text = SceneSerializer.Save(scene);
        var loaded = SceneSerializer.Load(text, _ => null, _ => null);
        Assert.Equal((0.5f, 2), (loaded.Rendering.LodBias, loaded.Rendering.ShadowLodOffset));
        var settings = loaded.Root.Children.First(node => node.Name == "Ball").Components!.MeshRenderer!;
        Assert.Equal((3f, (int?)1), (settings.LodBias, settings.ForcedLod));
        scene.Clear();
        Assert.Equal((1f, 0), (scene.Rendering.LodBias, scene.Rendering.ShadowLodOffset));
    }

    [Theory]
    [InlineData("vec3 vertexOffset(VertexInput i) { return i.normal; }", true)]
    [InlineData("// vec3 vertexOffset(VertexInput i) is not used\nvec4 surface(SurfaceInput i) { return vec4(1); }", false)]
    public void A_shader_that_moves_vertices_says_so(string code, bool moves) => Assert.Equal(moves, ShaderAsset.Parse("Test", code).MovesVertices);
}
