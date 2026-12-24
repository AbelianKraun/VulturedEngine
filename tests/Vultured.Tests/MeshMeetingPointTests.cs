using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vultured.Editor;
using Vultured.Player;
using Vultured.Testing;
using Assert = Xunit.Assert;

namespace Vultured.Tests;

/// <summary>
/// Compressed models, levels of detail, morph targets, breakable objects and ground marks where one meets another, the shared
/// tools of the editor, an export or the list of problems.
/// </summary>
public sealed class MeshMeetingPointTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("vultured-mesh-points-");
    private readonly Workspace _project;
    private readonly ProjectAssets _assets;

    public MeshMeetingPointTests()
    {
        _project = new ProjectTemplates(Path.Combine(AppContext.BaseDirectory, "Templates"), Path.Combine(_root.FullName, "user")).Create("empty", Path.Combine(_root.FullName, "game"), "Game");
        _assets = new(_project.Assets);
    }

    public void Dispose() => _root.Delete(recursive: true);

    private async Task<JsonElement> Call(string operation, object arguments) => JsonSerializer.SerializeToElement(
        await new EditorTools(_project).Execute(operation, JsonSerializer.SerializeToElement(arguments), CancellationToken.None), Workspace.Json);

    private Guid Edit(Func<Scene, Guid> edit)
    {
        Guid changed = default;
        _project.Edit("Main", null, scene => changed = edit(scene));
        return changed;
    }

    /// <summary>A ball on two bones that can grow a nose.</summary>
    private string Face()
    {
        var data = MeshData.Sphere();
        foreach (var vertex in data.Vertices)
        {
            var top = Math.Clamp(vertex.Position.Y + 0.5f, 0, 1);
            data.SkinWeights.Add(new(0, 1, 0, 0, new(1 - top, top, 0, 0)));
        }
        data.AddMorphTarget("nose", static vertex => vertex.Position.Z > 0.3f ? vertex.Position + new Vector3(0, 0, 0.4f) : vertex.Position);
        var model = new ImportedModel("Face",
            [
                new("Root", default, Quaternion.Identity, Vector3.One, -1, [1, 2, 3], -1, -1),
                new("Neck", default, Quaternion.Identity, Vector3.One, 0, [], -1, -1),
                new("Crown", new(0, 0.5f, 0), Quaternion.Identity, Vector3.One, 0, [], -1, -1),
                new("Head", default, Quaternion.Identity, Vector3.One, 0, [], 0, 0),
            ],
            [0], [new("Head", [new(data, -1)])], [], [], [new("Skin", [1, 2], [Matrix4x4.Identity, Matrix4x4.CreateTranslation(0, -0.5f, 0)])], []);
        return GltfWriter.Write(model).Save(Path.Combine(_root.FullName, "face.glb"))[0];
    }

    [Theory]
    [InlineData("draco.glb")]
    [InlineData("meshopt.glb")]
    [InlineData("quantized.glb")]
    public void A_compressed_skinned_model_gets_levels_and_keeps_its_bones(string file)
    {
        var key = _assets.ImportFile(CompressedImageTests.Fixture(file), "");
        var part = _assets.Read(key).Meshes[0].Primitives[0].Data;
        Assert.NotEmpty(part.Lods);
        Assert.Equal(912, part.Indices.Count);
        var triangles = part.Indices.Count / 3;
        foreach (var level in part.Lods)
        {
            Assert.InRange(level.Triangles, 1, triangles - 1);
            Assert.All(level.Indices, index => Assert.True(index < part.Vertices.Count));
            triangles = level.Triangles;
        }

        _assets.SetImportSettings(key, _assets.ImportSettings(key) with { Model = _assets.ImportSettings(key).Model! with { LodLevels = 0 } });
        var plain = _assets.Read(key).Meshes[0].Primitives[0].Data;
        Assert.Empty(plain.Lods);
        Assert.Equal(plain.Vertices, part.Vertices);
        Assert.Equal(plain.SkinWeights, part.SkinWeights);
        Assert.Equal(part.Vertices.Count, part.SkinWeights.Count);
    }

    [Fact]
    public void A_morphing_skinned_model_gets_levels_and_exports_its_targets_with_the_full_mesh_only()
    {
        var part = _assets.Read(_assets.ImportFile(Face(), "")) is var model ? model.Meshes[0].Primitives[0] : null!;
        Assert.NotEmpty(part.Data.Lods);
        Assert.Equal(part.Data.Vertices.Count, part.Data.SkinWeights.Count);
        var nose = Assert.Single(part.MorphTargets);
        Assert.Equal(("nose", part.Data.Vertices.Count), (nose.Name, nose.Positions.Length));
        for (var index = 0; index < nose.Positions.Length; index++)
            Assert.Equal(part.Data.Vertices[index].Position.Z > 0.3f ? 0.4f : 0, nose.Positions[index].Z, 1e-4f);

        // The file has no place for levels that every program reads, so it holds the full mesh and the targets.
        var again = GltfImporter.Import(GltfWriter.Write(model).Save(Path.Combine(_root.FullName, "again.glb"))[0]).Meshes;
        var written = Assert.Single(Assert.Single(again).Primitives);
        Assert.Empty(written.Data.Lods);
        Assert.Equal(part.Data.Indices, written.Data.Indices);
        Assert.Equal(nose.Positions, Assert.Single(written.MorphTargets).Positions);
        Assert.Equal(part.Data.SkinWeights.Count, written.Data.SkinWeights.Count);
    }

    /// <summary>A setting of a new component or field: the component, the field, a value for it and one that it refuses.</summary>
    public static TheoryData<string, string, string, string?> Fields => new()
    {
        { "breakable", "strength", "35", "-1" },
        { "breakable", "anchors", "[0,3]", null },
        { "breakable", "anchorSides", "\"Top\"", null },
        { "breakable", "debrisLifetime", "4", "-2" },
        { "morphTargets", "weights", """[{"target":"smile","weight":0.5}]""", """[{"target":"","weight":1}]""" },
        { "morphTargets", "expressions", """[{"name":"Glad","blend":0.4,"weights":[{"target":"smile","weight":1}]}]""", """[{"name":""}]""" },
        { "meshRenderer", "lodBias", "2", "-1" },
        { "meshRenderer", "forcedLod", "1", "-1" },
        { "meshRenderer", "groundMarks", "true", null },
        { "pointLight", "fogScattering", "3", "-1" },
        { "spotLight", "fogScattering", "0", "-1" },
        { "postVolume", "transparency", "\"WeightedBlended\"", null },
        { "postVolume", "fogBeams", "\"High\"", null },
        { "characterRagdoll", "knockdownImpulse", "120", "-1" },
        { "characterRagdoll", "followAnimation", "false", null },
        { "characterRagdoll", "faceUpClip", "\"Rise\"", null },
        { "dialogue", "trigger", "\"Appear\"", null },
        { "dialogue", "charactersPerSecond", "20", "-1" },
        { "dialogue", "promptKey", "\"npc.greet\"", null },
        { "subtitles", "speaker", "\"npc.guard\"", null },
        { "subtitles", "distance", "12", "-1" },
        { "cutscene", "steps", Steps(2), Steps(-2) },
        { "cutscene", "letterbox", "0.2", "2" },
        { "animator", "parameters", """[{"name":"speed","value":2}]""", null },
        { "worldText", "textKey", "\"sign.inn\"", null },
    };

    private static string Steps(float seconds) => JsonSerializer.Serialize(new CutsceneStep[] { new() { Seconds = seconds } }, Workspace.Json);

    [Theory]
    [MemberData(nameof(Fields))]
    public void New_fields_are_edited_on_several_nodes_and_kept_by_presets(string component, string field, string value, string? refused)
    {
        var scene = SceneEditing.NewScene(demo: false);
        var type = ComponentEditing.Find(component);
        Node[] nodes = [scene.Root.Add(new Node("A")), scene.Root.Add(new Node("B"))];
        foreach (var node in nodes) type.Set(node, Start(component), _assets);
        var history = new EditHistory(scene);
        var card = new ComponentCard([.. nodes.Select(static node => node.Id)], type);

        Assert.True(card.Edit(nodes, field, JsonNode.Parse(value)!, _assets, history));
        Assert.Single(history.Steps);
        Assert.All(nodes, node => Assert.True(JsonNode.DeepEquals(Read(node), JsonNode.Parse(value)), $"{Read(node)}"));
        if (refused is not null)
        {
            card.EndGesture();
            Assert.False(card.Edit(nodes, field, JsonNode.Parse(refused)!, _assets, history));
            Assert.All(nodes, node => Assert.True(JsonNode.DeepEquals(Read(node), JsonNode.Parse(value)), $"{Read(node)}"));
        }

        ComponentPresets.Save(_assets, "Mine", type, type.Get(nodes[0])!, overwrite: false);
        var fresh = new Node("New");
        type.Set(fresh, ComponentPresets.Find(new ProjectAssets(_project.Assets), "Mine").Values, _assets);
        Assert.True(JsonNode.DeepEquals(Read(fresh), JsonNode.Parse(value)), $"{Read(fresh)}");

        JsonNode? Read(Node node) => JsonSerializer.SerializeToNode(type.Get(node), Workspace.Json)![field];
    }

    [Theory]
    [MemberData(nameof(Fields))]
    public async Task New_fields_are_overrides_of_a_prefab_that_can_be_applied_and_reverted(string component, string field, string value, string? refused)
    {
        _ = refused;
        var type = ComponentEditing.Find(component);
        var source = new Node("Parent").Add(new Node("Thing"));
        type.Set(source, Start(component), _assets);
        _project.Prefabs.Create("Thing.prefab.json", source);
        var (changed, other) = (await Place(), await Place());
        var before = Read(other);
        Edit(scene => { type.Set(SceneEditing.Find(scene, changed), new JsonObject { [field] = JsonNode.Parse(value) }, _assets); return changed; });

        var path = $"components/{component}/{field}";
        Assert.Contains((await Call("prefab_overrides", new { scene = "Main", nodeId = changed })).GetProperty("overrides").EnumerateArray(),
            item => item.GetProperty("path").GetString()!.StartsWith(path, StringComparison.Ordinal));
        await Call("prefab_revert", new { scene = "Main", nodeId = changed, path });
        Assert.True(JsonNode.DeepEquals(before, Read(changed)), $"{Read(changed)}");

        Edit(scene => { type.Set(SceneEditing.Find(scene, changed), new JsonObject { [field] = JsonNode.Parse(value) }, _assets); return changed; });
        await Call("prefab_apply", new { scene = "Main", nodeId = changed, path });
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(value), Read(other)), $"{Read(other)}");

        async Task<Guid> Place() => Guid.Parse((await Call("prefab_instantiate", new { scene = "Main", asset = "Thing.prefab.json" })).GetProperty("changed").GetProperty("id").GetString()!);
        JsonNode? Read(Guid id) => JsonSerializer.SerializeToNode(type.Get(SceneEditing.Find(_project.Load("Main").Scene, id)), Workspace.Json)![field];
    }

    private static JsonObject Start(string component) => component == "meshRenderer" ? new() { ["mesh"] = "builtin:Cube" } : [];

    [Fact]
    public async Task An_export_carries_pieces_levels_expressions_and_ground_marks_and_no_tests()
    {
        var model = _assets.ImportFile(Face(), "");
        var wall = Edit(scene =>
        {
            scene.GroundMarks.Settings = new() { Enabled = true, Range = 12, SnowfallFill = 0.2f };
            scene.Rendering.LodBias = 1.5f;
            scene.Rendering.Transparency = TransparencyMode.WeightedBlended;
            scene.Rendering.Fog.BeamQuality = FogBeamQuality.High;
            var face = scene.Root.Add(ModelHierarchy.CreateHierarchy(_assets.Read(model), model));
            face.Components = (face.Components ?? new()) with { MorphTargets = new() { Expressions = [new() { Name = "Liar", Weights = [new("nose", 1)] }] } };
            return scene.Root.Add(new Node("Wall") { Components = new() { MeshRenderer = new() { Mesh = "builtin:Cube" }, Body = new() } }).Id;
        });
        await Call("mesh_fracture", new { scene = "Main", nodeId = wall, pieces = 6 });
        File.WriteAllText(Path.Combine(_project.PathOnDisk, ScriptSources.TestRoot, "Extra.cs"), """// "Only.png" """);

        var saved = _project.Load("Main");
        var fracture = SceneEditing.Find(saved.Scene, wall).Components!.Breakable!.Fracture!;
        var shipped = BuildExport.Requested(_project, _assets, [saved], [], []).ToArray();
        Assert.Superset(new HashSet<string> { model, fracture }, shipped.Select(static asset => asset.Key).ToHashSet());
        Assert.DoesNotContain(shipped, static asset => asset.Key.Contains("Tests", StringComparison.Ordinal) || asset.Key == "Only.png");

        // The game loads the cooked copy of a model, and the scene as the build packs it.
        using var cooked = new MemoryStream();
        NativeAssetFile.Write(cooked, new ModelAsset(_assets.Read(model)));
        cooked.Position = 0;
        var part = Assert.IsType<ModelAsset>(NativeAssetFile.Read(cooked)).Model.Meshes[0].Primitives[0];
        Assert.Equal(("nose", _assets.Read(model).Meshes[0].Primitives[0].Data.Lods.Count), (Assert.Single(part.MorphTargets).Name, part.Data.Lods.Count));
        Assert.NotEmpty(part.Data.Lods);
        using var stream = new MemoryStream();
        CookedDocument.WriteScene(stream, saved.Scene);
        stream.Position = 0;
        var packed = CookedDocument.ReadScene(stream);
        Assert.Equal((true, 12f, 0.2f), (packed.GroundMarks.Settings.Enabled, packed.GroundMarks.Settings.Range, packed.GroundMarks.Settings.SnowfallFill));
        Assert.Equal((1.5f, TransparencyMode.WeightedBlended, FogBeamQuality.High), (packed.Rendering.LodBias, packed.Rendering.Transparency, packed.Rendering.Fog.BeamQuality));
        Assert.Equal("Liar", SceneEditing.Traverse(packed.Root).Select(static node => node.Components?.MorphTargets).OfType<MorphTargetsSettings>().Single().Expressions[0].Name);
        Assert.Equal(fracture, packed.Root.Find("Wall")!.Components!.Breakable!.Fracture);
    }

    [Fact]
    public async Task Problems_name_pieces_and_surfaces_that_are_damaged_or_gone()
    {
        var wall = Edit(static scene => scene.Root.Add(new Node("Wall") { Components = new() { MeshRenderer = new() { Mesh = "builtin:Cube" }, Body = new() } }).Id);
        await Call("mesh_fracture", new { scene = "Main", nodeId = wall, pieces = 6 });
        var key = SceneEditing.Find(_project.Load("Main").Scene, wall).Components!.Breakable!.Fracture!;
        Assert.DoesNotContain(ProjectScan.Import(new(_project.Assets)), problem => problem.Asset == key);
        Assert.DoesNotContain(ProjectScan.Run(_project, []), static problem => problem.Node == "Wall");

        File.WriteAllText(_assets.TextureFile(key), "not pieces");
        File.WriteAllText(Path.Combine(_project.Assets, "Deep.surfacetype"), """{ "tag": "Deep", "marks": { "depth": -4 } }""");
        Edit(static scene => scene.Root.Add(new Node("Pane") { Components = new() { MeshRenderer = new() { Mesh = "builtin:Cube" }, Breakable = new() { Fracture = "gone.fracture" } } }).Id);

        var imports = ProjectScan.Import(new(_project.Assets)).Select(static problem => problem.Asset).ToHashSet();
        var scan = ProjectScan.Run(_project, []);
        Assert.True(imports.Contains(key) || scan.Any(static problem => problem.Node == "Wall"), string.Join('\n', scan.Select(static problem => problem.Message)));
        Assert.True(imports.Contains("Deep.surfacetype") || scan.Any(static problem => problem.Asset == "Deep.surfacetype"), string.Join(' ', imports));
        Assert.Contains(scan, static problem => problem.Node == "Pane" && problem.Message.Contains("gone.fracture"));
    }
}

/// <summary>
/// The same in pictures: breaking glass, a morphing mesh and levels of detail in both transparency modes, their shadows in the fog,
/// and the marks of one scene after another took its place.
/// </summary>
public sealed class MeshMeetingPictureTests : FeatureMeetingProject
{
    private const string Setup = """
        using System.IO;
        using System.Linq;
        using System.Numerics;
        using Vultured;
        using Vultured.Testing;
        namespace Game;
        public sealed class Checks : GameTest
        {
            private Material Paint(Vector4 color, bool glass = false)
            {
                var material = App.CreateMaterial(color);
                material.Roughness = 0.9f;
                if (glass) material.AlphaMode = AlphaMode.Blend;
                return material;
            }
            private Node Place(string name, MeshData data, Material material, Vector3 position, Vector3 scale)
            {
                var node = Scene.Root.Add(new Node(name, App.CreateMesh(data), material));
                node.Transform.Position = position;
                node.Transform.Scale = scale;
                return node;
            }
            /// <summary>A flat bar that its target makes thirty times as high.</summary>
            private static MeshData Bar()
            {
                var data = MeshData.Cube();
                data.AddMorphTarget("tall", vertex => vertex.Position * new Vector3(1, 30, 1));
                return data;
            }
            private static MeshData Ball()
            {
                var data = MeshData.Sphere();
                data.GenerateLods(new() { Levels = 3, MaxDeviation = 0.2f });
                return data;
            }
            private void Shape(Node node, float weight) => App.GetMorphTargets(node)!["tall"] = weight;
            private void Look(Vector3 from, Vector3 at) { Scene.MainCamera.Position = from; Scene.MainCamera.LookAt(at); }
            private async Task Shoot(string name) { await Frames(45); await Capture(name); }

        """;

    private async Task<Dictionary<string, Picture>> Shoot(Workspace project, string body)
    {
        var folder = Path.Combine(project.PathOnDisk, ScriptSources.TestRoot);
        foreach (var file in Directory.GetFiles(folder)) File.Delete(file);
        File.WriteAllText(Path.Combine(folder, "Checks.cs"), $"{Setup}\n    [Test(Width = 320, Height = 180)] public async Task Looks()\n    {{\n{body}\n    }}\n}}\n");
        var output = Path.Combine(_root.FullName, "results");
        var test = Assert.Single((await GameTestRunner.Run(project, new(Output: output), CancellationToken.None)).Tests);
        Assert.True(test.Passed, test.Message);
        return Directory.GetFiles(output, "*.png", SearchOption.AllDirectories).ToDictionary(static file => Path.GetFileNameWithoutExtension(file).Split(' ')[^1], Picture.Load);
    }

    /// <summary>The average colour around a pixel.</summary>
    private static Vector3 Patch(Picture picture, int x, int y, int radius = 5)
    {
        var sum = Vector3.Zero;
        for (var row = y - radius; row <= y + radius; row++)
            for (var column = x - radius; column <= x + radius; column++)
            {
                var at = (row * picture.Width + column) * 4;
                sum += new Vector3(picture.Rgba[at], picture.Rgba[at + 1], picture.Rgba[at + 2]);
            }
        return sum / ((2 * radius + 1) * (2 * radius + 1));
    }

    [GraphicsFact]
    public async Task Pieces_levels_and_morphed_shapes_shadow_the_beam_of_a_lamp_in_fog()
    {
        var pictures = await Shoot(Project("empty"), """
            foreach (var node in Scene.Root.Children.ToArray()) if (node.Components?.Camera is null) node.Visible = false;
            Look(new(0, 0, 10), default);
            Scene.Rendering.Fog.Enabled = true;
            Scene.Rendering.Fog.Density = 0.05f;
            Scene.Rendering.Fog.NoiseStrength = 0;
            Scene.Rendering.Fog.BeamQuality = FogBeamQuality.High;
            Scene.CreateSpotLight("Lamp", new(-5, 0, 0), Vector3.UnitX, new() { Intensity = 400, Range = 14, OuterAngle = 0.4f, InnerAngle = 0.35f, CastShadows = true });
            await Shoot("open");

            var grey = Paint(new(0.4f, 0.4f, 0.4f, 1));
            var wall = Place("Wall", MeshData.Cube(), grey, new(-2, 0, 0), new(0.3f, 5, 5));
            App.Breakables.Fracture(wall, new() { Pieces = 60 });
            await Shoot("wall");
            var broken = App.GetBreakable(wall)!;
            broken.Break(new(-2, 2, 0), 1.6f);
            await Frames(120);
            App.Breakables.ClearDebris();
            Assert.True(broken.IsBroken, "The wall is broken.");
            await Shoot("pieces");
            Scene.Root.Remove(wall);

            var ball = Place("Ball", Ball(), grey, new(-2, 0, 0), new(5));
            Scene.Rendering.ShadowLodOffset = 1;
            ball.MeshRenderer!.ForcedLod = 1;
            await Shoot("level");
            Assert.True(ball.MeshRenderer.Lod == 1, "The ball draws level 1.");
            ball.MeshRenderer.ForcedLod = 2;
            Scene.Rendering.ShadowLodOffset = 0;
            await Shoot("simplest");
            Scene.Root.Remove(ball);

            var bar = Place("Bar", Bar(), grey, new(-2, 0, 0), new(0.3f, 0.1f, 5));
            bar.Components = (bar.Components ?? new()) with { MorphTargets = new() };
            await Shoot("bar");
            Shape(bar, 1);
            await Shoot("morphed");
        """);

        // Above and below the middle of the beam, well behind what stands in it.
        float Above(string name) => Patch(pictures[name], 200, 70).Length();
        float Below(string name) => Patch(pictures[name], 200, 110).Length();
        var report = string.Join(", ", pictures.Keys.Order().Select(name => $"{name}: {Above(name):0}/{Below(name):0}"));
        var (lit, dark) = (Above("open"), Above("wall"));
        Assert.True(lit > dark + 15, report);
        var half = (lit + dark) / 2;
        Assert.All(["wall", "level", "simplest", "morphed"], name => Assert.True(Above(name) < half && Below(name) < half, $"{name} lets light through. {report}"));
        Assert.True(Above("bar") > half && Below("bar") > half, report);
        // The top half is gone and the light comes over the pieces that still stand.
        Assert.True(Above("pieces") > half && Below("pieces") < half, report);
    }

    [GraphicsFact]
    public async Task Breaking_glass_morphing_glass_and_levels_look_right_in_both_transparency_modes_and_in_fog()
    {
        var pictures = await Shoot(Project("empty"), """
            foreach (var node in Scene.Root.Children.ToArray()) if (node.Components?.Camera is null) node.Visible = false;
            Look(new(0, 0, 10), default);
            var back = Paint(new(0.9f, 0.9f, 0.9f, 1));
            back.EmissiveColor = new(0.05f);
            Place("Back", MeshData.Cube(), back, new(0, 0, -3), new(40, 40, 0.2f));
            var red = Paint(new(0.9f, 0.05f, 0.05f, 0.6f), glass: true);
            red.EmissiveColor = new(0.4f, 0, 0);
            var pane = Place("Pane", MeshData.Cube(), red, new(-4, 0, 0), new(4, 6, 0.1f));
            App.Breakables.Fracture(pane, new() { Pieces = 60 });
            var bar = Place("Bar", Bar(), red, new(1, 0, 0), new(2, 0.1f, 0.1f));
            bar.Components = (bar.Components ?? new()) with { MorphTargets = new() };
            var ball = Place("Ball", Ball(), red, new(5, 0, 0), new(3.5f));
            ball.MeshRenderer!.ForcedLod = 2;
            await Both("whole");
            App.GetBreakable(pane)!.Break(new(-4, 2.6f, 0), 2.4f);
            Shape(bar, 1);
            await Frames(120);
            App.Breakables.ClearDebris();
            await Both("broken");
            Scene.Rendering.Fog.Enabled = true;
            Scene.Rendering.Fog.Density = 0.06f;
            await Both("fog");

            async Task Both(string name)
            {
                Scene.Rendering.Transparency = TransparencyMode.Sorted;
                await Shoot(name + "-sorted");
                Scene.Rendering.Transparency = TransparencyMode.WeightedBlended;
                await Shoot(name + "-weighted");
            }
        """);

        var places = new Dictionary<string, (int X, int Y)> { ["top"] = (98, 50), ["foot"] = (98, 125), ["bar"] = (176, 78), ["ball"] = (238, 90), ["back"] = (205, 20) };
        var report = string.Join("; ", pictures.OrderBy(static entry => entry.Key).Select(entry => $"{entry.Key}: {string.Join(' ', places.Select(at => $"{at.Key} {Red(entry.Key, at.Key):0}"))}"));
        foreach (var mode in new[] { "sorted", "weighted" })
        {
            Assert.True(Red($"whole-{mode}", "top") > 40 && Red($"whole-{mode}", "foot") > 40 && Red($"whole-{mode}", "ball") > 40, report);
            Assert.True(Red($"whole-{mode}", "bar") < 15, report);
            // The top fell out, the foot stands on its anchor, and the bar grew.
            Assert.True(Red($"broken-{mode}", "top") < 15 && Red($"broken-{mode}", "foot") > 40 && Red($"broken-{mode}", "bar") > 40, report);
            Assert.True(Red($"fog-{mode}", "foot") > 15 && Red($"fog-{mode}", "foot") < Red($"broken-{mode}", "foot"), report);
        }
        // One layer looks the same in both modes, in clear air and in fog.
        foreach (var name in new[] { "whole", "broken", "fog" })
            foreach (var (place, (x, y)) in places)
                Assert.True(Vector3.Distance(Patch(pictures[name + "-sorted"], x, y), Patch(pictures[name + "-weighted"], x, y)) < 12, $"{name} {place} {Patch(pictures[name + "-sorted"], x, y)} {Patch(pictures[name + "-weighted"], x, y)}. {report}");

        float Red(string picture, string place) => Patch(pictures[picture], places[place].X, places[place].Y) is var color ? color.X - color.Y : 0;
    }

    [GraphicsFact]
    public async Task Photos_show_the_blending_of_the_scene_and_debug_views_the_levels_and_the_marks_of_this_scene_only()
    {
        var project = Project("empty");
        project.CreateScene("Other", demo: false);
        var photo = Path.Combine(_root.FullName, "photo.png");
        var pictures = await Shoot(project, $$"""
            await Build(new(-2.5f, 0, 1.5f));
            Scene.Rendering.Transparency = TransparencyMode.Sorted;
            await Shoot("sorted");
            Scene.Rendering.Transparency = TransparencyMode.WeightedBlended;
            await Shoot("weighted");
            App.PhotoMode.Enable();
            App.PhotoMode.Open();
            await Frames(45);
            var taking = App.PhotoMode.TakePicture();
            await Until(() => taking.IsCompleted, 20);
            File.Copy(taking.Result.Path, @"{{photo}}");
            App.PhotoMode.Close();
            await Debug("one");
            await LoadScene("Other");
            await Build(new(2.5f, 0, 1.5f));
            await Debug("two");

            async Task Debug(string name)
            {
                Scene.Rendering.DebugView = DebugView.MeshLod;
                await Shoot(name + "-levels");
                Scene.Rendering.DebugView = DebugView.GroundMarks;
                await Shoot(name + "-marks");
                Scene.Rendering.DebugView = DebugView.Lit;
            }

            async Task Build(Vector3 mark)
            {
                foreach (var node in Scene.Root.Children.ToArray()) if (node.Components is { Camera: null, DirectionalLight: null }) node.Visible = false;
                Scene.MainCamera.Position = new(0, 9, 0.01f);
                Scene.MainCamera.LookAt(default);
                App.Surfaces.Types.Register("Mud", new() { Tag = "Soft", Marks = SurfaceMarks.Mud with { Fill = 0 } });
                Scene.GroundMarks.Settings = new() { Enabled = true, Range = 12, Bodies = false };
                var floor = new Node("Floor", App.CreateMesh(MeshData.Cube()), Paint(new(0.3f, 0.3f, 0.3f, 1)));
                floor.Transform.Position = new(0, -0.5f, 0);
                floor.Transform.Scale = new(20, 1, 20);
                floor.Components = (floor.Components ?? new()) with { Body = new() { BoxSize = Vector3.One, Surface = "Mud" } };
                App.Spawn(floor);
                App.GetMeshRenderer(floor)!.GroundMarks = true;
                var ball = Place("Ball", Ball(), Paint(new(0.5f, 0.5f, 0.5f, 1)), new(3, 1, -2), new(2));
                ball.MeshRenderer!.ForcedLod = 2;
                Place("Full ball", Ball(), Paint(new(0.5f, 0.5f, 0.5f, 1)), new(-3, 1, -2), new(2)).MeshRenderer!.ForcedLod = 0;
                foreach (var (color, angle) in new[] { (new Vector4(0.95f, 0.05f, 0.05f, 0.6f), 0.5f), (new Vector4(0.05f, 0.05f, 0.95f, 0.6f), -0.5f) })
                    Place("Pane", MeshData.Cube(), Paint(color, glass: true), new(0, 2, -1.5f), new(3, 0.05f, 2)).Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angle);
                await Frames(10);
                Assert.True(Scene.GroundMarks.Stamp(new(mark, new(1.2f, 1.2f))), "The mud takes the mark.");
            }
        """);

        // At a height of 9 m the picture shows the same width of ground in every shot; a pixel is taken by its share of the picture.
        Vector3 At(Picture picture, float x, float y) => Patch(picture, (int)(x * picture.Width), (int)(y * picture.Height), 3);
        var shot = Picture.Load(photo);
        var (left, right) = (At(pictures["weighted"], 0.44f, 0.33f), At(pictures["weighted"], 0.56f, 0.33f));
        var sorted = Vector3.Distance(At(pictures["sorted"], 0.44f, 0.33f), left) + Vector3.Distance(At(pictures["sorted"], 0.56f, 0.33f), right);
        var taken = Vector3.Distance(At(shot, 0.44f, 0.33f), left) + Vector3.Distance(At(shot, 0.56f, 0.33f), right);
        Assert.True(sorted > 25 && taken < 10, $"The photo is {taken} from the weighted picture, which is {sorted} from the sorted one.");

        foreach (var name in new[] { "one", "two" })
        {
            var levels = pictures[name + "-levels"];
            Assert.True(Vector3.Distance(At(levels, 0.31f, 0.27f), At(levels, 0.69f, 0.27f)) > 40, $"{At(levels, 0.31f, 0.27f)} {At(levels, 0.69f, 0.27f)}");
            var marks = pictures[name + "-marks"];
            var (first, second) = (At(marks, 0.363f, 0.645f), At(marks, 0.637f, 0.645f));
            var bare = At(marks, 0.5f, 0.8f);
            var (own, other) = name == "one" ? (first, second) : (second, first);
            Assert.True(Vector3.Distance(own, bare) > 40 && Vector3.Distance(other, bare) < 10, $"{name}: {first} and {second} on bare ground of {bare}.");
        }
    }
}
