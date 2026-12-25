using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

public sealed class ProjectTemplateTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("vultured-templates-");
    private readonly ProjectTemplates _templates;

    public ProjectTemplateTests() => _templates = new(Shipped, Path.Combine(_root.FullName, "user"));

    private static string Shipped => Path.Combine(AppContext.BaseDirectory, "Templates");

    public void Dispose() => _root.Delete(recursive: true);

    private static readonly string[] Names = ["empty", "2d-empty", "2d-platformer", "starter-3d", "first-person-walk", "third-person-character", "driving", "web-toy"];

    public static TheoryData<string> ShippedTemplates => [.. Names];

    [Fact]
    public void ARelativePathForATemplateStartsBesideTheProject()
    {
        var project = _templates.Create("empty", At("game"), "Game");
        Assert.Null(TemplateTools.OutputPath(project, "  "));
        Assert.Equal(At("shared.zip"), TemplateTools.OutputPath(project, "\"shared.zip\""));
        Assert.Equal(At("shared.zip"), TemplateTools.OutputPath(new(project.PathOnDisk + Path.DirectorySeparatorChar), "shared.zip"));
        Assert.Equal(At("other.zip"), TemplateTools.OutputPath(project, At("other.zip")));
        Assert.Equal(At("shared.zip"), _templates.Save(project, new("Shared", ""), output: TemplateTools.OutputPath(project, "shared.zip")));
    }

    [Fact]
    public void EveryShippedTemplateIsListedWithItsCard()
    {
        var shipped = _templates.List();
        Assert.Equal(Names, shipped.Select(template => template.Id));
        Assert.All(shipped, template =>
        {
            Assert.NotEmpty(template.Manifest.Description);
            Assert.NotEmpty(template.Manifest.Tags!);
            Assert.Null(template.Problem);
            Assert.True(File.Exists(template.PreviewFile));
        });
    }

    [Theory]
    [InlineData("starter-3d")]
    [InlineData("driving")]
    public void TheSceneViewOpensLevelWhereTheMainCameraIs(string template)
    {
        var project = _templates.Create(template, At("game"), "Game");
        var main = project.Load(project.Settings.StartupScene).Scene.MainCamera;

        var view = new Camera();
        SceneViewPose.Read(main).Apply(view);

        Assert.Equal(0, view.Right.Y);
        Assert.True(System.Numerics.Vector3.Distance(main.Forward, view.Forward) < 1e-4f, $"{main.Forward} and {view.Forward}");
        Assert.Equal(main.Position, view.Position);
    }

    [Theory]
    [MemberData(nameof(ShippedTemplates))]
    public async Task AProjectFromAShippedTemplateBuildsItsScriptsAndOpensItsScenes(string template)
    {
        var project = _templates.Create(template, At("game"), "Space race");
        Assert.Equal("Space race", project.Settings.Name);
        Assert.Equal("Space-race.vulturedproj", Path.GetFileName(project.ProjectFile));
        Assert.False(File.Exists(Path.Combine(project.PathOnDisk, "template.json")));

        var built = await new ScriptSources(project).Compile(CancellationToken.None);
        Assert.DoesNotContain("warning CS", built.Diagnostics);
        Assert.Contains("0 Warning(s)", built.Diagnostics);
        var assembly = new ScriptAssembly(built.Assembly);
        var types = assembly.Types.ToArray();
        assembly.Unload();
        Assert.NotEmpty(types);
        Assert.All(types, type => Assert.StartsWith("SpaceRace.", type));

        Assert.Empty(new ProjectAssets(project.Assets).MissingReferences());
        foreach (var name in project.ListScenes())
        {
            var scene = project.Load(name).Scene;
            Assert.All(SceneEditing.Traverse(scene.Root).SelectMany(node => node.Behaviours), type => Assert.Contains(type, types));
        }
    }

    [Fact]
    public void SavingAProjectAsATemplateAndCreatingFromItGivesTheSameProject()
    {
        var original = _templates.Create("third-person-character", At("original"), "First game");
        ProjectIde.Generate(original);
        foreach (var local in new[] { "Library/cache.bin", "bin/a.dll", "obj/a.json", ".git/HEAD", ".vs/a", "Build/a.exe", ".editor-layout.ini", "a.csproj.user", "Export/player.json", "MacRelease/build-report.json", "MacRelease/Game.app/Contents/Resources/player.json" })
            Write(original, local, "{}");
        Write(original, "Docs/design.md", "Kept");
        var meta = Path.Combine(original.Assets, "Mannequin.gltf.meta");
        var data = JsonNode.Parse(File.ReadAllText(meta))!;
        data["settings"]!["source"] = @"C:\Users\someone\Mannequin.gltf";
        File.WriteAllText(meta, data.ToJsonString());

        var saved = _templates.Save(original, new TemplateManifest("My template", "Mine", Tags: ["Test"]));
        Assert.DoesNotContain("someone", File.ReadAllText(Path.Combine(saved, "Assets/Mannequin.gltf.meta")));
        Assert.Equal(["My template"], _templates.List().Where(template => !template.Shipped).Select(template => template.Manifest.Name));

        var copy = _templates.Create("my template", At("copy"), "Second game");
        string[] expected = [.. Files(saved).Where(file => file != "template.json").Select(file => file.Replace("First-game", "Second-game")).Order()];
        Assert.Equal(expected, Files(copy.PathOnDisk));
        Assert.Contains("Docs/design.md", expected);
        Assert.DoesNotContain(expected, file => file.StartsWith("Library/") || file.StartsWith("bin/") || file.StartsWith("Export/") || file.StartsWith("MacRelease/")
            || file.StartsWith(".git/") || file.StartsWith(".vscode/") || file is "Scripts.csproj" or "Second-game.slnx" or ".editor-layout.ini");

        // The same scene, apart from the namespace and the GUID of each asset.
        var (oldId, newId) = (Id(original), Id(copy));
        Assert.NotEqual(oldId, newId);
        var before = File.ReadAllText(Scene(original)).Replace(oldId, newId).Replace("FirstGame.", "SecondGame.");
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(before), JsonNode.Parse(File.ReadAllText(Scene(copy)))));
        Assert.Equal(File.ReadAllText(Script(original)).Replace("namespace FirstGame", "namespace SecondGame"), File.ReadAllText(Script(copy)));
        Assert.Empty(new ProjectAssets(copy.Assets).MissingReferences());

        static string Id(Workspace project) => (string)JsonNode.Parse(File.ReadAllText(Path.Combine(project.Assets, "Mannequin.gltf.meta")))!["guid"]!;
        static string Scene(Workspace project) => Path.Combine(project.PathOnDisk, "Scenes/Main.scene.json");
        static string Script(Workspace project) => Path.Combine(project.Assets, "Scripts/ThirdPersonPlayer.cs");
    }

    [Fact]
    public void ATemplateTravelsAsAZipWithOrWithoutAFolderInside()
    {
        var project = _templates.Create("empty", At("project"), "Zipped");
        var zip = At("shared.zip");
        Assert.Equal(zip, _templates.Save(project, new("Shared"), output: zip));
        Assert.Equal("Direct", _templates.Create(zip, At("direct"), "Direct").Settings.Name);

        var wrapped = At("wrapped.zip");
        ZipFile.CreateFromDirectory(_templates.Find("empty").Folder, wrapped, CompressionLevel.Fastest, includeBaseDirectory: true);
        Assert.False(_templates.Import(wrapped).Shipped);
        Assert.Equal(2, _templates.List().Count(template => template.Manifest.Name == "Empty"));

        var plain = At("plain.zip");
        ZipFile.CreateFromDirectory(Path.Combine(project.PathOnDisk, "Scenes"), plain);
        Assert.Contains("template.json", Assert.Throws<InvalidDataException>(() => _templates.Import(plain)).Message);
        Assert.Single(Directory.GetDirectories(_templates.UserFolder));
    }

    [Fact]
    public void RenamingTheNamespaceLeavesOtherTextAlone()
    {
        var project = _templates.Create("empty", At("source"), "Source");
        File.WriteAllText(Path.Combine(project.Assets, "Scripts/Mixed.cs"), """
            using static Source.Tools.Maths;
            using Alias = Source.Mixed;
            namespace Source.Tools { public static class Maths { public const int One = 1; } }
            namespace Source
            {
                // Source control and Source.txt stay.
                public sealed class Mixed : Vultured.Behaviour
                {
                    public object? Source;
                    public string Name = typeof(global::Source.Mixed).Name + nameof(Source) + Source?.ToString();
                    public string Type = "Source.Mixed";
                }
            }
            """);
        var saved = _templates.Save(project, new("Source"));
        var copy = _templates.Create(saved, At("copy"), "class");
        Assert.Equal("""
            using static ClassGame.Tools.Maths;
            using Alias = ClassGame.Mixed;
            namespace ClassGame.Tools { public static class Maths { public const int One = 1; } }
            namespace ClassGame
            {
                // Source control and Source.txt stay.
                public sealed class Mixed : Vultured.Behaviour
                {
                    public object? Source;
                    public string Name = typeof(global::ClassGame.Mixed).Name + nameof(Source) + Source?.ToString();
                    public string Type = "ClassGame.Mixed";
                }
            }
            """.Replace("ClassGame", TemplateProject.NamespaceFor("class")), File.ReadAllText(Path.Combine(copy.Assets, "Scripts/Mixed.cs")));
    }

    [Fact]
    public void ASavedSceneFollowsTheNamespaceOfANameWithAccents()
    {
        var project = _templates.Create("starter-3d", At("source"), "Città");
        project.Edit("Main", null, scene => scene.Root.Add(new Node("Saved by the editor")));
        Assert.DoesNotContain("Città.", File.ReadAllText(Path.Combine(project.PathOnDisk, "Scenes/Main.scene.json")));

        var copy = _templates.Create(_templates.Save(project, new("Accents")), At("copy"), "Other");

        var cube = SceneEditing.Traverse(copy.Load("Main").Scene.Root).Single(node => node.Behaviours.Count > 0);
        Assert.Equal(["Other.Rotate"], cube.Behaviours);
        Assert.NotNull(cube.StoredBehaviourField("Other.Rotate", "Speed"));
    }

    [Fact]
    public async Task ATemplateCarriesTheInputMapAndThePresetsWithTheirReferences()
    {
        var original = _templates.Create("third-person-character", At("original"), "First game");
        var tools = new EditorTools(original);
        await tools.Execute("input_map_write", JsonSerializer.SerializeToElement(new { asset = "Game.input.json" }), CancellationToken.None);
        await tools.Execute("input_map_use", JsonSerializer.SerializeToElement(new { asset = "Game.input.json" }), CancellationToken.None);
        var assets = new ProjectAssets(original.Assets);
        var renderer = SceneEditing.Traverse(original.Load("Main").Scene.Root)
            .First(node => node.Components?.MeshRenderer?.Mesh?.StartsWith("glb:") == true).Components!.MeshRenderer!;
        var type = ComponentEditing.Find("meshRenderer");
        ComponentPresets.SetDefault(assets, type, ComponentPresets.Save(assets, "Hero", type, renderer, overwrite: false));

        var copy = _templates.Create(_templates.Save(original, new("With input")), At("copy"), "Second game");

        Assert.Equal(original.ReadInputMap(original.Settings)!.Sets.Length, copy.ReadInputMap(copy.Settings)!.Sets.Length);
        var preset = ComponentPresets.DefaultFor(type, new ProjectAssets(copy.Assets))!;
        Assert.Equal("Hero", preset.Name);
        var hero = new Node("Hero");
        ComponentEditing.AddDefault(hero, type, new ProjectAssets(copy.Assets));
        Assert.Contains(SceneEditing.Traverse(copy.Load("Main").Scene.Root), node => node.Components?.MeshRenderer == hero.Components!.MeshRenderer);
        Assert.Empty(new ProjectAssets(copy.Assets).MissingReferences());
    }

    [Theory]
    [InlineData("My game", "MyGame")]
    [InlineData("3D world", "_3DWorld")]
    [InlineData("Scene", "SceneGame")]
    [InlineData("System", "SystemGame")]
    [InlineData("!!!", "Scripts")]
    [InlineData("città 2", "Città2")]
    public void TheNamespaceComesFromTheProjectName(string name, string expected) => Assert.Equal(expected, TemplateProject.NamespaceFor(name));

    [Fact]
    public void CreatingNeverOverwritesAndLeavesNothingBehindWhenItFails()
    {
        var folder = Directory.CreateDirectory(At("taken")).FullName;
        File.WriteAllText(Path.Combine(folder, ".gitignore"), "mine");
        _templates.Create("empty", folder, "Taken");
        Assert.Equal("mine", File.ReadAllText(Path.Combine(folder, ".gitignore")));
        Assert.Throws<IOException>(() => _templates.Create("empty", folder, "Again"));

        // Models put in Assets beforehand stay, and only a file of the template that is there already stops it.
        var filled = Directory.CreateDirectory(At("filled/Assets")).Parent!.FullName;
        File.WriteAllText(Path.Combine(filled, "Assets/tree.txt"), "mine");
        _templates.Create("empty", filled, "Filled");
        Assert.Equal("mine", File.ReadAllText(Path.Combine(filled, "Assets/tree.txt")));
        Assert.True(File.Exists(Path.Combine(filled, "Scenes/Main.scene.json")));

        var busy = Directory.CreateDirectory(At("busy/Scenes")).Parent!.FullName;
        File.WriteAllText(Path.Combine(busy, "Scenes/Main.scene.json"), "mine");
        Assert.Contains("already exists", Assert.Throws<IOException>(() => _templates.Create("empty", busy, "Busy")).Message);
        Assert.Equal(["Scenes/Main.scene.json"], Files(busy));
        Assert.DoesNotContain(_root.GetDirectories(), entry => entry.Name.Contains(".new-"));
    }

    [Fact]
    public void ATemplateForANewerEngineSaysSoAndADamagedOneIsLeftOut()
    {
        var project = _templates.Create("empty", At("project"), "Later");
        var saved = _templates.Save(project, new("Later", MinimumEngine: "99.0"));
        Assert.Contains("99.0", _templates.Find("later").Problem);
        Assert.Throws<NotSupportedException>(() => _templates.Create("later", At("never"), "Never"));
        Assert.False(Directory.Exists(At("never")));

        File.WriteAllText(Path.Combine(saved, "template.json"), "{ broken");
        Assert.All(_templates.List(), template => Assert.True(template.Shipped));
        Assert.Contains("starter-3d", Assert.Throws<ArgumentException>(() => _templates.Find("later")).Message);
    }

    [Fact]
    public async Task CommandsListTemplatesAndCreateProjectsWithoutAnOpenOne()
    {
        var tools = new EditorTools(new Workspace(At("nowhere")));
        var list = await Call("template_list", "{}");
        Assert.Contains(list["templates"]!.AsArray(), item => (string)item!["template"]! == "driving" && !(bool)item["web"]!);

        var folder = At("made");
        var made = await Call("project_create", JsonSerializer.Serialize(new { name = "Made here", directory = folder, template = "First-person walk" }));
        Assert.Equal(folder, (string)made["directory"]!);
        Assert.Equal("MadeHere", new Workspace(folder).Settings.ScriptNamespace);
        Assert.True(File.Exists(Path.Combine(folder, "Scripts.csproj")));

        var output = At("exported.zip");
        tools = new EditorTools(new Workspace(folder));
        await Call("project_save_template", JsonSerializer.Serialize(new { name = "Exported", web = true, tags = new[] { "One" }, output }));
        using var archive = ZipFile.OpenRead(output);
        using var reader = new StreamReader(archive.GetEntry("template.json")!.Open());
        Assert.True((bool)JsonNode.Parse(reader.ReadToEnd())!["web"]!);

        async Task<JsonNode> Call(string name, string arguments) =>
            JsonSerializer.SerializeToNode(await tools.Execute(name, JsonDocument.Parse(arguments).RootElement, CancellationToken.None), Workspace.Json)!;
    }

    [Fact]
    public void AnImageIsCroppedToTheCardAndAveraged()
    {
        // Four columns of one row: the outer two fall outside a square.
        byte[] source = [9, 9, 9, 255, 10, 20, 30, 255, 20, 40, 60, 255, 9, 9, 9, 255, 9, 9, 9, 255, 30, 60, 90, 255, 40, 80, 120, 255, 9, 9, 9, 255];
        Assert.Equal([25, 50, 75, 255], TemplatePreviews.Fit(source, 4, 2, 1, 1));
    }

    private string At(string name) => Path.Combine(_root.FullName, name);

    private static void Write(Workspace project, string file, string text)
    {
        var path = Path.Combine(project.PathOnDisk, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static string[] Files(string folder) =>
        [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(folder, file).Replace('\\', '/')).Order()];
}
