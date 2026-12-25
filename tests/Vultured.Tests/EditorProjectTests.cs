using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Xml.Linq;
using Vultured.Editor;
using Silk.NET.Input;

namespace Vultured.Tests;

public sealed class EditorProjectTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("vultured project tests ");

    [Fact]
    public void UpdatingProjectSettingsKeepsManifestFilename()
    {
        var project = NewProject("Sample App", demo: false);
        Assert.Equal(["Main Camera", "Sun"], project.Load("Main").Scene.Root.Children.Select(node => node.Name));
        project.CreateScene("Level2", demo: true);
        var original = project.ProjectFile;
        var previous = new ProjectSettings("Sample App", "Main", Window: new(800, 600, 1),
            Build: new(Version: "1.2.3", Scenes: ["Main", "Level2"]), Layers: new(["Default", "Player"], ["Enemy"]));
        File.WriteAllText(original, JsonSerializer.Serialize(previous, Workspace.Json));

        var basis = ProjectDraft.From(project.Settings);
        project.UpdateProject(basis, basis with { Name = "New App", Version = "2.0.0-beta.1", Startup = "Level2", Window = new(1000, 800, 4), Bindings = "Jump=Space" });
        var updated = new Workspace(project.PathOnDisk).Settings;
        Assert.Equal(original, project.ProjectFile);
        Assert.Equal("New App", updated.Name);
        Assert.Equal("2.0.0-beta.1", updated.ReleaseVersion);
        Assert.Equal("Level2", updated.StartupScene);
        Assert.Equal(Key.Space, updated.Input!["Jump"]);
        Assert.Equal(previous.Build!.Scenes, updated.Build!.Scenes);
        Assert.Equal(previous.Layers!.Names, updated.Layers!.Names);
    }

    [Fact]
    public void Saving_the_project_page_keeps_what_another_program_changed_since_it_was_opened()
    {
        var project = NewProject("Shared", demo: false);
        var opened = ProjectDraft.From(project.Settings);
        project.UpdateProject(opened, opened with { Version = "1.4.0", Window = opened.Window with { FrameRateCap = 60 } });
        project.UpdateOptions(options => options with { HighContrast = true });

        var saved = project.UpdateProject(opened, opened with { Name = "Mine", Window = opened.Window with { Width = 1000 } });

        Assert.Equal(("Mine", "1.4.0", 1000, 60, true), (saved.Name, saved.ReleaseVersion, saved.Window!.Width, saved.Window.FrameRateCap, saved.Options!.HighContrast));
    }

    [Fact]
    public void A_project_page_with_one_bad_value_writes_nothing()
    {
        var project = NewProject("Whole", demo: false);
        var before = File.ReadAllText(project.ProjectFile);
        var opened = ProjectDraft.From(project.Settings);
        Assert.ThrowsAny<Exception>(() => project.UpdateProject(opened, opened with { Name = "Half", InputMap = "Input/Missing.input.json" }));
        Assert.Equal(before, File.ReadAllText(project.ProjectFile));
    }

    [Fact]
    public void Layer_edits_join_those_saved_by_another_program()
    {
        ProjectLayers opened = new(["Default", "", ""], []);
        var merged = DraftMerge.Onto(opened, opened with { Names = ["Default", "Player", ""] }, new(["Default", "", "Enemy"], ["Boss"]));
        Assert.Equal(["Default", "Player", "Enemy"], merged.Names);
        Assert.Equal(["Boss"], merged.Tags);
    }

    [Fact]
    public void Tags_and_sorting_layers_merge_by_name()
    {
        ProjectLayers opened = new(["Default"], ["Enemy", "Pickup"]) { SortingLayers = ["Back", "Default", "Front"] };
        // One tag renamed here and one added there; both lists stay as long as before for one of them.
        var merged = DraftMerge.Onto(opened, opened with { Tags = ["Foe", "Pickup"] }, opened with { Tags = ["Enemy", "Pickup", "Door"] });
        Assert.Equal(["Foe", "Pickup", "Door"], merged.Tags);
        merged = DraftMerge.Onto(opened, opened with { Tags = ["Enemy", "Coin"] }, opened with { Tags = ["Boss", "Pickup"] });
        Assert.Equal(["Boss", "Coin"], merged.Tags.Order());

        // A new order here, and a new layer there.
        merged = DraftMerge.Onto(opened, opened with { SortingLayers = ["Default", "Back", "Front"] }, opened with { SortingLayers = ["Back", "Default", "Walls", "Front"] });
        Assert.Equal(["Default", "Walls", "Back", "Front"], merged.SortingLayers!);
        var plain = opened with { SortingLayers = null };
        merged = DraftMerge.Onto(plain, plain with { SortingLayers = ["Default", "Front"] }, plain with { SortingLayers = ["Back", "Default"] });
        Assert.Equal(["Back", "Default", "Front"], merged.SortingLayers!);
    }

    [Fact]
    public void Quality_tiers_and_keys_merge_by_name()
    {
        var project = NewProject("Tiers", demo: false);
        var settings = ProjectDraft.From(project.Settings);
        QualityTier low = new("Low"), high = new("High");
        var opened = settings with { Quality = new() { Tiers = [low, high] }, Bindings = "Jump=Space\nFire=F" };
        var merged = DraftMerge.Onto(opened, opened with { Quality = new() { Tiers = [high, low] }, Bindings = "Jump=Enter\nFire=F" },
            opened with { Quality = new() { Tiers = [low with { ResolutionScale = 0.5f }, high] }, Bindings = "Jump=Space\nFire=G\nOpen=E" });
        Assert.Equal([("High", 1f), ("Low", 0.5f)], merged.Quality.Tiers!.Select(tier => (tier.Name, tier.ResolutionScale)));
        Assert.Equal("Jump=Enter\nFire=G\nOpen=E", merged.Bindings);
    }

    [Fact]
    public void LauncherCanRecoverFromARejectedManifestWithoutTouchingIt()
    {
        var project = NewProject("Unsupported");
        var file = project.ProjectFile;
        var unsupported = JsonSerializer.Serialize(project.Settings with { Version = 999 }, Workspace.Json);
        File.WriteAllText(file, unsupported);
        Assert.Null(ProjectForm.Submit(project.PathOnDisk, out var error));
        Assert.Contains("unsupported project manifest", error);
        Assert.Equal(unsupported, File.ReadAllText(file));
        var other = NewProject("Good");
        Assert.Equal(other.PathOnDisk, ProjectForm.Submit($"\"{other.ProjectFile}\"", out error)?.PathOnDisk);
        Assert.Empty(error);
    }

    [Fact]
    public void LauncherRejectsInvalidFoldersAndKeepsExistingContent()
    {
        var path = Path.Combine(_root.FullName, "Existing");
        Directory.CreateDirectory(path);
        var marker = Path.Combine(path, "notes.txt");
        File.WriteAllText(marker, "keep");
        Assert.Null(ProjectForm.Submit(_root.FullName, out var error, "Existing"));
        Assert.Contains("empty project folder", error);
        Assert.Equal("keep", File.ReadAllText(marker));
        Assert.Single(Directory.EnumerateFileSystemEntries(path));
        Assert.Null(ProjectForm.Submit(" ", out error));
        Assert.NotEmpty(error);
        Assert.Null(ProjectForm.Submit(path, out error));
        Assert.Contains(".vulturedproj", error);
    }

    [Fact]
    public void LauncherCreatesTheChosenTemplateInThePreviewedFolder()
    {
        var result = ProjectForm.Submit(_root.FullName, out var error, "Demo 1", template: "empty");
        Assert.Empty(error);
        Assert.NotNull(result);
        Assert.Equal(Path.Combine(_root.FullName, "Demo-1"), result.PathOnDisk);
        Assert.Equal(["Main Camera", "Sun"], result.Load("Main").Scene.Root.Children.Select(node => node.Name));
        Assert.Equal(["Assets/Scripts/Rotate.cs"], new ScriptSources(result).List());
    }

    [Fact]
    public void RecentsDeduplicateAndUseMostRecentName()
    {
        var first = NewProject("First");
        var second = NewProject("Second");
        var file = Path.Combine(_root.FullName, "Preferences", "recent.json");
        var recents = new RecentProjects(file);
        Assert.Empty(recents.Read());
        recents.Remember(first, first.Settings);
        recents.Remember(second, second.Settings);
        recents.Remember(first, first.Settings with { Name = "Renamed" });
        var saved = new RecentProjects(file).Read();
        Assert.Equal([("Renamed", first.PathOnDisk), ("Second", second.PathOnDisk)],
            saved.Select(entry => (entry.Name, entry.Folder)));
        Assert.All(saved, entry => Assert.NotNull(entry.LastOpened));
        Assert.True(saved[0].LastOpened >= saved[1].LastOpened);
    }

    [Fact]
    public void ForgettingARecentKeepsTheOthersAndTheProject()
    {
        var first = NewProject("First");
        var second = NewProject("Second");
        var recents = new RecentProjects(Path.Combine(_root.FullName, "Preferences", "recent.json"));
        recents.Remember(first, first.Settings);
        recents.Remember(second, second.Settings);
        recents.Forget(first.PathOnDisk.ToUpperInvariant() == first.PathOnDisk || !OperatingSystem.IsWindows()
            ? first.PathOnDisk : first.PathOnDisk.ToUpperInvariant());
        Assert.Equal([second.PathOnDisk], recents.Read().Select(entry => entry.Folder));
        Assert.True(Directory.Exists(first.PathOnDisk));
    }

    [Theory]
    [InlineData(0, "Today")]
    [InlineData(1, "Yesterday")]
    [InlineData(4, "4 days ago")]
    public void RecentDatesReadAsDaysAgo(int days, string expected)
    {
        var today = new DateTime(2026, 12, 9);
        Assert.Equal(expected, ProjectLauncher.When(new DateTimeOffset(today.AddDays(-days).AddHours(12)), today));
    }

    [Fact]
    public void BindingsCanBeReadReplacedAndRemovedAtRuntime()
    {
        var bindings = new InputBindings(key => key == Key.Space);
        bindings.Set("Jump", Key.Enter);
        Assert.False(bindings.IsDown("Jump"));
        bindings.Set("Jump", Key.Space);
        Assert.Equal(Key.Space, bindings.Get("Jump"));
        Assert.True(bindings.IsDown("Jump"));
        Assert.True(bindings.Remove("Jump"));
        Assert.False(bindings.IsDown("Jump"));
        Assert.Throws<ArgumentException>(() => bindings.Set("Jump", Key.Unknown));
    }

    [Fact]
    public async Task PlaySharesTheEditorBuildOnlyWhileTheScriptSnapshotMatches()
    {
        var project = NewProject("Play");
        var sources = new ScriptSources(project);
        const string file = "Assets/Spinner.cs";
        const string source = "public class Spinner : Vultured.Behaviour { }";
        sources.Write(file, source, overwrite: false);
        using var session = new CancellationTokenSource(System.TimeSpan.FromMinutes(2));
        var startup = sources.CompileForEditor(session.Token);
        var play = sources.CompileForEditor(session.Token);
        var artifact = await startup;
        Assert.Same(artifact, await play);
        Assert.Same(artifact, await sources.CompileForEditor(session.Token));

        var path = Path.Combine(project.PathOnDisk, file);
        var modified = File.GetLastWriteTimeUtc(path);
        sources.Write(file, source.Replace("Spinner", "Rotator"), overwrite: true);
        File.SetLastWriteTimeUtc(path, modified);
        var updated = await sources.CompileForEditor(session.Token);
        var assembly = new ScriptAssembly(updated.Assembly);
        try { Assert.Equal(["Rotator"], assembly.Types); }
        finally { assembly.Unload(); }

        sources.Move(file, "Assets/Test/Spinner.cs");
        Assert.NotSame(updated, await sources.CompileForEditor(session.Token));
        sources.Delete("Assets/Test/Spinner.cs");
        Assert.Null((await sources.CompileForEditor(session.Token)).Assembly);
    }

    [Fact]
    public async Task GeneratedSolutionBuildsSameSourcesAndReportsSameCompilerErrors()
    {
        var project = NewProject("Script Sample");
        var solution = ProjectIde.Generate(project, useVulturedSource: false);
        var sources = new ScriptSources(project);
        sources.Create("Rotate");
        sources.Write("Assets/Scripts/Nested/Probe.cs", """
            using Vultured;
            using Silk.NET.Input;

            public class Probe : Behaviour
            {
                private readonly List<Key> _keys = [Key.Space];
                public override void Start() => App.InputBindings.Set("Jump", _keys[0]);
            }
            """, overwrite: false);
        // A script next to its assets under Assets/ belongs to both builds; a C# file outside Assets/ to neither.
        sources.Write("Assets/Enemies/Zombie/Lurch.cs", "public class Lurch : Vultured.Behaviour { }", overwrite: false);
        File.WriteAllText(Path.Combine(project.PathOnDisk, "Ignored.cs"), "#error not a game script");
        using var timeout = new CancellationTokenSource(System.TimeSpan.FromMinutes(2));
        var built = await Build(solution, timeout.Token);
        Assert.True(built.ExitCode == 0, built.Output);
        var artifact = await sources.Compile(timeout.Token);
        var dll = Path.Combine(project.PathOnDisk, "bin", "Debug", "net11.0", "Vultured.Scripts.dll");
        var binaries = new[] { File.ReadAllBytes(dll), artifact.Assembly! };
        foreach (var bytes in binaries)
        {
            var assembly = new ScriptAssembly(bytes);
            try { Assert.Equal(["Lurch", "Probe", "Scripts.Rotate"], assembly.Types); }
            finally { assembly.Unload(); }
            using var pe = new PEReader(new MemoryStream(bytes));
            var pdb = pe.ReadDebugDirectory().Single(entry => entry.Type == DebugDirectoryEntryType.EmbeddedPortablePdb);
            using var provider = pe.ReadEmbeddedPortablePdbDebugDirectoryData(pdb);
            var reader = provider.GetMetadataReader();
            var paths = reader.Documents.Select(handle => reader.GetString(reader.GetDocument(handle).Name).Replace('\\', '/'));
            Assert.Contains(Path.Combine(project.Assets, "Scripts", "Nested", "Probe.cs").Replace('\\', '/'), paths);
            Assert.Contains(Path.Combine(project.Assets, "Enemies", "Zombie", "Lurch.cs").Replace('\\', '/'), paths);
        }

        sources.Write("Assets/Nested/Bad.cs", "public class Bad { public MissingType Field; }", overwrite: false);
        var ideError = await Build(solution, timeout.Token);
        Assert.NotEqual(0, ideError.ExitCode);
        Assert.Contains("CS0246", ideError.Output);
        var runtimeError = await Assert.ThrowsAsync<ScriptCompileException>(() => sources.Compile(timeout.Token));
        Assert.Contains("CS0246", runtimeError.Message);
        Assert.Contains(Path.Combine(project.Assets, "Nested", "Bad.cs"), runtimeError.Message);
    }

    [Fact]
    public async Task A_behaviour_file_created_in_the_asset_browser_attaches_to_a_node()
    {
        var project = NewProject("Browser Script");
        var sources = new ScriptSources(project);
        Assert.Equal("Scripts/Gameplay", new ProjectAssets(project.Assets).NewFolder("Scripts", "Gameplay"));
        sources.Create("Spinner", "Assets/Scripts/Gameplay");
        Assert.Equal(["Assets/Scripts/Gameplay/Spinner.cs"], sources.List());

        var file = project.Load("Main");
        var cube = SceneEditing.Add(file.Scene, null, "Cube", "Crate");
        var refusal = Assert.Throws<InvalidOperationException>(() => ScriptSources.Attach(file.Scene, [cube], "Assets/Scripts/Gameplay/Spinner.cs", []));
        Assert.Contains("compile", refusal.Message);

        using var timeout = new CancellationTokenSource(System.TimeSpan.FromMinutes(2));
        var artifact = await sources.Compile(timeout.Token);
        var assembly = new ScriptAssembly(artifact.Assembly);
        string[] types;
        try { types = assembly.Types; }
        finally { assembly.Unload(); }

        Assert.Equal("Scripts.Spinner", ScriptSources.Attach(file.Scene, [cube], "Assets/Scripts/Gameplay/Spinner.cs", types));
        project.Save("Main", file.Scene, file.Revision);
        var saved = SceneEditing.Find(project.Load("Main").Scene, cube.Id);
        Assert.Equal(["Scripts.Spinner"], saved.Behaviours);
    }

    [Fact]
    public async Task A_behaviour_under_an_Assets_subfolder_attaches_survives_reload_and_runs()
    {
        var project = NewProject("Assets Script");
        var sources = new ScriptSources(project);
        sources.Create("Foo", "Assets/Sub");
        Assert.Equal(["Assets/Sub/Foo.cs"], sources.List());
        // Scripts are not assets: nothing imports, cooks or gives them metadata.
        Assert.DoesNotContain(new ProjectAssets(project.Assets).ListFiles(), key => key.EndsWith(".cs", StringComparison.Ordinal));
        Assert.False(ProjectAssets.HasNativeAsset("Sub/Foo.cs"));
        // One name, one class: a second Foo anywhere would claim Scripts.Foo too.
        Assert.Throws<IOException>(() => sources.Create("Foo"));

        var file = project.Load("Main");
        var cube = SceneEditing.Add(file.Scene, null, "Cube", "Crate");
        Assert.Equal("Scripts.Foo", ScriptSources.Attach(file.Scene, [cube], "Assets/Sub/Foo.cs", await CompiledTypes(sources)));
        project.Save("Main", file.Scene, file.Revision);

        var reloaded = project.Load("Main").Scene;
        Assert.Equal(["Scripts.Foo"], SceneEditing.Find(reloaded, cube.Id).Behaviours);
        Assert.True(await RunsBehaviour(sources, reloaded, cube.Id));
        Assert.Empty(Directory.EnumerateFiles(project.Assets, "*.meta", SearchOption.AllDirectories));
    }

    [Fact]
    public void Renaming_a_script_renames_its_type_in_every_scene_and_prefab()
    {
        var project = NewProject("Renamed Script");
        var sources = new ScriptSources(project);
        const string source = "using Vultured;\nnamespace Game.Doors;\npublic sealed class Door : Behaviour\n{\n    public Door() { }\n    public float Speed;\n    static Door() { }\n}\n";
        sources.Write("Assets/Door.cs", source, overwrite: false);
        sources.Write("Assets/Key.cs", "namespace Game.Doors; public static class Key { public static Door Find() => null!; }", overwrite: false);
        // Its own name is not the type.
        var node = new Node("Door");
        node.Behaviours.AddRange(["Game.Doors.Door", "Game.Doors.DoorBell"]);
        node.BehaviourFields = new() { ["Game.Doors.Door"] = new() { ["Speed"] = 2 } };
        var main = project.Load("Main");
        main.Scene.Root.Add(node);
        project.Prefabs.Create("Door.prefab.json", node);
        project.Prefabs.Instantiate(main.Scene, "Door.prefab.json");
        project.Save("Main", main.Scene, main.Revision);
        project.Save("Other", main.Scene, null);

        sources.Move("Assets/Door.cs", "Assets/Gate.cs");

        Assert.Equal(source.Replace("class Door", "class Gate").Replace("Door()", "Gate()"), sources.Read("Assets/Gate.cs"));
        Assert.Equal(["Assets/Key.cs"], sources.Naming("Door"));
        foreach (var scene in new[] { "Main", "Other" })
        {
            var doors = SceneEditing.Traverse(project.Load(scene).Scene.Root).Where(each => each.Behaviours.Count > 0).ToArray();
            Assert.Equal(2, doors.Length);
            Assert.All(doors, door =>
            {
                Assert.Equal(["Game.Doors.Gate", "Game.Doors.DoorBell"], door.Behaviours);
                Assert.Equal(2, door.BehaviourFields!["Game.Doors.Gate"]["Speed"]!.GetValue<int>());
            });
            Assert.DoesNotContain("Game.Doors.Door\"", Workspace.Read(project.ScenePath(scene)));
        }
        Assert.DoesNotContain("Game.Doors.Door\"", File.ReadAllText(Path.Combine(project.Assets, "Door.prefab.json")));
    }

    [Fact]
    public async Task Moving_a_script_between_Assets_folders_keeps_the_node_reference()
    {
        var project = NewProject("Moved Script");
        var sources = new ScriptSources(project);
        sources.Create("Wander");
        var file = project.Load("Main");
        var cube = SceneEditing.Add(file.Scene, null, "Cube", "Crate");
        ScriptSources.Attach(file.Scene, [cube], "Assets/Scripts/Wander.cs", await CompiledTypes(sources));
        project.Save("Main", file.Scene, file.Revision);

        Assert.Equal("Assets/Enemies/Wander.cs", sources.Move("Assets/Scripts/Wander.cs", "Assets/Enemies/Wander.cs"));
        Assert.Equal(["Assets/Enemies/Wander.cs"], sources.List());
        Assert.True(await RunsBehaviour(sources, project.Load("Main").Scene, cube.Id));

        sources.Move("Assets/Enemies/Wander.cs", "Assets/Scripts/AI/Wander.cs");
        Assert.Equal(["Assets/Scripts/AI/Wander.cs"], sources.List());
        Assert.True(await RunsBehaviour(sources, project.Load("Main").Scene, cube.Id));

        // A rename keeps file and class in step, so the drag-and-drop attach still finds it.
        sources.Move("Assets/Scripts/AI/Wander.cs", "Assets/Roam.cs");
        Assert.Contains("class Roam : Behaviour", sources.Read("Assets/Roam.cs"));
        Assert.Equal("Scripts.Roam", ScriptSources.BehaviourType("Assets/Roam.cs", await CompiledTypes(sources)));
        Assert.Throws<ArgumentException>(() => sources.Move("Assets/Roam.cs", "Ignored/Roam.cs"));
        Assert.Throws<ArgumentException>(() => sources.Move("Assets/Roam.cs", "Scripts/Roam.cs"));

        sources.Delete("Assets/Roam.cs");
        Assert.Empty(sources.List());
    }

    [Fact]
    public async Task Export_compiles_every_script_under_Assets()
    {
        var project = NewProject("Exported Scripts");
        var sources = new ScriptSources(project);
        sources.Create("Spin");
        sources.Create("Foo", "Assets/Sub");
        var snapshot = new Workspace(Path.Combine(_root.FullName, "Exported Scripts snapshot"));
        BuildExport.CopyScripts(project, snapshot);
        Assert.Equal(["Assets/Scripts/Spin.cs", "Assets/Sub/Foo.cs"], new ScriptSources(snapshot).List());
        Assert.Equal(["Scripts.Foo", "Scripts.Spin"], await CompiledTypes(new ScriptSources(snapshot)));
    }

    [Fact]
    public void Export_ships_the_assets_scripts_name_in_string_literals()
    {
        var project = NewProject("Scripted Assets", demo: false);
        Directory.CreateDirectory(Path.Combine(project.Assets, "Textures"));
        Directory.CreateDirectory(Path.Combine(project.Assets, "Scripts"));
        foreach (var file in new[] { "spark.png", "Textures/smoke.png", "beep.wav", "unused.png" })
            File.WriteAllBytes(Path.Combine(project.Assets, file), [1]);
        File.WriteAllText(Path.Combine(project.Assets, "Scripts", "Fountain.cs"), """
            public sealed class Fountain : Vultured.Behaviour
            {
                public override void Start()
                {
                    var sprite = App.LoadTexture("spark.png");
                    var smoke = App.LoadTexture("Textures/smoke.png", srgb: false);
                    App.PlaySoundEffect("beep.wav", 0.5f);
                    Vultured.Log.Info("missing.png is not an asset, \"spark.png\" is escaped. See Scripts/Fountain.cs");
                }
            }
            """);

        var keys = BuildExport.ScriptAssetKeys(project, new ProjectAssets(project.Assets));

        Assert.Equal(["Textures/smoke.png", "beep.wav", "spark.png"], keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Export_cooks_a_material_assets_maps_in_the_colour_spaces_the_browser_getters_read()
    {
        // The browser's Material.Albedo, NormalMap and HeightMap open the package image with these kinds.
        var project = NewProject("Material Maps", demo: false);
        foreach (var file in new[] { "stone.png", "stone-normal.png", "stone-height.png" })
            File.WriteAllBytes(Path.Combine(project.Assets, file), Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="));
        var assets = new ProjectAssets(project.Assets);
        assets.WriteMaterial("Stone.material.json",
            new SurfaceSettings { Albedo = "stone.png", NormalMap = "stone-normal.png", HeightMap = "stone-height.png" }, false);

        var cooked = BuildDependencies.ForMaterial("Stone.material.json", assets).ToArray();

        Assert.Contains(new BuildAsset("stone.png", BuildAssetKind.Color), cooked);
        Assert.Contains(new BuildAsset("stone-normal.png", BuildAssetKind.Normal), cooked);
        Assert.Contains(new BuildAsset("stone-height.png", BuildAssetKind.Linear), cooked);
    }

    [Fact]
    public async Task A_project_with_only_Assets_Scripts_compiles_attaches_and_plays_and_ignores_a_stray_Scripts_folder()
    {
        var project = NewProject("Assets Only");
        Assert.True(Directory.Exists(Path.Combine(project.Assets, "Scripts")));
        Assert.False(Directory.Exists(Path.Combine(project.PathOnDisk, "Scripts")));
        var sources = new ScriptSources(project);
        sources.Create("Spin");
        // The old top-level folder is not a script root any more: nothing in it compiles, and the tools refuse it.
        var stray = Directory.CreateDirectory(Path.Combine(project.PathOnDisk, "Scripts")).FullName;
        File.WriteAllText(Path.Combine(stray, "Stray.cs"), "#error the Scripts folder must not compile\npublic class Stray : Vultured.Behaviour { }");
        Assert.Equal(["Assets/Scripts/Spin.cs"], sources.List());
        Assert.Throws<ArgumentException>(() => sources.Read("Scripts/Stray.cs"));
        Assert.Throws<ArgumentException>(() => sources.Create("Other", "Scripts"));
        Assert.Equal(["Assets/**/*.cs", "Tests/**/*.cs"], ScriptProject.Create("").Descendants("Compile").Select(item => (string?)item.Attribute("Include")));

        var types = await CompiledTypes(sources);
        Assert.Equal(["Scripts.Spin"], types);
        var file = project.Load("Main");
        var cube = SceneEditing.Add(file.Scene, null, "Cube", "Crate");
        Assert.Equal("Scripts.Spin", ScriptSources.Attach(file.Scene, [cube], "Assets/Scripts/Spin.cs", types));
        project.Save("Main", file.Scene, file.Revision);
        Assert.True(await RunsBehaviour(sources, project.Load("Main").Scene, cube.Id));
    }

    private static async Task<string[]> CompiledTypes(ScriptSources sources)
    {
        using var timeout = new CancellationTokenSource(System.TimeSpan.FromMinutes(2));
        var assembly = new ScriptAssembly((await sources.Compile(timeout.Token)).Assembly);
        try { return assembly.Types; }
        finally { assembly.Unload(); }
    }

    /// <summary>Starts the scene's behaviours as Play does and reports whether the template turned the node.</summary>
    private static async Task<bool> RunsBehaviour(ScriptSources sources, Scene scene, Guid node)
    {
        using var timeout = new CancellationTokenSource(System.TimeSpan.FromMinutes(2));
        var artifact = await sources.Compile(timeout.Token);
        var services = new AppServices(null!, scene, null!, () => null!, _ => null, _ => null, _ => null, _ => null, _ => null,
            _ => { }, key => key, null!, null!, _ => null);
        using var session = new ScriptSession(scene, null!, services, artifact.Assembly);
        session.Start();
        var time = new Time();
        time.Advance(0.1);
        session.Update(time);
        return SceneEditing.Find(scene, node).Transform.Rotation != System.Numerics.Quaternion.Identity;
    }

    [Fact]
    public async Task GeneratedSolutionCanReferenceAndBuildVulturedSource()
    {
        var project = NewProject("Source Project");
        var solution = ProjectIde.Generate(project);
        var scriptProject = XDocument.Load(Path.Combine(project.PathOnDisk, "Scripts.csproj"));
        // Repository test runs have Vultured.csproj above the test output. Installed test binaries may not.
        Assert.Contains(scriptProject.Descendants("ProjectReference"), item =>
            ((string?)item.Attribute("Include"))?.EndsWith("Vultured.csproj", StringComparison.Ordinal) == true);
        new ScriptSources(project).Create("Move");
        using var timeout = new CancellationTokenSource(System.TimeSpan.FromMinutes(2));
        var built = await Build(solution, timeout.Token);
        Assert.True(built.ExitCode == 0, built.Output);
    }

    private Workspace NewProject(string name, bool demo = true)
    {
        var project = new Workspace(Path.Combine(_root.FullName, name));
        project.Initialize(name, demo);
        return project;
    }

    private static async Task<(int ExitCode, string Output)> Build(string solution, CancellationToken token)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(solution)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in new[] { "build", solution, "--disable-build-servers", "-p:NuGetAudit=false",
                     "-p:RestoreSources=" + Path.GetDirectoryName(solution) })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(token);
        var stderr = process.StandardError.ReadToEndAsync(token);
        try { await process.WaitForExitAsync(token); }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw;
        }
        return (process.ExitCode, (await stdout) + (await stderr));
    }

    public void Dispose() => _root.Delete(recursive: true);
}
