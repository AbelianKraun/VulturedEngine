using System.Numerics;
using System.Text.Json;
using StbImageSharp;
using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>The editor's model_export command on authored scenes and prefabs.</summary>
public sealed class ModelExportToolTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("vultured model export ");
    private readonly Workspace _project;
    private readonly ProjectAssets _assets;

    public ModelExportToolTests()
    {
        _project = new(Path.Combine(_root.FullName, "Game"));
        _project.Initialize("Game", demo: false);
        _assets = new(_project.Assets);
    }

    public void Dispose() => _root.Delete(recursive: true);

    private async Task<JsonElement> Call(string operation, object arguments) =>
        JsonSerializer.SerializeToElement(await new EditorTools(_project).Execute(operation, JsonSerializer.SerializeToElement(arguments, Workspace.Json), CancellationToken.None), Workspace.Json);

    private void Author(string scene, Action<Scene> edit)
    {
        if (!_project.ListScenes().Contains(scene)) _project.CreateScene(scene, false);
        _project.Edit(scene, null, edited => { edit(edited); return true; });
    }

    private async Task<(ImportedModel Model, string[] Notes)> Export(string file, object arguments)
    {
        var result = await Call("model_export", arguments);
        Assert.Equal(Path.Combine(_project.PathOnDisk, file.Replace('/', Path.DirectorySeparatorChar)), result.GetProperty("files")[0].GetString());
        var report = result.GetProperty("report");
        Assert.True(report.GetProperty("bytes").GetInt64() > 0);
        return (GltfImporter.Import(result.GetProperty("files")[0].GetString()!), [.. report.GetProperty("notes").EnumerateArray().Select(note => note.GetProperty("message").GetString()!)]);
    }

    private static Node Shape(Node parent, string name, string mesh, Vector3 position, string? material = "builtin:Default", NodeComponents? more = null)
    {
        var node = parent.Add(new Node(name) { Components = (more ?? new()) with { MeshRenderer = new() { Mesh = mesh, Material = material } } });
        node.Transform.Position = position;
        return node;
    }

    private void WriteImage(string key, Vector3 color)
    {
        var path = Path.Combine(_project.Assets, key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = File.Create(path);
        PngEncoder.Write(file, 8, 8, [.. Enumerable.Repeat(new[] { (byte)color.X, (byte)color.Y, (byte)color.Z, (byte)255 }, 64).SelectMany(pixel => pixel)]);
    }

    [Fact]
    public async Task A_scene_exports_its_primitives_materials_overrides_paint_and_splines()
    {
        WriteImage("Textures/tile.png", new(200, 100, 50));
        _assets.NewFolder("", "Materials");
        _assets.WriteMaterial("Materials/Tile.material.json", new() { Albedo = "Textures/tile.png", Roughness = 0.8f, UvTiling = new(4) }, overwrite: false);
        Author("Main", scene =>
        {
            Shape(scene.Root, "Floor", "builtin:Plane", default, "material:Materials/Tile.material.json");
            var red = Shape(scene.Root, "Red", "builtin:Cube", new(1, 0.5f, 0), "material:Materials/Tile.material.json");
            red.Components = red.Components! with { MeshRenderer = red.Components.MeshRenderer! with { Overrides = new() { BaseColor = new(1, 0, 0, 1) } } };
            Shape(scene.Root, "Drawn", "builtin:Sphere", new(3, 1, 0), more: new()
            {
                Paint = new() { Resolution = 64, Background = new(0, 0, 1, 1), Strokes = [new(new(0.5f), new(0.5f), 12, 1, 1, new(1, 1, 0, 1), PaintBlendMode.Normal, false)] },
            });
            Shape(scene.Root, "Road", "builtin:Cube", new(0, 0.1f, 4), more: new() { Path = new() { Geometry = PathGeometry.Road, Width = 2 } });
        });

        var (model, _) = await Export("Exports/main.glb", new { scene = "Main", path = "Exports/main.glb" });

        ImportedMaterial Material(string node) => model.Materials[model.Meshes[model.Nodes.First(item => item.Name == node).Mesh].Primitives[0].Material];
        Assert.Equal(("Tile", 0.8f, new Vector2(4), Vector4.One), (Material("Floor").Name, Material("Floor").Roughness, Material("Floor").Uv.Tiling, Material("Floor").BaseColor));
        Assert.Equal((Material("Floor").BaseColorImage, new Vector4(1, 0, 0, 1)), (Material("Red").BaseColorImage, Material("Red").BaseColor));
        var paint = ImageResult.FromMemory(model.Images[Material("Drawn").BaseColorImage].Content, ColorComponents.RedGreenBlueAlpha);
        Assert.Equal((64, (byte)0, (byte)255, (byte)255, (byte)0), (paint.Width, paint.Data[0], paint.Data[2], paint.Data[(32 * 64 + 32) * 4], paint.Data[(32 * 64 + 32) * 4 + 2]));
        // The paint takes the place of the blue of the built-in material.
        Assert.Equal(Vector4.One, Material("Drawn").BaseColor);
        var road = model.Meshes[model.Nodes.First(item => item.Name == "Road").Mesh].Primitives[0].Data;
        Assert.True(road.Vertices.Max(vertex => vertex.Position.X) > 2.9f, "the road follows its spline, not the cube of the renderer");

        var (plain, _) = await Export("Exports/plain.glb", new { scene = "Main", path = "Exports/plain.glb", applyModifiers = false });
        Assert.Equal(-1, plain.Nodes.First(item => item.Name == "Road").Mesh);
    }

    [Fact]
    public async Task A_selection_exports_alone_and_a_gltf_puts_its_textures_beside_it()
    {
        WriteImage("Textures/tile.png", new(200, 100, 50));
        Guid id = default;
        Author("Main", scene =>
        {
            Shape(scene.Root, "Floor", "builtin:Plane", default);
            var crate = Shape(scene.Root, "Crate", "builtin:Cube", new(5, 1, 2), more: new() { Surface = new() { Albedo = "Textures/tile.png" } });
            Shape(crate, "Lid", "builtin:Cube", new(0, 0.6f, 0));
            id = crate.Id;
        });

        var (model, _) = await Export("Exports/crate.gltf", new { scene = "Main", nodeIds = new[] { id }, path = "Exports/crate.gltf", atOrigin = true, textureFormat = "jpeg" });

        Assert.Equal(["Crate", "Lid"], model.Nodes.Select(node => node.Name));
        Assert.Equal(Vector3.Zero, model.Nodes[0].Translation);
        Assert.Equal(["crate.bin", "crate.gltf", "crate_tile.jpg"], Directory.GetFiles(Path.Combine(_project.PathOnDisk, "Exports")).Select(Path.GetFileName).Order(StringComparer.Ordinal));

        // An export never replaces a file unasked.
        await Assert.ThrowsAsync<IOException>(() => Call("model_export", new { scene = "Main", path = "Exports/crate.gltf" }));
        await Call("model_export", new { scene = "Main", path = "Exports/crate.gltf", overwrite = true });
        await Assert.ThrowsAsync<ArgumentException>(() => Call("model_export", new { scene = "Main", path = "Exports/crate.fbx" }));
    }

    [Fact]
    public async Task The_terrain_exports_as_a_mesh_at_the_resolution_asked_for_with_its_layers_baked()
    {
        LandscapeSettings land = new() { Height = 12, Seed = 3, Brushes = [new(3, Vector2.Zero, 30, 1, 0.1f)] };
        Author("Hills", scene => scene.Landscape = land);

        var (model, _) = await Export("hills.glb", new { scene = "Hills", path = "hills.glb", terrainResolution = 32, terrainTextureSize = 64 });

        var mesh = Assert.Single(model.Meshes).Primitives[0].Data;
        Assert.Equal((33 * 33, 32 * 32 * 6), (mesh.Vertices.Count, mesh.Indices.Count));
        var field = new LandscapeEditing(_assets).Field(land);
        Assert.All(mesh.Vertices, vertex => Assert.Equal(field.GetHeight(vertex.Position.X, vertex.Position.Z), vertex.Position.Y, 0.01f));
        Assert.All(Enumerable.Range(0, mesh.Indices.Count / 3), triangle =>
        {
            var (a, b, c) = (mesh.Vertices[(int)mesh.Indices[triangle * 3]].Position, mesh.Vertices[(int)mesh.Indices[triangle * 3 + 1]].Position, mesh.Vertices[(int)mesh.Indices[triangle * 3 + 2]].Position);
            Assert.True(Vector3.Cross(b - a, c - a).Y > 0, "a triangle faces down");
        });
        var ground = ImageResult.FromMemory(Assert.Single(model.Images).Content, ColorComponents.RedGreenBlueAlpha);
        // The brush painted snow around the middle, which is much brighter than the grass of the default rules.
        int Brightness(int x, int y) => ground.Data[(y * 64 + x) * 4] + ground.Data[(y * 64 + x) * 4 + 1] + ground.Data[(y * 64 + x) * 4 + 2];
        Assert.True(Brightness(32, 32) > Brightness(3, 3) + 100, $"{Brightness(32, 32)} in the snow, {Brightness(3, 3)} outside");
    }

    [Fact]
    public async Task Holes_and_layers_past_the_fourth_export_too()
    {
        var land = new LandscapeSettings { Height = 0, Samples = 65, Size = 64, Holes = [new(new(16, 16), 4, Square: true)] }
            .AddLayer(new(null, 0.25f, 0.9f) { Tint = new(1, 0, 0) });
        Author("Pit", scene => scene.Landscape = land with { Brushes = [new(4, new(-16, -16), 12, 1, 0)] });

        var (model, _) = await Export("pit.glb", new { scene = "Pit", path = "pit.glb", terrainResolution = 32, terrainTextureSize = 64 });

        var mesh = Assert.Single(model.Meshes).Primitives[0].Data;
        Assert.Equal((32 * 32 - 4 * 4) * 6, mesh.Indices.Count); // 8 m of ground, in quads of 2 m.
        Assert.DoesNotContain(mesh.Indices, index => Vector3.Distance(mesh.Vertices[(int)index].Position, new(16, 0, 16)) < 3);
        var ground = ImageResult.FromMemory(Assert.Single(model.Images).Content, ColorComponents.RedGreenBlueAlpha);
        var painted = (16 * 64 + 16) * 4;
        Assert.True(ground.Data[painted] > 250 && ground.Data[painted + 1] < 5, "the fifth layer is red");
    }

    [Fact]
    public async Task A_prefab_exports_without_the_light_of_its_preview()
    {
        Guid id = default;
        Author("Main", scene => id = Shape(scene.Root, "Lantern", "builtin:Cylinder", new(4, 0, 0), more: new() { PointLight = new() { Intensity = 25, Range = 6 } }).Id);
        await Call("prefab_create", new { scene = "Main", nodeId = id, asset = "Lantern.prefab.json" });
        var prefab = Assert.Single(_assets.ListPrefabs());

        var (model, _) = await Export("lantern.glb", new { scene = prefab, path = "lantern.glb" });

        Assert.Equal("Lantern", Assert.Single(model.Nodes).Name);
        Assert.Equal(25, Assert.Single(model.Lights).Intensity);
    }

    [Fact]
    public async Task An_imported_model_exports_with_its_variants_and_imports_again()
    {
        var showcase = Path.Combine(Path.GetDirectoryName(GltfImporterTests.PyramidPath())!, "AssetFormats", "materials.gltf");
        var key = _assets.Import(showcase, "showcase");
        Author("Main", scene => _assets.Instantiate(scene, key, null));
        var source = _assets.Read(key);

        var (model, _) = await Export("Assets/again.glb", new { scene = "Main", path = "Assets/again.glb" });

        Assert.Equal(source.Variants, model.Variants);
        Assert.Equal(source.Meshes.Sum(mesh => mesh.Primitives.Sum(part => part.Data.Indices.Count)), model.Meshes.Sum(mesh => mesh.Primitives.Sum(part => part.Data.Indices.Count)));
        Assert.Equal(source.Materials.Select(material => material.Name).Order(StringComparer.Ordinal), model.Materials.Select(material => material.Name).Order(StringComparer.Ordinal));
        Assert.True((await Call("asset_model_inspect", new { asset = "again.glb" })).GetProperty("meshes").GetInt32() > 0);
    }

    [Fact]
    public async Task Exports_in_one_folder_keep_their_own_buffers_and_images()
    {
        WriteImage("Textures/tile.png", new(200, 100, 50));
        var ids = new Dictionary<string, Guid>();
        Author("Main", scene =>
        {
            foreach (var (name, mesh) in new[] { ("дом", "builtin:Cube"), ("кот", "builtin:Plane"), ("a b", "builtin:Cube"), ("a_b", "builtin:Plane") })
                ids[name] = Shape(scene.Root, "Thing", mesh, default, more: new() { Surface = new() { Albedo = "Textures/tile.png" } }).Id;
        });
        var made = new Dictionary<string, int>();
        foreach (var (name, id) in ids)
            made[name] = (await Export($"Exports/{name}.gltf", new { scene = "Main", nodeIds = new[] { id }, path = $"Exports/{name}.gltf" })).Model.Meshes[0].Primitives[0].Data.Vertices.Count;
        Assert.Equal(12, Directory.GetFiles(Path.Combine(_project.PathOnDisk, "Exports")).Length);
        Assert.NotEqual(made["дом"], made["кот"]);
        foreach (var (name, vertices) in made)
        {
            var again = GltfImporter.Import(Path.Combine(_project.PathOnDisk, "Exports", $"{name}.gltf"));
            Assert.Equal(vertices, again.Meshes[0].Primitives[0].Data.Vertices.Count);
            Assert.NotEmpty(again.Images);
        }
    }

    [Theory]
    [InlineData("crate.bin")]
    [InlineData("crate_tile.png")]
    public async Task An_export_asks_before_it_replaces_a_file_beside_the_model(string other)
    {
        WriteImage("Textures/tile.png", new(200, 100, 50));
        Author("Main", scene => Shape(scene.Root, "Crate", "builtin:Cube", default, more: new() { Surface = new() { Albedo = "Textures/tile.png" } }));
        var folder = Directory.CreateDirectory(Path.Combine(_project.PathOnDisk, "Exports")).FullName;
        var path = Path.Combine(folder, "crate.gltf");
        Assert.False(ModelExport.Replaces(path));
        File.WriteAllText(Path.Combine(folder, other), "mine");
        Assert.True(ModelExport.Replaces(path));
        await Assert.ThrowsAsync<IOException>(() => Call("model_export", new { scene = "Main", path = "Exports/crate.gltf" }));
        Assert.Equal("mine", File.ReadAllText(Path.Combine(folder, other)));
        Assert.Single(Directory.GetFiles(folder));
        await Call("model_export", new { scene = "Main", path = "Exports/crate.gltf", overwrite = true });
        Assert.NotEqual("mine", File.ReadAllText(Path.Combine(folder, other)));
    }

    [Fact]
    public async Task A_world_canvas_exports_with_the_widgets_the_scene_puts_on_it()
    {
        Guid id = default;
        Author("Main", scene =>
        {
            // On a node with a mesh of its own the screen becomes a node below it.
            var monitor = Shape(scene.Root, "Monitor", "builtin:Cube", default, more: new() { WorldCanvas = new() { PixelWidth = 64, PixelHeight = 64, Background = new(0, 0, 0, 1) } });
            monitor.Add(new Node("Label") { Components = new() { Widget = new() { Kind = WidgetKind.Label, Text = "HI" } } });
            id = monitor.Id;
        });

        var (model, notes) = await Export("monitor.glb", new { scene = "Main", nodeIds = new[] { id }, path = "monitor.glb" });

        Assert.Empty(notes);
        Assert.Equal(["Monitor", "Label", "Monitor canvas"], model.Nodes.Select(node => node.Name));
        Assert.Equal([1, 2], model.Nodes[0].Children);
        var material = model.Materials[model.Meshes[model.Nodes[2].Mesh].Primitives[0].Material];
        var picture = ImageResult.FromMemory(model.Images[material.EmissiveImage].Content, ColorComponents.RedGreenBlueAlpha);
        Assert.InRange(Enumerable.Range(0, 64 * 64).Count(pixel => picture.Data[pixel * 4] > 128), 10, 400);
    }
}
