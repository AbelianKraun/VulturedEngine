using System.Numerics;
using StbImageSharp;

namespace Vultured.Tests;

/// <summary>Models and scenes written as glTF: a valid file that imports back with the same data and the same picture.</summary>
public sealed class GltfExportTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("vultured gltf export ");
    private readonly List<IDisposable> _open = [];

    public void Dispose()
    {
        foreach (var item in _open) item.Dispose();
        _folder.Delete(recursive: true);
    }

    private static string Showcase => Path.Combine(Path.GetDirectoryName(GltfImporterTests.PyramidPath())!, "AssetFormats", "materials.gltf");

    private ImportedModel Back(GltfExport export)
    {
        GltfValidator.Check(export);
        return GltfImporter.Import(export.Save(Path.Combine(_folder.FullName, "model" + (export.Container == GltfContainer.Glb ? ".glb" : ".gltf")))[0]);
    }

    private AppServices Run(Scene scene, Dictionary<string, byte[]>? files = null, Func<string, ImportedModel>? models = null, Func<string, NativeAsset>? assets = null)
    {
        var runtime = new SceneRuntime(null!, scene, null, new()
        {
            OpenAsset = key => new MemoryStream(files?.GetValueOrDefault(key) ?? throw new FileNotFoundException(key), writable: false), ReadModel = models, LoadImported = assets,
            Saves = new(new SaveGames(new FileSaveStorage(Path.Combine(_folder.FullName, "saves")))),
        }, isolatedWidgets: true, sharedScripts: null);
        _open.Add(runtime);
        return runtime.App;
    }

    private static Node Draw(Node parent, string name, Mesh mesh, NodeComponents components)
    {
        var node = parent.Add(new Node(name) { Components = components });
        node.AddMeshRenderer().Mesh = mesh;
        return node;
    }

    private static IEnumerable<Node> Below(Node node) => node.Children.SelectMany(child => Below(child).Prepend(child));

    /// <summary>A texture whose quarters differ, so that a flipped, turned or shifted one shows.</summary>
    private static byte[] Quarters(int size = 32, byte alpha = 255)
    {
        var pixels = new byte[size * size * 4];
        for (var i = 0; i < size * size; i++)
        {
            var (right, low) = (i % size >= size / 2, i / size >= size / 2);
            ((ReadOnlySpan<byte>)[(byte)(right ? 230 : 40), (byte)(low ? 200 : 60), (byte)(right && low ? 20 : 150), alpha]).CopyTo(pixels.AsSpan(i * 4));
        }
        using var output = new MemoryStream();
        PngEncoder.Write(output, size, size, pixels);
        return output.ToArray();
    }

    [Theory]
    [InlineData(GltfContainer.Glb, true)]
    [InlineData(GltfContainer.Glb, false)]
    [InlineData(GltfContainer.Gltf, true)]
    [InlineData(GltfContainer.Gltf, false)]
    public void The_material_showcase_survives_a_round_trip(GltfContainer container, bool embed)
    {
        var model = GltfImporter.Import(Showcase);

        var export = GltfWriter.Write(model, new() { Container = container, EmbedTextures = embed });
        var back = Back(export);

        Assert.Equal(embed ? 0 : model.Images.Count, export.Files.Keys.Count(file => !file.EndsWith(".bin")));
        Assert.Equal(model.Nodes.Select(node => (node.Name, node.Translation, node.Scale, node.Mesh, node.Camera, node.Light)),
            back.Nodes.Select(node => (node.Name, node.Translation, node.Scale, node.Mesh, node.Camera, node.Light)));
        Assert.Equal(model.Variants, back.Variants);
        Assert.Equal(model.Cameras, back.Cameras);
        Assert.Equal(model.Lights, back.Lights);
        Assert.Equal(model.Images.Select(image => Convert.ToHexString(image.Content)), back.Images.Select(image => Convert.ToHexString(image.Content)));
        for (var index = 0; index < model.Materials.Count; index++) SameMaterial(model.Materials[index], back.Materials[index]);
        foreach (var (before, after) in model.Meshes.Zip(back.Meshes))
            foreach (var (one, other) in before.Primitives.Zip(after.Primitives))
            {
                SameMesh(one.Data, other.Data);
                Assert.Equal((one.Material, string.Join(",", one.VariantMaterials)), (other.Material, string.Join(",", other.VariantMaterials)));
            }
    }

    private static void SameMaterial(ImportedMaterial before, ImportedMaterial after)
    {
        Assert.Equal((before.Name, before.BaseColorImage, before.NormalImage, before.MetallicRoughnessImage, before.OcclusionImage, before.EmissiveImage, before.AlphaMode),
            (after.Name, after.BaseColorImage, after.NormalImage, after.MetallicRoughnessImage, after.OcclusionImage, after.EmissiveImage, after.AlphaMode));
        Assert.True(Vector4.Distance(before.BaseColor, after.BaseColor) < 1e-5f);
        Assert.Equal(before.Metallic ?? 0, after.Metallic ?? 0, 1e-5f);
        Assert.Equal(before.Roughness ?? 0.6f, after.Roughness ?? 0.6f, 1e-5f);
        Assert.True(Vector3.Distance(before.EmissiveColor ?? default, after.EmissiveColor ?? default) < 1e-4f);
        Assert.Equal(before.Layers, after.Layers);
        Assert.Equal(before.LayerMaps ?? new(-1, -1, -1, -1, -1, -1, -1, -1, -1, -1), after.LayerMaps ?? new(-1, -1, -1, -1, -1, -1, -1, -1, -1, -1));
        Assert.Equal((before.Uv, before.NormalUv, before.Sampling, before.NormalStrength), (after.Uv, after.NormalUv, after.Sampling, after.NormalStrength));
    }

    private static void SameMesh(MeshData before, MeshData after)
    {
        Assert.Equal(before.Indices, after.Indices);
        Assert.Equal(before.Vertices.Count, after.Vertices.Count);
        Assert.Equal(before.LightmapUvs, after.LightmapUvs);
        for (var i = 0; i < before.Vertices.Count; i++)
        {
            var (one, other) = (before.Vertices[i], after.Vertices[i]);
            Assert.Equal((one.Position, one.TexCoord, one.Color), (other.Position, other.TexCoord, other.Color));
            Assert.True(Vector3.Distance(one.Normal, other.Normal) < 1e-3f && Vector4.Distance(one.Tangent, other.Tangent) < 1e-3f, $"vertex {i}");
        }
    }

    [Fact]
    public void Materials_keep_their_layers_normal_scale_and_sampling()
    {
        var layers = new MaterialLayers
        {
            ClearCoat = 0.7f, ClearCoatRoughness = 0.2f, SheenColor = new(0.3f, 0.2f, 0.1f), SheenRoughness = 0.4f, Anisotropy = 0.5f, AnisotropyRotation = 0.3f,
            Iridescence = 0.6f, IridescenceIndexOfRefraction = 1.4f, IridescenceThicknessMinimum = 120, IridescenceThicknessMaximum = 410, IndexOfRefraction = 1.7f, DoubleSided = true,
        };
        var material = new ImportedMaterial("Everything", new(0.5f, 0.6f, 0.7f, 0.8f), 0, 0, 0, 0, 0, 0.3f, 0.4f, 0.5f, new(5, 2, 1), AlphaMode.Mask, 0.35f)
        {
            Layers = layers, LayerMaps = new(0, 0, 0, 0, 0, 0, -1, -1, 0, 0), NormalStrength = 0.4f,
            Uv = new() { Tiling = new(3, -2), Offset = new(0.25f, 0.5f), Rotation = 0.7f }, NormalUv = new() { Tiling = new(8, 8) },
            Sampling = new(TextureFilter.Point, TextureWrap.Mirror, Mipmaps: false),
        };
        var model = new ImportedModel("Materials", [new("Cube", default, Quaternion.Identity, Vector3.One, -1, [], 0, -1)], [0],
            [new("Cube", [new(MeshData.Cube(), 0)])], [material], [new("quarters", Quarters())], [], []);

        SameMaterial(material, Back(GltfWriter.Write(model)).Materials[0]);
    }

    /// <summary>A strip on two bones that bends, and a cube that swells, written by hand.</summary>
    private static ImportedModel Creature()
    {
        var strip = new MeshData();
        for (var row = 0; row <= 4; row++)
            foreach (var x in new[] { -0.5f, 0.5f })
            {
                strip.Vertices.Add(new(new(x, row * 0.5f, 0), Vector3.UnitZ, new(x + 0.5f, row / 4f), new(1, 0, 0, 1)));
                strip.SkinWeights.Add(new(0, 1, 0, 0, new(1 - row / 4f, row / 4f, 0, 0)));
            }
        for (uint row = 0; row < 4; row++) strip.Indices.AddRange([row * 2, row * 2 + 1, row * 2 + 2, row * 2 + 1, row * 2 + 3, row * 2 + 2]);
        var cube = MeshData.Cube();
        var swell = new ImportedMorphTarget([.. cube.Vertices.Select(vertex => vertex.Normal * 0.5f)], [], []);
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1);
        return new("Creature",
            [
                new("Body", default, Quaternion.Identity, Vector3.One, -1, [], 0, 0),
                new("Hip", default, Quaternion.Identity, Vector3.One, -1, [2], -1, -1),
                new("Knee", new(0, 1, 0), Quaternion.Identity, Vector3.One, 1, [], -1, -1),
                new("Balloon", new(2, 0, 0), Quaternion.Identity, Vector3.One, -1, [], 1, -1) { MorphWeights = [0.25f] },
            ], [0, 1, 3],
            [new("Body", [new(strip, 0)]), new("Balloon", [new(cube, 0) { MorphTargets = [swell] }])],
            [new("Skin", new(0.8f, 0.5f, 0.4f, 1), -1, -1, -1, -1, -1, 0, 0.5f, null, null, AlphaMode.Opaque, 0.5f)], [],
            [new("Bones", [1, 2], [Matrix4x4.Identity, Matrix4x4.CreateTranslation(0, -1, 0)])],
            [
                new("Bend",
                [
                    new RotationChannel(2, AnimationInterpolation.Linear, [0, 1], [Quaternion.Identity, turn]),
                    new VectorChannel(1, AnimationPath.Translation, AnimationInterpolation.Step, [0, 0.5f], [default, new(0, 0.2f, 0)]),
                    new MorphWeightChannel(3, AnimationInterpolation.Linear, [0, 1], [[0], [1]]),
                ]),
            ]);
    }

    [Fact]
    public void Skins_clips_and_morph_targets_bend_the_same_way_afterwards()
    {
        var model = Creature();

        var back = Back(GltfWriter.Write(model));

        SamePose(model, back);
        Assert.Equal(model.Meshes[1].Primitives[0].MorphTargets[0].Positions, back.Meshes[1].Primitives[0].MorphTargets[0].Positions);
        Assert.Equal([0.25f], back.Nodes[3].MorphWeights);
    }

    private static void SamePose(ImportedModel before, ImportedModel after)
    {
        foreach (var time in new[] { 0f, 0.3f, 0.8f })
        {
            var (one, other) = (new Matrix4x4[2], new Matrix4x4[2]);
            new Skeleton(before, 0).Evaluate(before.Animations[0], time, one, loop: false);
            new Skeleton(after, 0).Evaluate(after.Animations[0], time, other, loop: false);
            for (var joint = 0; joint < 2; joint++)
                Assert.True(Vector3.Distance(Vector3.Transform(new(0.5f, 2, 0), one[joint]), Vector3.Transform(new(0.5f, 2, 0), other[joint])) < 1e-4f, $"joint {joint} at {time}");
        }
    }

    [Fact]
    public void A_skinned_model_in_a_scene_exports_with_its_bones_and_clips_and_each_copy_shares_the_mesh()
    {
        var model = Creature();
        var scene = new Scene();
        foreach (var x in new[] { 0, 5 }) scene.Root.Add(ModelHierarchy.CreateHierarchy(model, "Models/creature.glb")).Transform.Position = new(x, 0, 0);

        var export = Run(scene, models: _ => model).ExportSceneGltf();
        var back = Back(export);

        Assert.Equal((2, 2, 2, 2), (export.Report.Skins, export.Report.Animations, export.Report.Meshes, back.Animations.Select(clip => clip.Name).Distinct().Count()));
        Assert.All(back.Skins, skin => Assert.Equal(["Hip", "Knee"], skin.Joints.Select(joint => back.Nodes[joint].Name)));
        Assert.NotEqual(back.Skins[0].Joints, back.Skins[1].Joints);
        SamePose(model, back);
    }

    [Fact]
    public void Bones_left_out_of_the_export_leave_the_mesh_in_its_bind_pose_with_a_warning()
    {
        var model = Creature();
        var scene = new Scene();
        var group = scene.Root.Add(ModelHierarchy.CreateHierarchy(model, "Models/creature.glb"));

        var export = Run(scene, models: _ => model).ExportGltf(group.Children[0]);

        GltfValidator.Check(export);
        Assert.Equal((0, 1), (export.Report.Skins, export.Report.Meshes));
        Assert.Contains(export.Report.Notes, note => note.Kind == ModelNoteKind.Warning && note.Message.Contains("skeleton"));
    }

    // ---- A scene ---------------------------------------------------------------------------------------------

    /// <summary>Painted, tinted, tiled and nested objects with two lights and a camera, and what a script changed.</summary>
    private (AppServices App, Scene Scene, Dictionary<string, byte[]> Files) Diorama()
    {
        var scene = new Scene();
        var files = new Dictionary<string, byte[]> { ["Textures/quarters.png"] = Quarters() };
        var app = Run(scene, files);
        var ground = Add("Ground", MeshData.Plane(), default, new() { Roughness = 0.9f, Albedo = "Textures/quarters.png", UvTiling = new(3, 2), UvOffset = new(0.1f, 0.2f), UvRotation = 0.4f });
        ground.Transform.Scale = new(8, 1, 8);
        var tower = Add("Tower", MeshData.Cube(), new(-1.5f, 0.75f, 0), new() { BaseColor = new(0.9f, 0.3f, 0.2f, 1), Metallic = 0.4f });
        tower.Transform.Rotation = Quaternion.CreateFromYawPitchRoll(0.6f, 0, 0);
        tower.Transform.Scale = new(1, 1.5f, 1);
        var ball = Add("Ball", MeshData.Sphere(), new(0, 0.9f, 0), new() { Albedo = "Textures/quarters.png" }, tower);
        ball.Transform.Scale = new(0.7f);
        ball.MeshRenderer!.Overrides = new() { BaseColor = new(0.4f, 1, 0.6f, 1) };
        var painted = MeshData.Cylinder();
        for (var i = 0; i < painted.Vertices.Count; i++) painted.Vertices[i] = painted.Vertices[i] with { Color = new(painted.Vertices[i].TexCoord.X, 0.4f, 1 - painted.Vertices[i].TexCoord.X, 1) };
        Add("Painted", painted, new(1.4f, 0.5f, 0.6f), new() { EmissiveColor = new(0.05f, 0, 0.1f) });
        scene.Root.Add(new Node("Lamp") { Components = new() { PointLight = new() { Color = new(1, 0.8f, 0.5f), Intensity = 40, Range = 9 } } }).Transform.Position = new(1, 3, 2);
        scene.Root.Add(new Node("Eye") { Components = new() { Camera = new() { FieldOfView = 0.8f, Near = 0.2f, Far = 60 } } }).Transform.Position = new(0, 2, 6);
        return (app, scene, files);

        Node Add(string name, MeshData mesh, Vector3 position, SurfaceSettings surface, Node? parent = null)
        {
            var node = Draw(parent ?? scene.Root, name, app.CreateMesh(mesh), new() { Surface = surface });
            node.Transform.Position = position;
            return node;
        }
    }

    [Theory]
    [InlineData(GltfContainer.Glb, GltfTextureFormat.Keep)]
    [InlineData(GltfContainer.Gltf, GltfTextureFormat.Jpeg)]
    public void A_scene_imports_back_with_the_same_picture(GltfContainer container, GltfTextureFormat format)
    {
        var (app, scene, files) = Diorama();

        var export = app.ExportSceneGltf(new() { Container = container, TextureFormat = format, JpegQuality = 95 });
        var back = Back(export);

        var (before, after) = (Trace(Shapes(scene.Root, files)), Trace(Shapes(back)));
        Assert.True(before.Rgba.Chunk(4).Select(pixel => (pixel[0], pixel[1], pixel[2])).Distinct().Count() > 500, "the picture shows too little to compare");
        var result = Testing.ImageComparer.Compare(before, after, threshold: format == GltfTextureFormat.Jpeg ? 12 : 3, out _);
        // Rays that pass a quarter's border may fall on the other side of it.
        Assert.True(result.DifferingPixels < before.Width * before.Height * 0.005, $"{result.DifferingPixels} pixels differ, the most by {result.MaxChannelDifference}");
        Assert.Equal((1, 1, 1), (export.Report.Textures, export.Report.Cameras, export.Report.Lights));
        Assert.Equal((0.8f, 0.2f, 60f), (back.Cameras[0].FieldOfView, back.Cameras[0].Near, back.Cameras[0].Far));
        Assert.Equal((LightType.Point, 40f, 9f), (back.Lights[0].Type, back.Lights[0].Intensity, back.Lights[0].Range));
    }

    private sealed record Shape(MeshData Data, Matrix4x4 World, Vector4 Color, Vector3 Emission, ImageResult? Image, Matrix3x2 Uv);

    private static List<Shape> Shapes(Node root, Dictionary<string, byte[]> files) =>
        [.. Below(root).Where(node => node.MeshRenderer is not null).Select(node =>
        {
            var surface = node.Components!.Surface!;
            if (node.MeshRenderer!.Overrides is { } overrides) surface = overrides.Over(surface);
            return new Shape(node.MeshRenderer.Mesh!.Source!, node.WorldMatrix, surface.BaseColor, surface.EmissiveColor,
                surface.Albedo is { } key ? ImageResult.FromMemory(files[key], ColorComponents.RedGreenBlueAlpha) : null, surface.BaseUv.ToMatrix());
        })];

    private static List<Shape> Shapes(ImportedModel model)
    {
        var shapes = new List<Shape>();
        foreach (var root in model.Roots) Visit(root, Matrix4x4.Identity);
        return shapes;

        void Visit(int id, Matrix4x4 parent)
        {
            var node = model.Nodes[id];
            var world = Matrix4x4.CreateScale(node.Scale) * Matrix4x4.CreateFromQuaternion(node.Rotation) * Matrix4x4.CreateTranslation(node.Translation) * parent;
            if (node.Mesh >= 0)
                foreach (var primitive in model.Meshes[node.Mesh].Primitives)
                {
                    var material = model.Materials[primitive.Material];
                    shapes.Add(new(primitive.Data, world, material.BaseColor, material.EmissiveColor ?? default,
                        material.BaseColorImage < 0 ? null : ImageResult.FromMemory(model.Images[material.BaseColorImage].Content, ColorComponents.RedGreenBlueAlpha), material.Uv.ToMatrix()));
                }
            foreach (var child in node.Children) Visit(child, world);
        }
    }

    /// <summary>Rays from a fixed camera onto the triangles, lit by one sun.</summary>
    private static Testing.Picture Trace(List<Shape> shapes)
    {
        const int width = 160, height = 100;
        var pixels = new byte[width * height * 4];
        var eye = new Vector3(2.5f, 3.2f, 5);
        var forward = Vector3.Normalize(new Vector3(0, 0.6f, 0) - eye);
        var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitY));
        var up = Vector3.Cross(right, forward);
        for (var i = 0; i < width * height; i++)
        {
            var ray = Ray.Create(eye, forward + right * ((i % width + 0.5f) / width - 0.5f) * 1.2f + up * (0.5f - (i / width + 0.5f) / height) * 0.75f);
            var (nearest, color) = (float.PositiveInfinity, new Vector3(0.1f, 0.15f, 0.2f));
            foreach (var shape in shapes)
            {
                Matrix4x4.Invert(shape.World, out var inverse);
                if (!shape.Data.Raycast(ray.Transform(inverse), nearest, cullBackFaces: false, out var hit)) continue;
                nearest = hit.Distance;
                var normal = Vector3.Normalize(Vector3.TransformNormal(hit.Normal, Matrix4x4.Transpose(inverse)));
                var paint = Vector4.Zero;
                for (var corner = 0; corner < 3; corner++) paint += shape.Data.Vertices[(int)shape.Data.Indices[hit.Triangle * 3 + corner]].Color * hit.Barycentric[corner];
                var tone = (shape.Color * paint).AsVector3();
                if (shape.Image is { } image)
                {
                    var uv = Vector2.Transform(hit.TexCoord, shape.Uv);
                    var (x, y) = ((int)((uv.X - MathF.Floor(uv.X)) * image.Width) % image.Width, (int)((uv.Y - MathF.Floor(uv.Y)) * image.Height) % image.Height);
                    var at = (y * image.Width + x) * 4;
                    tone *= new Vector3(image.Data[at], image.Data[at + 1], image.Data[at + 2]) / 255;
                }
                color = tone * (0.25f + 0.75f * MathF.Max(0, Vector3.Dot(normal, Vector3.Normalize(new(0.4f, 1, 0.5f))))) + shape.Emission;
            }
            for (var channel = 0; channel < 3; channel++) pixels[i * 4 + channel] = (byte)MathF.Round(Math.Clamp(color[channel], 0, 1) * 255);
            pixels[i * 4 + 3] = 255;
        }
        return new(width, height, pixels);
    }

    [Fact]
    public void Copies_share_one_mesh_one_material_and_one_image()
    {
        var scene = new Scene();
        var app = Run(scene, new() { ["Textures/quarters.png"] = Quarters() });
        var mesh = app.CreateMesh(MeshData.Sphere());
        for (var i = 0; i < 12; i++)
            Draw(scene.Root, $"Ball {i}", mesh, new() { Surface = new() { Albedo = "Textures/quarters.png", BaseColor = i == 0 ? new(1, 0, 0, 1) : Vector4.One } })
                .Transform.Position = new(i, 0, 0);

        var export = app.ExportSceneGltf();

        var document = GltfValidator.Check(export);
        Assert.Equal((12, 2, 2, 1), (export.Report.Nodes, export.Report.Meshes, export.Report.Materials, export.Report.Textures));
        // The red ball has a material of its own, but no second copy of the vertices.
        Assert.Equal(MeshData.Sphere().Vertices.Count, export.Report.Vertices / 2);
        Assert.Equal(5, document.GetProperty("accessors").GetArrayLength());
    }

    [Fact]
    public void Scale_and_axes_turn_the_whole_model_and_its_lights()
    {
        var scene = new Scene();
        var app = Run(scene);
        scene.Root.Add(new Node("Lamp") { Components = new() { PointLight = new() { Intensity = 10, Range = 4 } } }).Transform.Position = new(1, 2, 3);

        var export = app.ExportSceneGltf(new() { Scale = 100, Axes = GltfAxes.ZUp });
        var back = Back(export);

        var root = back.Nodes[back.Roots[0]];
        var lamp = Vector3.Transform(back.Nodes[root.Children[0]].Translation * root.Scale, root.Rotation);
        // Up is +Z and forward, which was -Z, is +Y.
        Assert.True(Vector3.Distance(new(100, -300, 200), lamp) < 0.01f, lamp.ToString());
        Assert.Equal((100_000f, 400f), (back.Lights[0].Intensity, back.Lights[0].Range));
    }

    [Fact]
    public void A_nested_node_exports_where_it_stands_or_at_the_origin()
    {
        var (app, scene, _) = Diorama();
        var ball = Below(scene.Root).First(node => node.Name == "Ball");

        var there = Back(app.ExportGltf(ball)).Nodes[0];
        var here = Back(app.ExportGltf(ball, new() { AtOrigin = true })).Nodes[0];

        Assert.True(Vector3.Distance(ball.WorldMatrix.Translation, there.Translation) < 1e-4f);
        Assert.Equal(Vector3.Zero, here.Translation);
        Assert.True(Vector3.Distance(new(0.7f, 1.05f, 0.7f), here.Scale) < 1e-4f, here.Scale.ToString());
    }

    [Fact]
    public void Hidden_nodes_stay_out_unless_asked_for_and_nothing_visible_is_an_error()
    {
        var (app, scene, _) = Diorama();
        var tower = Below(scene.Root).First(node => node.Name == "Tower");
        tower.Visible = false;

        Assert.DoesNotContain(Back(app.ExportSceneGltf()).Nodes, node => node.Name is "Tower" or "Ball");
        Assert.Contains(Back(app.ExportSceneGltf(new() { IncludeHidden = true })).Nodes, node => node.Name == "Ball");
        Assert.Contains("nothing to export", Assert.Throws<ArgumentException>(() => app.ExportGltf(tower)).Message);
    }

    [Fact]
    public void A_shader_material_exports_its_values_and_says_so()
    {
        var scene = new Scene();
        var app = Run(scene, assets: key => new MaterialAsset(new() { BaseColor = new(0.2f, 0.4f, 0.6f, 1), Roughness = 0.3f, Shader = "Shaders/lava.shader" }));
        Draw(scene.Root, "Pool", app.CreateMesh(MeshData.Plane()), new() { MeshRenderer = new() { Material = "material:Materials/lava.material" } });

        var export = app.ExportSceneGltf();
        var material = Assert.Single(Back(export).Materials);

        Assert.Equal(("lava", new Vector4(0.2f, 0.4f, 0.6f, 1), 0.3f), (material.Name, material.BaseColor, material.Roughness));
        Assert.Contains(export.Report.Notes, note => note.Kind == ModelNoteKind.Warning && note.Message.Contains("lava.shader"));
    }

    [Fact]
    public void Textures_shrink_and_change_format()
    {
        var model = new ImportedModel("Box", [new("Box", default, Quaternion.Identity, Vector3.One, -1, [], 0, -1)], [0], [new("Box", [new(MeshData.Cube(), 0)])],
            [new("Box", Vector4.One, 0, -1, -1, -1, -1, 0, 1, null, null, AlphaMode.Opaque, 0.5f)], [new("quarters", Quarters(128))], [], []);

        var jpeg = Back(GltfWriter.Write(model, new() { TextureFormat = GltfTextureFormat.Jpeg, MaxTextureSize = 32 })).Images[0].Content;
        Assert.Equal((byte)0xFF, jpeg[0]);
        var small = ImageResult.FromMemory(jpeg, ColorComponents.RedGreenBlueAlpha);
        Assert.Equal((32, 32), (small.Width, small.Height));
        Assert.InRange(small.Data[(24 * 32 + 24) * 4], 224, 236);

        // JPEG has no alpha, so a transparent image stays a PNG.
        var clear = model with { Images = [new("quarters", Quarters(16, alpha: 90))] };
        Assert.Equal((byte)0x89, Back(GltfWriter.Write(clear, new() { TextureFormat = GltfTextureFormat.Jpeg })).Images[0].Content[0]);
    }

    [Theory]
    [InlineData(1, 1, 90)]
    [InlineData(37, 21, 95)]
    [InlineData(64, 64, 40)]
    public void The_JPEG_encoder_writes_what_a_decoder_reads(int width, int height, int quality)
    {
        // Noise reaches every size of coefficient and long runs of zeros, so each part of the code tables is used.
        var random = new Random(7);
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < width * height; i++)
        {
            var noisy = i % width > width / 2;
            for (var channel = 0; channel < 3; channel++) pixels[i * 4 + channel] = (byte)(noisy ? random.Next(256) : 255 * (i / width) / height);
            pixels[i * 4 + 3] = 255;
        }
        using var output = new MemoryStream();
        JpegEncoder.Write(output, width, height, pixels, quality);

        var back = ImageResult.FromMemory(output.ToArray(), ColorComponents.RedGreenBlueAlpha);

        Assert.Equal((width, height), (back.Width, back.Height));
        var error = Enumerable.Range(0, width * height).Where(i => i % width < width / 2 - 8).Select(i => Math.Abs(pixels[i * 4] - back.Data[i * 4])).DefaultIfEmpty().Max();
        Assert.True(error <= (quality > 80 ? 4 : 16), $"off by {error}");
        var noise = Enumerable.Range(0, width * height).Average(i => (double)Math.Abs(pixels[i * 4 + 1] - back.Data[i * 4 + 1]));
        Assert.True(noise < (quality > 80 ? 8 : 40), $"off by {noise} on average");
    }

    [Fact]
    public void Options_out_of_range_and_the_wrong_extension_are_refused()
    {
        var (app, _, _) = Diorama();
        Assert.Throws<ArgumentException>(() => app.ExportSceneGltf(new() { Scale = 0 }));
        Assert.Throws<ArgumentException>(() => app.ExportSceneGltf(new() { JpegQuality = 0 }));
        Assert.Throws<ArgumentException>(() => app.ExportGltf(Array.Empty<Node>()));
        Assert.Throws<ArgumentException>(() => app.ExportSceneGltf().Save(Path.Combine(_folder.FullName, "scene.gltf")));
    }

    /// <summary>What a building game does: the player stacks blocks, and the script writes them to a file.</summary>
    private sealed class Builder : Behaviour
    {
        public static GltfExport? Export;

        public override void Start()
        {
            var block = App.CreateMesh(MeshData.Cube());
            for (var level = 0; level < 3; level++)
                Draw(Node, $"Block {level}", block, new() { Surface = new() { BaseColor = new(level / 2f, 0.5f, 0.2f, 1) } })
                    .Transform.Position = new(0, level, 0);
        }

        public override void Update(Time time)
        {
            if (Export is null) Node.Children[2].Transform.Position = new(0.5f, 2, 0);
            Export ??= App.ExportGltf(Node);
        }
    }

    [Fact]
    public void A_script_exports_what_it_built()
    {
        Builder.Export = null;
        var scene = new Scene();
        var app = Run(scene);
        app.AddBehaviour<Builder>(scene.Root.Add(new Node("Tower")));
        var time = new Time();
        time.Advance(1f / 60);
        ((SceneRuntime)_open[^1]).Update(time);

        var back = Back(Builder.Export!);

        Assert.Equal(["Tower", "Block 0", "Block 1", "Block 2"], back.Nodes.Select(node => node.Name));
        Assert.Equal((new Vector3(0.5f, 2, 0), 1f), (back.Nodes[3].Translation, back.Materials[back.Meshes[back.Nodes[3].Mesh].Primitives[0].Material].BaseColor.X));
    }

    [Fact]
    public void The_sample_script_writes_the_node_as_the_player_left_it()
    {
        var scene = new Scene();
        var app = Run(scene);
        var tower = scene.Root.Add(new Node("Tower"));
        app.AddBehaviour<Builder>(tower);
        var time = new Time();
        time.Advance(1f / 60);
        ((SceneRuntime)_open[^1]).Update(time);
        var script = app.AddBehaviour<ModelExportScript>(tower);
        script.File = Path.Combine(_folder.FullName, "tower.glb");
        Assert.Equal((4, 3), (script.Export().Nodes, script.Export().Meshes));

        tower.Children[1].Visible = false;
        script.Settings = script.Settings with { Scale = 100 };
        script.Export();

        var back = GltfImporter.Import(script.File);
        // The scale is a node of its own above the exported one.
        Assert.Equal(["Tower", "Tower", "Block 0", "Block 2"], back.Nodes.Select(node => node.Name));
    }

    [Fact]
    public void A_world_canvas_exports_as_a_quad_with_the_picture_it_shows()
    {
        var scene = new Scene();
        var app = Run(scene);
        var glass = new Vector4(0.2f, 0.3f, 0.4f, 0.5f);
        WorldCanvas Add(string name, WorldCanvasSettings settings, Ui.Widget? gui)
        {
            var canvas = app.GetWorldCanvas(scene.CreateWorldCanvas(name, Vector3.Zero, settings))!;
            canvas.Show(gui);
            return canvas;
        }
        var row = new Ui.Image { Texture = new DynamicTexture(1, 1, [0, 255, 0, 255]), Width = 50, Height = 50, HorizontalAlign = Ui.Align.Start };
        Add("Sign", new() { Width = 2, Height = 1, PixelWidth = 100, PixelHeight = 50, Shading = WorldCanvasShading.Lit, Background = new(1, 0, 0, 1) }, row);
        Add("Screen", new() { Width = 1, Height = 1, PixelWidth = 32, PixelHeight = 32, Brightness = 3, Background = glass }, null);

        var export = app.ExportSceneGltf();
        var back = Back(export);

        Assert.DoesNotContain(export.Report.Notes, note => note.Message.Contains("canvas", StringComparison.Ordinal));
        Assert.Equal(["Sign", "Screen"], back.Nodes.Select(node => node.Name));
        var box = Aabb.FromVertices(back.Meshes[back.Nodes[0].Mesh].Primitives[0].Data.Vertices.ToArray());
        Assert.Equal(new Vector3(1, 0.5f, 0), box.Extents);
        var (sign, screen) = (Material(0), Material(1));
        Assert.Equal((AlphaMode.Opaque, AlphaMode.Blend), (sign.AlphaMode, screen.AlphaMode));
        Assert.Equal(new Vector3(3), screen.EmissiveColor);
        var picture = StbImageSharp.ImageResult.FromMemory(back.Images[sign.BaseColorImage].Content, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
        Assert.Equal((100, 50), (picture.Width, picture.Height));
        Assert.Equal([0, 255, 0, 255], picture.Data.AsSpan((25 * 100 + 20) * 4, 4).ToArray());
        Assert.Equal([255, 0, 0, 255], picture.Data.AsSpan((25 * 100 + 80) * 4, 4).ToArray());
        var clear = StbImageSharp.ImageResult.FromMemory(back.Images[screen.EmissiveImage].Content, StbImageSharp.ColorComponents.RedGreenBlueAlpha);
        Assert.Equal([51, 76, 102, 128], clear.Data.AsSpan(0, 4).ToArray().Select(value => (int)value), (a, b) => Math.Abs(a - b) <= 1);

        ImportedMaterial Material(int node) => back.Materials[back.Meshes[back.Nodes[node].Mesh].Primitives[0].Material];
    }
}
