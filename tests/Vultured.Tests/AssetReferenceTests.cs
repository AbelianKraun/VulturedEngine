using Vultured.Editor;

namespace Vultured.Tests;

public sealed class AssetReferenceTests : IDisposable
{
    private readonly Workspace _workspace = new(Directory.CreateTempSubdirectory("vultured-references-").FullName);
    private readonly ProjectAssets _assets;

    public AssetReferenceTests()
    {
        _workspace.Initialize("ReferenceTests", demo: false);
        _assets = new(_workspace.Assets);
    }

    [Fact]
    public void SavedSceneResolvesMovedMediaByIdWithoutRewritingNames()
    {
        var source = Path.Combine(_workspace.PathOnDisk, "clip.mp4");
        File.WriteAllBytes(source, [1, 2, 3]);
        var key = _assets.ImportFile(source);
        var id = _assets.Metadata(key).Guid;
        var file = _workspace.Load("Main");
        file.Scene.Root.Add(new Node(key) { Components = new() { Video = new() { File = key } } });
        var revision = _workspace.Save("Main", file.Scene, file.Revision);
        Assert.Contains($"guid:{id:D}", Workspace.Read(_workspace.ScenePath("Main")));
        _assets.NewFolder("", "Films");
        _assets.MoveAsset(key, "Films/intro.mp4");
        Assert.Equal(["Scenes/Main.scene.json"], _assets.ReferencesTo("Films/intro.mp4"));
        var reopened = _workspace.Load("Main");
        Assert.Equal(revision, reopened.Revision);
        var node = Assert.Single(reopened.Scene.Root.Children, item => item.Components?.Video is not null);
        Assert.Equal(key, node.Name);
        Assert.Equal("Films/intro.mp4", node.Components!.Video!.File);
        Assert.Equal(id, _assets.Metadata("Films/intro.mp4").Guid);
        Assert.Empty(_assets.MissingReferences());
        File.Delete(_assets.TextureFile("Films/intro.mp4.meta"));
        Assert.Equal($"guid:{id:D}", Assert.Single(_assets.MissingReferences()).Reference);
        Assert.Contains(id.ToString(), Assert.Throws<FileNotFoundException>(() => _workspace.Load("Main")).Message);
    }

    [Fact]
    public void MovingAModelPreservesSubresourcesAndRelativeDependencies()
    {
        var key = _assets.ImportFile(Fixture("pyramid.obj"));
        var file = _workspace.Load("Main");
        var source = file.Scene.Root.Add(new Node("Pyramid")
        {
            Components = new() { MeshRenderer = new() { Mesh = "glb:" + key + "#0" } },
        });
        _workspace.Prefabs.Create("Model.prefab.json", source);
        _workspace.Save("Main", file.Scene, file.Revision);
        _assets.NewFolder("", "Props");
        _assets.MoveAsset(key, "Props/rock.obj");
        Assert.True(File.Exists(_assets.TextureFile("Props/pyramid.mtl")));
        Assert.Equal("glb:Props/rock.obj#0", SceneEditing.Find(_workspace.Load("Main").Scene, source.Id).Components!.MeshRenderer!.Mesh);
        Assert.Equal("glb:Props/rock.obj#0", _workspace.Prefabs.Instantiate(new Scene(), "Model.prefab.json").Components!.MeshRenderer!.Mesh);
        Assert.Equal(["Assets/Model.prefab.json", "Scenes/Main.scene.json"], _assets.ReferencesTo("Props/rock.obj"));
    }

    [Fact]
    public void MovingATextureUpdatesMaterialAndBuildSettingsAndRejectsCollisions()
    {
        var key = _assets.ImportFile(Fixture("swatch.png"));
        _assets.WriteMaterial("Stone.material.json", new SurfaceSettings { Albedo = key }, false);
        _workspace.SaveBuildSettings(new(Icon: key, ExtraAssets: [key]));
        _assets.MoveAsset(key, "new.png");
        Assert.Equal("new.png", _assets.ReadMaterial("Stone.material.json").Albedo);
        Assert.Equal("new.png", _workspace.Settings.Build!.Icon);
        Assert.Equal(["new.png"], _workspace.Settings.Build.ExtraAssets!);
        File.WriteAllText(_assets.TextureFile("other.png"), "occupied");
        Assert.Throws<IOException>(() => _assets.MoveAsset("new.png", "other.png"));
        Assert.Equal("occupied", File.ReadAllText(_assets.TextureFile("other.png")));
        Assert.Equal("new.png", _assets.ReadMaterial("Stone.material.json").Albedo);
    }

    [Fact]
    public void MovingAColourTableUpdatesTheSceneAndItsPostVolumes()
    {
        var key = _assets.ImportFile(Fixture("swatch.png"));
        var file = _workspace.Load("Main");
        file.Scene.CreatePostVolume("Grade", default, new() { Lut = key });
        file.Scene.Rendering.PostProcessing.Lut = key;
        _workspace.Save("Main", file.Scene, file.Revision);
        _assets.MoveAsset(key, "table.png");
        var scene = _workspace.Load("Main").Scene;
        Assert.Equal(("table.png", "table.png"), (scene.Root.Find("Grade")!.Components!.PostVolume!.Lut, scene.Rendering.PostProcessing.Lut));
    }

    [Fact]
    public void VideoAndShaderFiltersUseTheActualDirectory()
    {
        foreach (var key in new[] { "a.mp4", "b.WEBM", "c.mov", "d.mkv", "shader.glsl", "test.png.meta" })
            File.WriteAllText(_assets.TextureFile(key), "placeholder");
        var view = new AssetBrowserView(2, "", AssetType.Video, AssetScope.Project);
        var files = _assets.ListFiles();
        Assert.Equal(["a.mp4", "b.WEBM", "c.mov", "d.mkv"], files.Where(file => view.Shows(file, "")));
        Assert.Equal("shader.glsl", Assert.Single(files, file => (view with { Type = AssetType.Code }).Shows(file, "")));
        Assert.Contains("MP4", AssetPreview.Read(_assets, _workspace.Prefabs, "a.mp4").Details);
    }

    [Fact]
    public void MaterialPreviewKeepsAnOpaqueCenterAndSoftSilhouette()
    {
        const string key = "Amber.material.json";
        _assets.WriteMaterial(key, new SurfaceSettings(), overwrite: false);
        var preview = AssetPreview.Read(_assets, _workspace.Prefabs, key);
        var pixels = Assert.IsType<uint[]>(preview.Pixels);
        Assert.Equal(0u, pixels[0] >> 24);
        Assert.Equal(255u, pixels[preview.Height / 2 * preview.Width + preview.Width / 2] >> 24);
        Assert.Contains(pixels, pixel => (pixel >> 24) is > 0 and < 255);
    }

    [Fact]
    public void A_scene_check_reads_a_file_that_many_nodes_use_once()
    {
        var key = _assets.ImportFile(Fixture("swatch.png"));
        _assets.WriteMaterial("Painted.material.json", new SurfaceSettings { Albedo = key }, overwrite: false);
        var scene = new Scene();
        var settings = new MeshRendererSettings { Mesh = "builtin:Cube", Material = MaterialAssets.Prefix + "Painted.material.json" };
        for (var index = 0; index < 50; index++) scene.Root.Add(new Node($"Box {index}") { Components = new() { MeshRenderer = settings } });
        ComponentEditing.ValidateScene(scene, _assets);
        var once = GC.GetAllocatedBytesForCurrentThread();
        ComponentEditing.ValidateScene(scene, _assets);
        once = GC.GetAllocatedBytesForCurrentThread() - once;
        var alone = GC.GetAllocatedBytesForCurrentThread();
        _assets.ReadMaterial("Painted.material.json");
        alone = GC.GetAllocatedBytesForCurrentThread() - alone;
        Assert.InRange(once, alone / 2, alone * 5);

        // The next check reads the file again.
        File.Delete(_assets.TextureFile(key));
        Assert.ThrowsAny<IOException>(() => ComponentEditing.ValidateScene(scene, _assets));
    }

    [Fact]
    public void A_prefab_without_a_mesh_previews_as_its_icon()
    {
        var root = new Node("Root");
        _workspace.Prefabs.Create("Lamp.prefab.json", root.Add(new Node("Lamp") { Components = new() { PointLight = new() } }));
        _workspace.Prefabs.Create("Box.prefab.json", root.Add(new Node("Box") { Components = new() { MeshRenderer = new() { Mesh = "builtin:Cube" } } }));
        Assert.Null(AssetPreview.Read(_assets, _workspace.Prefabs, "Lamp.prefab.json").Lines);
        Assert.NotEmpty(AssetPreview.Read(_assets, _workspace.Prefabs, "Box.prefab.json").Lines!);
    }

    [Fact]
    public void ImagePreviewSurvivesCacheRestartAndChangesWithContent()
    {
        var key = _assets.ImportFile(Fixture("swatch.png"));
        var first = AssetPreviewCache.Read(_workspace, _assets, key);
        var reopened = AssetPreviewCache.Read(_workspace, _assets, key);
        Assert.Equal(first.Pixels, reopened.Pixels);
        _assets.Reimport(key, Fixture("checker.png"));
        Assert.NotEqual(first.Pixels, AssetPreviewCache.Read(_workspace, _assets, key).Pixels);
        Assert.Equal(2, Directory.GetFiles(Path.Combine(_workspace.PathOnDisk, "Library", "Previews")).Length);
    }

    [Fact]
    public async Task PreviewCacheEvictsTheLeastRecentlyVisitedEntry()
    {
        var cache = new AssetPreviewCache(2);
        var reads = 0;
        AssetPreview Read(string key) { Interlocked.Increment(ref reads); return new(key); }
        async Task Load(string key)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (cache.Get(key, Read) == AssetPreviewCache.Loading) await Task.Delay(2, timeout.Token);
        }
        foreach (var key in new[] { "A", "B", "A", "C", "A", "B" })
        {
            await Load(key);
            cache.NextFrame();
            cache.NextFrame();
        }
        Assert.Equal(4, reads);
    }

    [Fact]
    public async Task PreviewCacheKeepsEveryPreviewOnScreen()
    {
        var cache = new AssetPreviewCache(2);
        var reads = 0;
        AssetPreview Read(string key) { Interlocked.Increment(ref reads); return new(key); }
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        string[] tiles = ["A", "B", "C", "D"];
        while (tiles.Select(key => cache.Get(key, Read)).ToArray().Contains(AssetPreviewCache.Loading))
        {
            cache.NextFrame();
            await Task.Delay(2, timeout.Token);
        }
        for (var frame = 0; frame < 3; frame++)
        {
            cache.NextFrame();
            foreach (var key in tiles) cache.Get(key, Read);
        }
        Assert.Equal(4, reads);

        // Scrolled away, they make room.
        cache.NextFrame();
        cache.NextFrame();
        cache.Get("E", Read);
        Assert.Equal(2, cache.Count);
    }

    [Fact]
    public void Reimport_takes_the_new_version_of_the_files_a_model_names()
    {
        var source = ExportTriangle("tri", 1);
        var key = _assets.ImportFile(source);
        Assert.Equal(1, Width(key));
        // A model that is broken for its own reasons is not in the way.
        File.WriteAllText(_assets.TextureFile("broken.gltf"), "not a model");

        ExportTriangle("tri", 3);
        _assets.Reimport(key);
        Assert.Equal(3, Width(key));

        // A version that does not import changes nothing, neither the model nor its buffer.
        ExportTriangle("tri", 5);
        File.WriteAllText(source, File.ReadAllText(source).Replace("\"POSITION\": 0", "\"POSITION\": 7"));
        Assert.ThrowsAny<Exception>(() => _assets.Reimport(key));
        Assert.Equal(3, Width(key));

        // So does one that validates and fails in the settings of the asset.
        ExportTriangle("tri", 5);
        var (model, buffer) = (File.ReadAllBytes(_assets.TextureFile(key)), File.ReadAllBytes(_assets.TextureFile("tri.bin")));
        var meta = _assets.Metadata(key);
        Workspace.Write(_assets.TextureFile(key + ".meta"), System.Text.Json.JsonSerializer.Serialize(
            meta with { Settings = meta.Settings with { Model = new() { Scale = -1 } } }, Workspace.Json));
        Assert.ThrowsAny<Exception>(() => _assets.Reimport(key));
        Assert.Equal(model, File.ReadAllBytes(_assets.TextureFile(key)));
        Assert.Equal(buffer, File.ReadAllBytes(_assets.TextureFile("tri.bin")));
    }

    [Fact]
    public void Reimport_leaves_a_file_that_another_model_uses_and_names_the_model()
    {
        var key = _assets.ImportFile(ExportTriangle("tri", 1));
        File.Copy(_assets.TextureFile(key), _assets.TextureFile("twin.gltf"));
        ExportTriangle("tri", 3);
        Assert.Contains("twin.gltf", Assert.Throws<IOException>(() => _assets.Reimport(key)).Message);
        Assert.Equal((1f, 1f), (Width(key), Width("twin.gltf")));
    }

    [Fact]
    public void Importing_a_name_that_is_taken_says_how_to_replace_it()
    {
        var key = _assets.ImportFile(Fixture("swatch.png"));
        var message = Assert.Throws<IOException>(() => _assets.ImportFile(Fixture("swatch.png"))).Message;
        Assert.Contains($"'{key}' is already in Assets", message);
        Assert.Contains("Reimport", message);
    }

    [Theory]
    [InlineData("Game.input.json", "Game.json")]
    [InlineData("Water.shader.wgsl", "Water.wgsl")]
    [InlineData("Water.shader.glsl", "Water.glsl")]
    [InlineData("Stone.material.json", "Stone.json")]
    [InlineData("Menu.strings.csv", "Menu.csv")]
    public void Moving_an_asset_keeps_both_parts_of_its_extension(string key, string destination)
    {
        File.WriteAllText(_assets.TextureFile(key), "{}");
        Assert.Throws<ArgumentException>(() => _assets.MoveAsset(key, destination));
        Assert.True(File.Exists(_assets.TextureFile(key)));
    }

    [Fact]
    public void Moving_an_asset_makes_the_folder_and_takes_it_back_when_the_move_fails()
    {
        var key = _assets.ImportFile(Fixture("swatch.png"));
        _assets.MoveAsset(key, "Art/Walls/swatch.png");
        Assert.Equal(["Art/Walls/swatch.png"], _assets.ListFiles());

        using (File.Open(_assets.TextureFile("Art/Walls/swatch.png.meta"), FileMode.Open, FileAccess.Read, FileShare.Read))
            if (OperatingSystem.IsWindows())
            {
                Assert.ThrowsAny<Exception>(() => _assets.MoveAsset("Art/Walls/swatch.png", "New/Deep/swatch.png"));
                Assert.False(Directory.Exists(_assets.TextureFile("New")));
                Assert.Equal(["Art/Walls/swatch.png"], _assets.ListFiles());
            }
    }

    [Fact]
    public void Renaming_only_the_case_of_an_asset_or_a_script_keeps_the_file_and_its_references()
    {
        var key = _assets.ImportFile(Fixture("swatch.png"));
        var id = _assets.Metadata(key).Guid;
        _assets.WriteMaterial("Stone.material.json", new SurfaceSettings { Albedo = key }, false);
        _assets.MoveAsset(key, "Swatch.png");
        Assert.Contains("Swatch.png", _assets.ListFiles());
        Assert.DoesNotContain(key, _assets.ListFiles());
        Assert.Contains("Swatch.png.meta", Directory.GetFiles(_workspace.Assets).Select(Path.GetFileName));
        Assert.Equal(id, _assets.Metadata("Swatch.png").Guid);
        Assert.Equal("Swatch.png", _assets.ReadMaterial("Stone.material.json").Albedo);

        var scripts = new ScriptSources(_workspace);
        scripts.Create("Playermove", "Assets");
        scripts.Move("Assets/Playermove.cs", "Assets/PlayerMove.cs");
        Assert.Contains("Assets/PlayerMove.cs", scripts.List());
        Assert.Contains("class PlayerMove ", scripts.Read("Assets/PlayerMove.cs"));
    }

    [Fact]
    public void The_check_of_the_project_reads_only_the_assets_that_changed()
    {
        var picture = _assets.ImportFile(Fixture("swatch.png"));
        var model = _assets.ImportFile(ExportTriangle("tri", 1));
        Assert.Empty(_assets.WarmImportedAssets());
        // Nobody can read them, so a second look at either would fail.
        if (OperatingSystem.IsWindows())
            using (File.Open(_assets.TextureFile(picture), FileMode.Open, FileAccess.Read, FileShare.None))
            using (File.Open(_assets.TextureFile("tri.bin"), FileMode.Open, FileAccess.Read, FileShare.None))
                Assert.Empty(_assets.WarmImportedAssets());

        File.WriteAllBytes(_assets.TextureFile("tri.bin"), [1, 2, 3]);
        Assert.Equal(model, Assert.Single(_assets.WarmImportedAssets()).Asset);
        Assert.Equal(model, Assert.Single(_assets.WarmImportedAssets()).Asset);
        File.Delete(_assets.TextureFile("tri.bin"));
        File.Copy(Path.Combine(_workspace.PathOnDisk, "tri.bin"), _assets.TextureFile("tri.bin"));
        Assert.Empty(_assets.WarmImportedAssets());
    }

    /// <summary>Writes a glTF file with one triangle in a buffer of its own, as an export from a modeling tool does, and returns its path.</summary>
    private string ExportTriangle(string name, float width)
    {
        var folder = _workspace.PathOnDisk;
        float[] positions = [0, 0, 0, width, 0, 0, 0, 1, 0];
        File.WriteAllBytes(Path.Combine(folder, name + ".bin"), System.Runtime.InteropServices.MemoryMarshal.AsBytes(positions.AsSpan()).ToArray());
        var path = Path.Combine(folder, name + ".gltf");
        File.WriteAllText(path, FormattableString.Invariant($$"""
            { "asset": { "version": "2.0" }, "scene": 0, "scenes": [{ "nodes": [0] }], "nodes": [{ "mesh": 0 }],
              "meshes": [{ "primitives": [{ "attributes": { "POSITION": 0 } }] }],
              "buffers": [{ "uri": "{{name}}.bin", "byteLength": 36 }], "bufferViews": [{ "buffer": 0, "byteLength": 36 }],
              "accessors": [{ "bufferView": 0, "componentType": 5126, "count": 3, "type": "VEC3", "min": [0, 0, 0], "max": [{{width}}, 1, 0] }] }
            """));
        return path;
    }

    private float Width(string model) => _assets.ReportModel(model, new()).Size.X;

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Assets", "AssetFormats", name);
    public void Dispose() => Directory.Delete(_workspace.PathOnDisk, recursive: true);
}
