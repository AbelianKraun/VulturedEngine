using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vultured.Physics;
using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>Model import settings, the report, the wider glTF support and what the editor, a script and a reimport do with them.</summary>
public sealed class ModelImportTests : IDisposable
{
    private const string Key = "Models/materials.gltf";
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("vultured models ");
    private readonly Workspace _project;
    private readonly ProjectAssets _assets;

    public ModelImportTests()
    {
        _project = new(Path.Combine(_root.FullName, "Game"));
        _project.Initialize("Game", demo: false);
        _assets = new(_project.Assets);
        _assets.NewFolder("", "Models");
    }

    public void Dispose() => _root.Delete(recursive: true);

    private static string Showcase => Path.Combine(Path.GetDirectoryName(GltfImporterTests.PyramidPath())!, "AssetFormats", "materials.gltf");

    /// <summary>The showcase model with changes to its document.</summary>
    private string Write(string name, Action<JsonObject> edit)
    {
        var document = JsonNode.Parse(File.ReadAllText(Showcase))!.AsObject();
        edit(document);
        var path = Path.Combine(_root.FullName, name);
        File.WriteAllText(path, document.ToJsonString());
        return path;
    }

    private static ImportedModel Import(string path, ModelImportSettings? settings = null) =>
        ((ModelAsset)new ModelImporter().Import(path, new ImportRecipe(Lossless: true, Model: settings))).Model;

    private static ImportedMaterial MaterialOf(ImportedModel model, string node, string? variant = null) =>
        model.Materials[Part(model, node).MaterialFor(model, variant)];

    private static ImportedPrimitive Part(ImportedModel model, string node) => model.Meshes[model.Nodes.First(item => item.Name == node).Mesh].Primitives[0];

    private async Task<JsonElement> Call(string operation, object arguments)
    {
        var json = JsonSerializer.SerializeToElement(arguments, Workspace.Json);
        return JsonSerializer.SerializeToElement(await new EditorTools(_project).Execute(operation, json, CancellationToken.None), Workspace.Json);
    }

    [Fact]
    public void Vertex_colors_import_as_linear_values()
    {
        var model = GltfImporter.Import(Showcase);

        var leaf = Part(model, "Double sided").Data.Vertices;
        Assert.True(Vector4.Distance(new(0.12f, 0.55f, 0.08f, 1), leaf[0].Color) < 0.004f, leaf[0].Color.ToString());
        Assert.Equal(new Vector4(1, 0, 0, 1), Part(model, "Vertex colors").Data.Vertices[0].Color);
        Assert.All(Part(model, "Sheen").Data.Vertices, vertex => Assert.Equal(Vector4.One, vertex.Color));
    }

    [Fact]
    public void Material_extensions_map_onto_the_material_model()
    {
        var model = GltfImporter.Import(Showcase);

        Assert.True(MaterialOf(model, "Double sided").Layers.DoubleSided);
        Assert.Equal((1f, 0.04f), (MaterialOf(model, "Clear coat").Layers.ClearCoat, MaterialOf(model, "Clear coat").Layers.ClearCoatRoughness));
        Assert.Equal(new Vector3(0.95f, 0.35f, 0.6f), MaterialOf(model, "Sheen").Layers.SheenColor);
        var glass = MaterialOf(model, "Transmission").Layers;
        Assert.Equal((1f, 0.8f, 0.6f, 1.45f), (glass.Transmission, glass.Thickness, glass.AttenuationDistance, glass.IndexOfRefraction));
        // Emissive strength multiplies the color, so bloom sees a value above 1.
        Assert.Equal(new Vector3(6, 2.7f, 0.72f), MaterialOf(model, "Emissive strength").EmissiveColor!.Value, (a, b) => Vector3.Distance(a, b) < 1e-4f);
    }

    [Fact]
    public void A_material_on_the_second_UV_set_draws_with_it_and_its_transform()
    {
        var model = GltfImporter.Import(Showcase);

        Assert.Equal(new Vector2(0.5f, 0.5f), Part(model, "Second UV").Data.Vertices[^1].TexCoord);
        var uv = MaterialOf(model, "Second UV").Uv;
        Assert.Equal((new Vector2(2, 2), -45f), (uv.Tiling, MathF.Round(float.RadiansToDegrees(uv.Rotation))));
    }

    [Fact]
    public void Specular_strength_changes_the_reflectance_through_the_index_of_refraction()
    {
        var path = Write("specular.gltf", document =>
        {
            document["extensionsUsed"]!.AsArray().Add("KHR_materials_specular");
            document["materials"]![0]!["extensions"] = new JsonObject { ["KHR_materials_specular"] = new JsonObject { ["specularFactor"] = 0.25 } };
        });

        var layers = GltfImporter.Import(path).Materials[0].Layers;

        var step = (layers.IndexOfRefraction - 1) / (layers.IndexOfRefraction + 1);
        Assert.Equal(0.04f * 0.25f, step * step, 1e-4f);
    }

    [Fact]
    public void An_unlit_material_emits_its_color_and_reflects_nothing()
    {
        var path = Write("unlit.gltf", document =>
        {
            document["extensionsUsed"]!.AsArray().Add("KHR_materials_unlit");
            document["materials"]![5]!["extensions"] = new JsonObject { ["KHR_materials_unlit"] = new JsonObject() };
        });

        var model = GltfImporter.Import(path);

        var velvet = MaterialOf(model, "Sheen");
        Assert.Equal((new Vector4(0, 0, 0, 1), new Vector3(0.12f, 0.01f, 0.06f), 1f), (velvet.BaseColor, velvet.EmissiveColor, velvet.Layers.IndexOfRefraction));
        Assert.Contains(model.Notes, note => note.Kind == ModelNoteKind.Info && note.Message.Contains("unlit"));
    }

    [Fact]
    public void Cameras_and_lights_import_only_when_asked()
    {
        var plain = Import(Showcase);
        Assert.Empty(plain.Cameras);
        Assert.Contains(plain.Notes, note => note.Message == "The file has 1 camera, which the import settings leave out.");

        var model = Import(Showcase, new() { ImportCameras = true, ImportLights = true });

        Assert.Equal((0.7f, 0.1f, 100f), (Assert.Single(model.Cameras).FieldOfView, model.Cameras[0].Near, model.Cameras[0].Far));
        var light = Assert.Single(model.Lights);
        Assert.Equal((LightType.Spot, 120f, 12f, 0.8f), (light.Type, light.Intensity, light.Range, light.OuterAngle));
    }

    [Fact]
    public void Unsupported_features_are_reported_and_required_ones_stop_the_import()
    {
        var used = Write("used.gltf", document => document["extensionsUsed"]!.AsArray().Add("EXT_mesh_gpu_instancing"));
        Assert.Contains(ModelReport.Read(used).Notes, note => note.Kind == ModelNoteKind.Warning && note.Message.Contains("EXT_mesh_gpu_instancing"));

        var required = Write("required.gltf", document =>
        {
            document["extensionsUsed"]!.AsArray().Add("EXT_unknown_compression");
            document["extensionsRequired"] = new JsonArray("EXT_unknown_compression");
        });
        Assert.Contains("EXT_unknown_compression", Assert.Throws<NotSupportedException>(() => GltfImporter.Import(required)).Message);
    }

    [Fact]
    public void A_file_that_requires_variants_imports()
    {
        var path = Write("variants.gltf", document => document["extensionsRequired"] = new JsonArray("KHR_materials_variants"));

        var model = GltfImporter.Import(path);

        Assert.Equal(["Midnight", "Brass"], model.Variants);
        Assert.Equal(("Car paint", "Midnight paint", "Brass"), (MaterialOf(model, "Clear coat").Name, MaterialOf(model, "Clear coat", "Midnight").Name, MaterialOf(model, "Clear coat", "Brass").Name));
        Assert.Equal("Velvet", MaterialOf(model, "Sheen", "Brass").Name);
    }

    [Fact]
    public void Scale_and_axes_turn_the_model_into_meters_with_Y_up()
    {
        var plain = ModelReport.Read(Showcase);

        var report = ModelReport.Read(Showcase, new() { Unit = ModelUnit.Centimeters, Scale = 2, Up = ModelAxis.PositiveZ, Forward = ModelAxis.NegativeY });

        // Z of the file is up, so what was tall is now deep.
        Assert.Equal(new Vector3(plain.Size.X, plain.Size.Z, plain.Size.Y) * 0.02f, report.Size, (a, b) => Vector3.Distance(a, b) < 1e-4f);
        Assert.Throws<ArgumentException>(() => ModelReport.Read(Showcase, new() { Up = ModelAxis.PositiveX, Forward = ModelAxis.NegativeX }));
    }

    [Fact]
    public void A_merged_model_is_one_node_with_the_same_triangles_in_the_same_place()
    {
        var plain = ModelReport.Read(Showcase);

        var model = Import(Showcase, new() { Hierarchy = ModelHierarchyMode.Merge, ImportAnimations = false });
        var report = ModelReport.Create(model);

        Assert.Single(model.Nodes);
        Assert.Equal(7, model.Meshes[0].Primitives.Count);
        Assert.Equal((plain.Triangles, plain.Size), (report.Triangles, report.Size), (a, b) => a.Item1 == b.Item1 && Vector3.Distance(a.Item2, b.Item2) < 1e-4f);
        Assert.Equal(["Midnight", "Brass"], report.Variants);
        // The clip turns one of the nodes, so merging them would lose it.
        Assert.Contains(Import(Showcase, new() { Hierarchy = ModelHierarchyMode.Merge }).Notes, note => note.Message.Contains("animated"));
    }

    [Theory]
    [InlineData(30, 24, 1)]
    [InlineData(100, 8, 0.57735f)]
    public void Calculated_normals_split_edges_sharper_than_the_angle(float angle, int vertices, float largest)
    {
        // A cube whose corners are shared: eight vertices, three faces each.
        var data = new MeshData();
        for (var corner = 0; corner < 8; corner++) data.Vertices.Add(new(new((corner & 1) - 0.5f, (corner >> 1 & 1) - 0.5f, (corner >> 2) - 0.5f), Vector3.Zero, default, default));
        data.Indices.AddRange([0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5]);

        var result = MeshProcessing.CalculateNormals(new("Cube", [new(data, -1)]), angle).Primitives[0].Data;

        Assert.Equal((vertices, 36), (result.Vertices.Count, result.Indices.Count));
        Assert.All(result.Vertices, vertex =>
        {
            Assert.True(Vector3.Dot(vertex.Normal, vertex.Position) > 0);
            Assert.Equal(1, vertex.Normal.Length(), 1e-4f);
            if (vertices == 24) Assert.Equal(largest, MathF.Max(MathF.Abs(vertex.Normal.X), MathF.Max(MathF.Abs(vertex.Normal.Y), MathF.Abs(vertex.Normal.Z))), 1e-3f);
        });
    }

    [Fact]
    public void Welding_and_reordering_keep_the_triangles()
    {
        var sphere = MeshData.Sphere();
        var loose = new MeshData();
        foreach (var index in sphere.Indices)
        {
            loose.Indices.Add((uint)loose.Vertices.Count);
            loose.Vertices.Add(sphere.Vertices[(int)index]);
        }
        var source = new ImportedPrimitive(loose, -1);

        var welded = MeshProcessing.Weld(source);
        var ordered = MeshProcessing.OptimizeOrder(welded);

        Assert.True(welded.Data.Vertices.Count <= sphere.Vertices.Count);
        Assert.Equal(3, ModelReport.CacheMisses(loose.Indices));
        Assert.True(ModelReport.CacheMisses(ordered.Data.Indices) < 0.95f, $"{ModelReport.CacheMisses(ordered.Data.Indices)} misses per triangle");
        Assert.Equal(Triangles(loose), Triangles(ordered.Data));

        static List<string> Triangles(MeshData data) => [.. data.Indices.Chunk(3).Select(corners =>
        {
            // The winding matters and the first corner does not.
            var points = corners.Select(corner => data.Vertices[(int)corner].Position).Select(p => $"{p.X:0.000},{p.Y:0.000},{p.Z:0.000}").ToArray();
            return Enumerable.Range(0, 3).Select(turn => $"{points[turn]} {points[(turn + 1) % 3]} {points[(turn + 2) % 3]}").Min(StringComparer.Ordinal)!;
        }).Order(StringComparer.Ordinal)];
    }

    [Fact]
    public void Generated_lightmap_UVs_do_not_overlap()
    {
        var result = MeshProcessing.GenerateLightmapUvs(new(MeshData.Cube(), -1)).Data;

        var uvs = result.LightmapUvs!;
        Assert.Equal(result.Vertices.Count, uvs.Length);
        Assert.All(uvs, uv => Assert.True(uv.X is >= 0 and <= 1 && uv.Y is >= 0 and <= 1));
        const int size = 128;
        var owner = new int[size * size];
        for (var face = 0; face < result.Indices.Count / 3; face++)
        {
            var (a, b, c) = (uvs[result.Indices[face * 3]], uvs[result.Indices[face * 3 + 1]], uvs[result.Indices[face * 3 + 2]]);
            for (var texel = 0; texel < owner.Length; texel++)
            {
                var p = new Vector2(texel % size + 0.5f, texel / size + 0.5f) / size;
                var (e0, e1, e2) = (Side(a, b, p), Side(b, c, p), Side(c, a, p));
                if (!(e0 > 1e-6f && e1 > 1e-6f && e2 > 1e-6f || e0 < -1e-6f && e1 < -1e-6f && e2 < -1e-6f)) continue;
                Assert.Equal(0, owner[texel]);
                owner[texel] = face + 1;
            }
        }
        Assert.Equal(12, owner.Where(face => face > 0).Distinct().Count());

        static float Side(Vector2 a, Vector2 b, Vector2 p) => (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
    }

    [Fact]
    public void Clip_ranges_cut_one_animation_into_several()
    {
        var whole = (RotationChannel)Import(Showcase).Animations[0].Channels[0];

        var model = Import(Showcase, new()
        {
            Clips = [new("Start", "Turn", 0, 1.5f), new("Rest", "Turn", 1.5f, Loop: false), new("Lost", "Walk")],
        });

        Assert.Equal([("Start", 1.5f, true), ("Rest", 2.5f, false)], model.Animations.Select(clip => (clip.Name, clip.Duration, clip.Loop)));
        var rest = (RotationChannel)model.Animations[1].Channels[0];
        foreach (var time in (float[])[0, 0.3f, 1.1f, 2.5f])
            Assert.True(MathF.Abs(Quaternion.Dot(whole.Sample(time + 1.5f), rest.Sample(time))) > 0.99999f, $"at {time} s");
        Assert.Contains(model.Notes, note => note.Kind == ModelNoteKind.Warning && note.Message.Contains("'Walk'"));
        Assert.Empty(Import(Showcase, new() { ImportAnimations = false }).Animations);
    }

    [Fact]
    public void A_cooked_model_keeps_what_the_import_gave_it()
    {
        var source = Import(Showcase, new() { ImportCameras = true, ImportLights = true, Collider = ModelCollider.Box });
        using var file = new MemoryStream();
        NativeAssetFile.Write(file, new ModelAsset(source));
        file.Position = 0;

        var model = ((ModelAsset)NativeAssetFile.Read(file)).Model;

        Assert.Equal((source.Variants, source.Cameras, source.Lights, source.Notes), (model.Variants, model.Cameras, model.Lights, model.Notes),
            (a, b) => a.Item1.SequenceEqual(b.Item1) && a.Item2.SequenceEqual(b.Item2) && a.Item3.SequenceEqual(b.Item3) && a.Item4.SequenceEqual(b.Item4));
        Assert.Equal(ModelCollider.Box, model.Settings!.Collider);
        Assert.Equal("Brass", MaterialOf(model, "Clear coat", "Brass").Name);
        Assert.Equal(Part(source, "Vertex colors").Data.Vertices.Select(vertex => vertex.Color), Part(model, "Vertex colors").Data.Vertices.Select(vertex => vertex.Color));
        file.Position = 0;
        Assert.Equal(source.Notes, NativeAssetFile.ReadModelNotes(file));
    }

    [Fact]
    public void The_report_measures_the_model_and_warns_about_its_unit()
    {
        var report = ModelReport.Read(Showcase);
        Assert.Equal((6786, 9, 7, 9), (report.Triangles, report.Nodes, report.Meshes.Length, report.Materials.Length));
        Assert.Equal((64, 64), (Assert.Single(report.Textures).Width, report.Textures[0].Height));
        // 64 x 64 of BC7 and its smaller levels.
        Assert.InRange(report.TextureBytes, 4096 * 4 / 3, 5600);
        Assert.Equal(9.375f, report.Size.X, 1e-3f);
        Assert.True(report.Meshes[0].VertexColors);
        Assert.DoesNotContain(report.Notes, note => note.Kind == ModelNoteKind.Warning);

        var large = Write("large.gltf", document =>
        {
            foreach (var node in document["nodes"]!.AsArray()) node!["scale"] = new JsonArray(300, 300, 300);
        });
        Assert.Contains(ModelReport.Read(large).Notes, note => note.Kind == ModelNoteKind.Warning && note.Message.Contains("unit mistake"));
        Assert.DoesNotContain(ModelReport.Read(large, new() { Unit = ModelUnit.Centimeters }).Notes, note => note.Message.Contains("unit mistake"));
    }

    [Fact]
    public void A_missing_texture_is_in_the_report_and_stops_the_import()
    {
        var path = Write("missing.gltf", document =>
        {
            var image = document["images"]![0]!.AsObject();
            image.Remove("bufferView");
            image.Remove("mimeType");
            image["uri"] = "textures/lost%20label.png";
        });

        var report = ModelReport.Read(path);

        Assert.Equal(["textures/lost label.png"], report.MissingFiles);
        Assert.Contains(report.Notes, note => note.Kind == ModelNoteKind.Warning && note.Message.Contains("lost label.png"));
        Assert.ThrowsAny<IOException>(() => _assets.ImportFile(path, "Models"));
        Assert.Empty(_assets.ListModels());
    }

    [Fact]
    public async Task The_editor_tools_report_a_file_import_it_with_settings_and_change_them()
    {
        var outside = await Call("asset_model_report", new { source = Showcase, settings = new { scale = 2 } });
        Assert.Equal(18.75f, outside.GetProperty("size").GetProperty("x").GetSingle(), 1e-3f);
        Assert.Empty(_assets.ListModels());

        await Call("asset_import_file", new { source = Showcase, folder = "Models", settings = new { importLights = true, collider = "Box" } });
        Assert.Equal((true, ModelCollider.Box), (_assets.ImportSettings(Key).Model!.ImportLights, _assets.ImportSettings(Key).Model!.Collider));

        var changed = await Call("asset_model_configure", new { asset = Key, settings = new { scale = 0.5, collider = (string?)null, clips = new[] { new { name = "Quarter", source = "Turn", end = 1 } } } });
        Assert.Equal(4.6875f, changed.GetProperty("report").GetProperty("size").GetProperty("x").GetSingle(), 1e-3f);
        Assert.Equal("Turn", changed.GetProperty("report").GetProperty("sourceClips")[0].GetProperty("name").GetString());
        var settings = _assets.ImportSettings(Key).Model!;
        Assert.Equal((0.5f, true, ModelCollider.None), (settings.Scale, settings.ImportLights, settings.Collider));
        Assert.Equal(("Quarter", 1f), (_assets.Read(Key).Animations[0].Name, _assets.Read(Key).Animations[0].Duration));

        await Assert.ThrowsAsync<ArgumentException>(() => Call("asset_model_configure", new { asset = Key, settings = new { size = 2 } }));
        await Assert.ThrowsAsync<ArgumentException>(() => Call("asset_model_configure", new { asset = Key, settings = new { scale = 0 } }));
        Assert.Equal(0.5f, _assets.ImportSettings(Key).Model!.Scale);
    }

    [Fact]
    public void Changing_the_settings_of_a_model_recooks_only_that_model()
    {
        _assets.ImportFile(Showcase, "Models");
        var other = _assets.ImportFile(GltfImporterTests.PyramidPath(), "Models");
        _assets.Read(other);
        var before = Cooked();

        _assets.SetImportSettings(Key, _assets.ImportSettings(Key) with { Model = new() { Scale = 3 } });

        Assert.Equal(28.125f, ModelReport.Create(_assets.Read(Key)).Size.X, 1e-2f);
        Assert.Single(Cooked().Except(before));

        string[] Cooked() => Directory.GetFiles(Path.Combine(_project.PathOnDisk, "Library", "Assets"), "*", SearchOption.AllDirectories);
    }

    [Fact]
    public void A_model_added_to_a_scene_gets_the_components_its_settings_ask_for()
    {
        _assets.ImportFile(Showcase, "Models", model: new()
        {
            Collider = ModelCollider.Box, ImportCameras = true, ImportLights = true, Clips = [new("Turn", RootMotion: true)], RootBone = "Vertex colors",
        });
        var scene = new Scene();

        var model = _assets.Instantiate(scene, Key, null);

        var ball = model.Children.First(node => node.Name == "Sheen");
        Assert.Equal((BodyShape.Box, BodyMotion.Static), (ball.Components!.Body!.Shape, ball.Components.Body.Motion));
        Assert.Equal(Vector3.One, ball.Components.Body.BoxSize, (a, b) => Vector3.Distance(a, b) < 0.02f);
        Assert.Equal(0.7f, model.Children.First(node => node.Name == "Shot").Components!.Camera!.FieldOfView);
        Assert.Equal(120, model.Children.First(node => node.Name == "Key light").Components!.SpotLight!.Intensity);
        Assert.Equal((RootMotionMode.Node, "Vertex colors"), (model.Components!.Animator!.RootMotion, model.Components.Animator.RootBone));
    }

    [Fact]
    public async Task A_reimport_keeps_the_scene_and_a_lost_part_is_a_problem_that_does_not_stop_play()
    {
        _assets.ImportFile(Showcase, "Models", model: new() { ImportAnimations = false });
        _project.Edit("Main", null, scene =>
        {
            var model = _assets.Instantiate(scene, Key, null);
            model.Name = "My model";
            model.Children[2].Transform.Position = new(0, 9, 0);
            model.Children[2].MeshRenderer!.Overrides = new() { Roughness = 0.9f };
            return model.Id;
        });

        _assets.SetImportSettings(Key, _assets.ImportSettings(Key) with { Model = new() { ImportAnimations = false, Scale = 2 } });
        var kept = _project.Load("Main").Scene.Root.Children.Single(node => node.Name == "My model").Children[2];
        Assert.Equal((new Vector3(0, 9, 0), 0.9f, $"glb:{Key}#2"), (kept.Transform.Position, kept.Components!.MeshRenderer!.Overrides!.Roughness!.Value, kept.Components.MeshRenderer.Mesh));
        Assert.DoesNotContain(await Problems(), problem => problem.GetProperty("message").GetString()!.Contains("part"));

        await Call("asset_model_configure", new { asset = Key, settings = new { hierarchy = "Merge" } });
        var lost = (await Problems()).Where(problem => problem.GetProperty("message").GetString()!.Contains("no longer has the part")).ToArray();
        Assert.NotEmpty(lost);
        Assert.All(lost, problem => Assert.False(problem.GetProperty("blocksPlay").GetBoolean()));
    }

    [Fact]
    public void Merging_a_model_with_one_root_names_no_part_as_before()
    {
        var path = Write("rooted.gltf", document =>
        {
            var nodes = document["nodes"]!.AsArray();
            var roots = document["scenes"]![0]!["nodes"]!.DeepClone();
            nodes.Add(new JsonObject { ["name"] = "Root", ["children"] = roots });
            document["scenes"]![0]!["nodes"] = new JsonArray(nodes.Count - 1);
        });
        var kept = Keys(new() { ImportAnimations = false });

        Assert.Empty(Keys(new() { ImportAnimations = false, Hierarchy = ModelHierarchyMode.Merge }).Intersect(kept));
        // The clip keeps the nodes, and with them their names.
        Assert.Equal(kept, Keys(new() { Hierarchy = ModelHierarchyMode.Merge }));

        List<string> Keys(ModelImportSettings settings)
        {
            var keys = new List<string>();
            ModelHierarchy.CreateHierarchy(Import(path, settings), "rooted.gltf", (key, _) => keys.Add(key));
            return keys;
        }
    }

    [PhysXFact]
    public void A_body_whose_model_part_is_gone_does_not_stop_the_scene()
    {
        using var world = new PhysicsWorld();
        var node = new Node("Rock") { Components = new() { MeshRenderer = new() { Mesh = "glb:rock.glb#0/3" }, Body = new() { Shape = BodyShape.ConvexMesh, Motion = BodyMotion.Static } } };

        var body = PhysicsAuthoring.CreateBody(world, node, node.Components!.Body!, _ => null);

        Assert.Empty(body.Colliders);
        // Without a mesh at all the settings are wrong, which still says so.
        node.Components = node.Components with { MeshRenderer = null };
        Assert.Throws<InvalidOperationException>(() => PhysicsAuthoring.CreateBody(world, node, node.Components!.Body!, _ => null));
    }

    // The first bytes of each format, which is all that SharpGLTF looks at.
    [Theory]
    [InlineData("EXT_texture_webp", "image/webp", "UklGRgAAAABXRUJQ")]
    [InlineData("KHR_texture_basisu", "image/ktx2", "q0tUWCAyMLsNChoK")]
    [InlineData("MSFT_texture_dds", "image/vnd-ms.dds", "RERTIHwAAAAHEAAA")]
    [InlineData("EXT_texture_avif", "image/avif", "AAAAIGZ0eXBhdmlm")]
    public void A_texture_with_a_second_format_imports_with_its_PNG(string extension, string type, string data)
    {
        var plain = Import(Showcase);
        var path = Write("webp.gltf", document =>
        {
            var images = document["images"]!.AsArray();
            images.Add(new JsonObject { ["name"] = "other", ["mimeType"] = type, ["uri"] = $"data:{type};base64,{data}" });
            foreach (var texture in document["textures"]!.AsArray())
                texture!["extensions"] = new JsonObject { [extension] = new JsonObject { ["source"] = images.Count - 1 } };
            document["extensionsUsed"]!.AsArray().Add(extension);
        });

        var model = Import(path);

        Assert.Equal(plain.Materials.Select(material => material.BaseColorImage), model.Materials.Select(material => material.BaseColorImage));
        // Nothing is lost with a format that is read, or for which the PNG stands in.
        Assert.Equal(extension is "MSFT_texture_dds" or "EXT_texture_avif", model.Notes.Any(note => note.Kind == ModelNoteKind.Warning && note.Message.Contains(extension)));
        // The game loads the images cooked, which decodes them all.
        _assets.ImportFile(path, "Models");
        Assert.Equal(model.Images.Count, _assets.Read("Models/webp.gltf").Images.Count);
    }

    [Theory]
    [InlineData("MSFT_texture_dds", "image/vnd-ms.dds", "RERTIHwAAAAHEAAA")]
    [InlineData("EXT_texture_avif", "image/avif", "AAAAIGZ0eXBhdmlm")]
    public void A_texture_only_in_a_format_that_is_not_read_leaves_its_materials_without_it(string extension, string type, string data)
    {
        var path = Write("unread.gltf", document =>
        {
            document["images"] = new JsonArray(new JsonObject { ["name"] = "other", ["mimeType"] = type, ["uri"] = $"data:{type};base64,{data}" });
            foreach (var texture in document["textures"]!.AsArray())
            {
                texture!.AsObject().Remove("source");
                texture["extensions"] = new JsonObject { [extension] = new JsonObject { ["source"] = 0 } };
            }
            document["extensionsUsed"]!.AsArray().Add(extension);
        });

        _assets.ImportFile(path, "Models");
        var model = _assets.Read("Models/unread.gltf");

        Assert.All(model.Materials, material => Assert.Equal(-1, material.BaseColorImage));
        Assert.Contains(_assets.ReportModel("Models/unread.gltf").Notes, note => note.Kind == ModelNoteKind.Warning && note.Message.Contains($"has only an image in {extension}"));
    }

    [Fact]
    public void A_model_can_come_with_one_body_of_convex_pieces()
    {
        _assets.ImportFile(Showcase, "Models", model: new() { Collider = ModelCollider.ConvexPieces, OneBody = true, ImportAnimations = false });
        var report = _assets.ReportModel(Key);

        var model = _assets.Instantiate(new Scene(), Key, null);

        Assert.Equal((BodyShape.None, BodyMotion.Static), (model.Components!.Body!.Shape, model.Components.Body.Motion));
        var parts = CompoundShapes.Of(model).ToArray();
        Assert.All(parts, part => Assert.Equal(BodyShape.ConvexPieces, part.Settings.Shape));
        Assert.Equal(new ColliderReport(ModelCollider.ConvexPieces, parts.Length, true), report.Colliders);
        Assert.Equal(7, parts.Length);
    }

    [Fact]
    public void A_replacement_that_went_missing_does_not_keep_other_settings_from_being_saved()
    {
        _assets.WriteMaterial("Models/red.material.json", new SurfaceSettings(), overwrite: false);
        _assets.ImportFile(Showcase, "Models", model: new() { MaterialRemap = new() { ["Car paint"] = "Models/red.material.json" } });
        File.Delete(Path.Combine(_project.Assets, "Models", "red.material.json"));
        var settings = _assets.ImportSettings(Key);

        _assets.SetImportSettings(Key, settings with { Model = settings.Model! with { Scale = 2 } });

        Assert.Equal(2, _assets.ImportSettings(Key).Model!.Scale);
    }

    [Fact]
    public async Task Import_warnings_are_in_the_problems_list()
    {
        _assets.ImportFile(Write("instanced.gltf", document => document["extensionsUsed"]!.AsArray().Add("EXT_mesh_gpu_instancing")), "Models");

        var problem = Assert.Single(await Problems(), problem => problem.TryGetProperty("asset", out var asset) && asset.GetString() == "Models/instanced.gltf");

        Assert.Equal("Warning", problem.GetProperty("level").GetString());
        Assert.Contains("EXT_mesh_gpu_instancing", problem.GetProperty("message").GetString());
    }

    private async Task<JsonElement[]> Problems() => [.. (await Call("problems_list", new { })).GetProperty("problems").EnumerateArray()];

    [Fact]
    public void A_replacement_material_follows_its_file_when_it_moves()
    {
        _assets.NewFolder("", "Paint");
        _assets.WriteMaterial("Paint/red.material.json", new SurfaceSettings { BaseColor = new(1, 0, 0, 1) }, overwrite: false);
        _assets.WriteMaterial("Models/Velvet.material.json", new SurfaceSettings(), overwrite: false);
        _assets.ImportFile(Showcase, "Models", model: new()
        {
            Materials = ModelMaterials.UseExisting, MaterialRemap = new() { ["Car paint"] = "Paint/red.material.json" },
        });
        Assert.Equal(("Paint/red.material.json", "Models/Velvet.material.json", null), (
            MaterialOf(_assets.Read(Key), "Clear coat").Asset, MaterialOf(_assets.Read(Key), "Sheen").Asset, MaterialOf(_assets.Read(Key), "Transmission").Asset));
        Assert.Contains(Key, string.Join('\n', _assets.ReferencesTo("Paint/red.material.json")));

        _assets.MoveAsset("Paint/red.material.json", "Paint/crimson.material.json");

        Assert.Equal("Paint/crimson.material.json", MaterialOf(_assets.Read(Key), "Clear coat").Asset);
        Assert.Empty(_assets.MissingReferences());
        File.Delete(Path.Combine(_project.Assets, "Paint", "crimson.material.json"));
        Assert.Contains(_assets.MissingReferences(), missing => missing.Document.EndsWith(Key, StringComparison.Ordinal));
        Assert.Throws<FileNotFoundException>(() => _assets.SetImportSettings(Key, _assets.ImportSettings(Key) with { Model = new() { MaterialRemap = new() { ["Lamp"] = "none.material.json" } } }));
    }

    [Fact]
    public void A_behaviour_reads_a_report_and_switches_the_variant_and_the_vertex_colors()
    {
        _assets.ImportFile(Showcase, "Models");
        var scene = new Scene();
        var model = _assets.Instantiate(scene, Key, null);
        var materials = new Dictionary<string, Material>(StringComparer.Ordinal);
        var app = new AppServices(null!, scene, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!, null!)
        {
            ModelReader = key => _assets.Read(key),
            KeyMaterial = key => materials.TryGetValue(key, out var known) ? known : materials[key] = new(null!, null, Vector4.One, default),
        };
        using var scripts = new ScriptSession(scene, null!, app, null);

        var script = scripts.Add(model, new VariantSwitch());

        Assert.Equal((6786, 2), (script.Report!.Triangles, script.Variants.Count));
        var coat = model.Children.First(node => node.Name == "Clear coat");
        Assert.Equal($"glb:{Key}#2~Brass", coat.Components!.MeshRenderer!.Material);
        Assert.Same(materials[$"glb:{Key}#2~Brass"], coat.MeshRenderer!.Material);
        Assert.False(coat.MeshRenderer.Material!.VertexColors);
        // The scene file keeps it.
        Assert.Contains("#2~Brass", SceneSerializer.Save(scene));

        // Parts that show another material keep it: a Surface component, or one a script set.
        var (surface, own) = (model.Children.First(node => node.Name == "Clear coat"), new Material(null!, null, Vector4.One, default));
        surface.Components = surface.Components! with { Surface = new() };
        app.SetModelVariant(model, "Midnight");
        Assert.Equal($"glb:{Key}#2~Brass", surface.Components.MeshRenderer!.Material);
        surface.Components = surface.Components with { Surface = null };
        surface.MeshRenderer!.Material = own;
        app.SetModelVariant(model, "Midnight");
        Assert.Same(own, surface.MeshRenderer.Material);
        surface.MeshRenderer.Material = materials[$"glb:{Key}#2~Brass"];

        scripts.Update(new Time());
        Assert.Equal(($"glb:{Key}#2", (string?)null), (coat.Components.MeshRenderer.Material, script.App.GetModelVariant(model)));
        Assert.Throws<ArgumentException>(() => script.App.SetModelVariant(model, "Chrome"));
    }

    private sealed class VariantSwitch : Behaviour
    {
        public ModelReport? Report { get; private set; }
        public IReadOnlyList<string> Variants { get; private set; } = [];

        public override void Start()
        {
            Report = App.GetModelReport(Key);
            Variants = App.GetModelVariants(Node);
            App.SetModelVariant(Node, "Brass");
            Node.Children[2].MeshRenderer!.Material!.VertexColors = false;
        }

        public override void Update(Time time) => App.SetModelVariant(Node, null);
    }

    [Fact]
    public async Task The_variant_of_a_model_in_a_scene_changes_from_the_command_line()
    {
        _assets.ImportFile(Showcase, "Models");
        var id = Guid.Empty;
        _project.Edit("Main", null, scene => id = _assets.Instantiate(scene, Key, null).Id);

        await Call("model_variant", new { scene = "Main", nodeId = id, variant = "Midnight" });

        var node = SceneEditing.Find(_project.Load("Main").Scene, id);
        Assert.Equal($"glb:{Key}#2~Midnight", node.Children[2].Components!.MeshRenderer!.Material);
        Assert.Equal($"glb:{Key}#2", node.Children[2].Components!.MeshRenderer!.Mesh);
    }

    [Fact]
    public void Vertex_colors_reach_the_draw_only_while_the_material_has_them_on()
    {
        var material = new Material(null!, null, Vector4.One, default);
        var on = Renderer.Mapping(material, 0).Triplanar.W;
        material.VertexColors = false;

        Assert.Equal((0f, 1f), (on, Renderer.Mapping(material, 0).Triplanar.W));
        // The browser packs the same switch from the settings.
        Assert.Equal(1, ShadingConstants.Mapping(new() { VertexColors = false }, 0).Triplanar.W);
        var settings = ProjectAssets.ParseMaterial(JsonNode.Parse("""{"vertexColors":false}""")!.AsObject());
        Assert.False(settings.VertexColors);
        Assert.False(ProjectAssets.DescribeMaterial(settings)["vertexColors"]!.GetValue<bool>());
    }
}
