using System.Numerics;
using System.Text.Json;
using Vultured.Editor;

namespace Vultured.Tests;

/// <summary>What the Problems panel and the problems_list command show, and what a script reports to them.</summary>
public sealed class ProblemsTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("vultured problems ");

    public void Dispose() => _root.Delete(recursive: true);

    private Workspace NewProject(string name = "Game")
    {
        var project = new Workspace(Path.Combine(_root.FullName, name));
        project.Initialize(name, demo: false);
        return project;
    }

    private static Node AddNode(Workspace project, string name, Action<Node> edit)
    {
        Node node = null!;
        project.Edit("Main", null, scene =>
        {
            node = SceneEditing.Add(scene, null, "Cube", name);
            edit(node);
            return node.Id;
        });
        return node;
    }

    private static async Task<(JsonElement Result, JsonElement[] Problems)> Call(Workspace project, string operation, string arguments)
    {
        using var json = JsonDocument.Parse(arguments);
        var result = JsonSerializer.SerializeToElement(await new EditorTools(project).Execute(operation, json.RootElement, CancellationToken.None), Workspace.Json);
        return (result, result.TryGetProperty("problems", out var problems) ? [.. problems.EnumerateArray()] : []);
    }

    [Theory]
    [InlineData(@"C:\My Game\Assets\Door.cs(12,5): error CS1002: ; expected", @"C:\My Game\Assets\Door.cs", 12, 5)]
    [InlineData("   at Scripts.Door.Update(Time time) in /home/me/game/Assets/Door.cs:line 31", "/home/me/game/Assets/Door.cs", 31, 0)]
    [InlineData(@"Shader 'glow.glsl (surface)': D:\Game\Assets\glow.glsl:7: error: 'colour' : undeclared", @"D:\Game\Assets\glow.glsl", 7, 0)]
    public void A_message_links_to_the_file_and_line_it_names(string message, string file, int line, int column) =>
        Assert.Equal(new SourceLink(file, line, column), SourceLink.Find(message));

    [Fact]
    public void A_message_without_a_place_has_no_link() => Assert.Null(SourceLink.Find("Saved Main at 12:30:15"));

    [Fact]
    public void Compiler_output_becomes_one_problem_per_diagnostic()
    {
        var root = Path.Combine(_root.FullName, "Game");
        var door = Path.Combine(root, "Assets", "Door.cs");
        var output = $"""
            {door}(12,5): error CS1002: ; expected [Vultured.Scripts]
            {door}(3,9): warning CS0168: The variable 'x' is declared but never used [Vultured.Scripts]

            Build FAILED.

            {door}(12,5): error CS1002: ; expected [Vultured.Scripts]
            """;

        var problems = ScriptDiagnostics.Parse(output, root, failed: true);

        Assert.Equal([("CS1002", "; expected", 12, 5, true), ("CS0168", "The variable 'x' is declared but never used", 3, 9, false)],
            problems.Select(problem => (problem.Code!, problem.Message, problem.Line, problem.Column, problem.BlocksPlay)));
        Assert.All(problems, problem => Assert.Equal("Assets/Door.cs", problem.File));
        // A failure that names no place, such as a missing SDK, is still a problem.
        var unknown = Assert.Single(ScriptDiagnostics.Parse("The SDK is damaged.", root, failed: true));
        Assert.True(unknown is { Message: "The SDK is damaged.", BlocksPlay: true });
    }

    [Fact]
    public void Repeated_problems_count_up_and_what_the_next_check_does_not_find_goes_away()
    {
        var problems = new ProblemList();
        Problem Validation(string handle) => new(ProblemOrigin.Renderer, ProblemSource.Renderer, LogLevel.Error, $"Image {handle} has the wrong layout");
        problems.Add(Validation("0x1f"));
        problems.Add(Validation("0x2a"));
        problems.Replace(ProblemOrigin.Scan, [new(ProblemOrigin.Scan, ProblemSource.Scenes, LogLevel.Error, "a") { Scene = "Main", BlocksPlay = true },
            new(ProblemOrigin.Scan, ProblemSource.Scenes, LogLevel.Warning, "b")]);

        Assert.Equal(new ProblemCounts(Errors: 2, Warnings: 1, Blocking: 1), ProblemList.Count(problems.Items()));
        Assert.Equal(0, ProblemList.Count(problems.Items(), new HashSet<string> { "Level2" }).Blocking);
        Assert.Equal(2, Assert.Single(problems.Items(), problem => problem.Source == ProblemSource.Renderer).Count);

        problems.Replace(ProblemOrigin.Scan, []);
        Assert.Equal(ProblemSource.Renderer, Assert.Single(problems.Items()).Source);
    }

    [Fact]
    public void A_message_below_a_warning_counts_as_the_warning_the_panel_shows() =>
        Assert.Equal(new ProblemCounts(Errors: 0, Warnings: 1, Blocking: 0),
            ProblemList.Count([new(ProblemOrigin.Play, ProblemSource.Scenes, LogLevel.Info, "Door is open")]));

    [Fact]
    public async Task The_command_line_lists_script_errors_until_they_are_fixed_and_then_the_missing_script()
    {
        var project = NewProject();
        var scripts = new ScriptSources(project);
        scripts.Write("Assets/Scripts/Door.cs", "using Vultured;\nnamespace Scripts;\npublic class Door : Behaviour { int x = \"open\"; }", overwrite: false);
        var node = AddNode(project, "Gate", gate => gate.Behaviours.AddRange(["Scripts.Door", "Scripts.Lock"]));

        var (broken, errors) = await Call(project, "problems_list", """{ "source": "Scripts" }""");
        Assert.True(broken.GetProperty("blocking").GetInt32() > 0);
        var error = errors.Single(problem => problem.GetProperty("code").GetString() == "CS0029");
        Assert.Equal(("Assets/Scripts/Door.cs", 3), (error.GetProperty("file").GetString(), error.GetProperty("line").GetInt32()));

        scripts.Write("Assets/Scripts/Door.cs", "using Vultured;\nnamespace Scripts;\npublic class Door : Behaviour { }", overwrite: true);
        var (_, fixedScripts) = await Call(project, "problems_list", "{}");
        var missing = Assert.Single(fixedScripts);
        Assert.Contains("Scripts.Lock", missing.GetProperty("message").GetString());
        Assert.Equal((node.Id, "Main", true), (missing.GetProperty("nodeId").GetGuid(), missing.GetProperty("scene").GetString(), missing.GetProperty("blocksPlay").GetBoolean()));
    }

    [Fact]
    public void The_project_check_finds_missing_assets_invalid_components_and_broken_graphs_and_says_where()
    {
        var project = NewProject();
        var assets = new ProjectAssets(project.Assets);
        assets.WriteMaterial("Broken.material.json", new SurfaceSettings { Graph = new([], Color: 3) }, overwrite: false);
        assets.WriteMaterial("Lost.material.json", new SurfaceSettings(), overwrite: false);
        var decal = AddNode(project, "Poster", node => node.Components = new() { Decal = new DecalSettings { AlbedoTexture = "poster.png" } });
        var wall = AddNode(project, "Wall", node => assets.AssignMaterial(node, "Broken.material.json"));
        var lamp = AddNode(project, "Lamp", node => node.Components = new() { Mirror = new MirrorPlane(), Decal = new DecalSettings { Blend = 4 } });

        var problems = ProjectScan.Run(project, []);

        Problem On(Node node) => Assert.Single(problems, problem => problem.NodeId == node.Id);
        Assert.True(On(decal) is { Source: ProblemSource.References, Scene: "Main", Node: "Poster", BlocksPlay: true });
        Assert.Contains("poster.png", On(decal).Message);
        Assert.True(On(wall) is { Source: ProblemSource.Shaders, BlocksPlay: true });
        Assert.True(On(lamp) is { Source: ProblemSource.Scenes, BlocksPlay: true });
        Assert.Single(problems, problem => problem is { Asset: "Broken.material.json", Source: ProblemSource.Shaders });

        // Without its .meta file a referenced asset leaves only its GUID behind, and the scene cannot load.
        var crate = AddNode(project, "Crate", node => assets.AssignMaterial(node, "Lost.material.json"));
        foreach (var file in Directory.EnumerateFiles(project.Assets, "Lost.material.json*")) File.Delete(file);
        Assert.True(Assert.Single(ProjectScan.Run(project, []), problem => problem.NodeId == crate.Id)
            is { Source: ProblemSource.References, Node: "Crate", BlocksPlay: true });
    }

    [Fact]
    public void The_project_check_reports_what_a_prefab_misses_and_a_scene_it_cannot_read()
    {
        var project = NewProject();
        var node = AddNode(project, "Turret", turret => turret.Behaviours.Add("Scripts.Aim"));
        project.Prefabs.Create("Turret.prefab.json", node);
        File.WriteAllText(Path.Combine(project.PathOnDisk, "Scenes", "Level2.scene.json"), """{ "version": 9999 }""");

        var problems = ProjectScan.Run(project, []);

        Assert.Single(problems, problem => problem is { Asset: "Turret.prefab.json", Node: "Turret", Source: ProblemSource.References });
        Assert.Single(problems, problem => problem is { Scene: "Level2", Source: ProblemSource.Scenes, BlocksPlay: true });
        // While the scripts do not compile nothing can tell which behaviours are missing.
        Assert.DoesNotContain(ProjectScan.Run(project, null), problem => problem.Source == ProblemSource.References);
    }

    [Fact]
    public void The_project_check_blames_only_the_prefab_node_that_names_the_missing_asset()
    {
        var project = NewProject();
        Directory.CreateDirectory(Path.Combine(project.Assets, "old"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Assets", "AssetFormats", "swatch.png"), Path.Combine(project.Assets, "old", "wall.png"));
        var root = AddNode(project, "Room", _ => { });
        project.Edit("Main", null, scene =>
        {
            var room = SceneEditing.Find(scene, root.Id);
            foreach (var (name, image) in new[] { ("Broken", "wall.png"), ("AlsoBroken", "wall.png"), ("Innocent", "old/wall.png") })
                room.Add(new Node(name) { Components = new() { Sprite = new() { Texture = image } } });
            return root.Id;
        });
        project.Prefabs.Create("Room.prefab.json", SceneEditing.Find(project.Load("Main").Scene, root.Id));

        var list = new ProblemList();
        list.ReplaceScan(ProjectScan.Run(project, []));

        Assert.Equal(["AlsoBroken", "Broken"], list.Items().Where(problem => problem.Asset == "Room.prefab.json").Select(problem => problem.Node!).Order());
        Assert.Equal(["AlsoBroken", "Broken"], list.Items().Where(problem => problem.Scene == "Main").Select(problem => problem.Node!).Order());
    }

    /// <summary>The assets the 2D, audio and post features added. None of them stops the project from opening.</summary>
    [Fact]
    public async Task Sheets_tilesets_sounds_and_colour_tables_that_cannot_be_read_are_listed_until_they_are_fixed()
    {
        var project = NewProject();
        var assets = new ProjectAssets(project.Assets);
        string At(string key) => Path.Combine(project.Assets, key);
        PngEncoder.Save(At("knight.png"), 8, 8, Enumerable.Repeat((byte)255, 256).ToArray());
        File.WriteAllText(At("knight.json"), "{ \"frames\": 3 }");
        var meta = assets.Metadata("knight.png");
        Workspace.Write(At("knight.png.meta"), JsonSerializer.Serialize(
            meta with { Settings = meta.Settings with { Sprites = new() { Aseprite = "knight.json" } } }, Workspace.Json));
        File.WriteAllText(At("World.tileset"), "{ \"tiles\": 3 }");
        File.WriteAllText(At("theme.ogg"), "not a sound");
        PngEncoder.Save(At("photo.png"), 8, 8, new byte[256]);
        var scene = project.Load("Main");
        scene.Scene.Rendering.PostProcessing.Lut = "photo.png";
        project.Save(scene.Name, scene.Scene, scene.Revision);

        var (_, problems) = await Call(project, "problems_list", "{}");
        Assert.Equal(["World.tileset", "knight.png", "theme.ogg"], problems.Where(problem => problem.TryGetProperty("asset", out _))
            .Select(problem => problem.GetProperty("asset").GetString()!).Order(StringComparer.Ordinal));
        var table = Assert.Single(problems, problem => problem.GetProperty("message").GetString()!.StartsWith("Color grading", StringComparison.Ordinal));
        Assert.Equal(("Main", false), (table.GetProperty("scene").GetString(), table.GetProperty("blocksPlay").GetBoolean()));

        assets.SetImportSettings("knight.png", new());
        File.WriteAllText(At("World.tileset"), new Tileset().ToJson());
        File.Delete(At("theme.ogg"));
        scene = project.Load("Main");
        scene.Scene.Rendering.PostProcessing.Lut = null;
        project.Save(scene.Name, scene.Scene, scene.Revision);
        Assert.Empty((await Call(project, "problems_list", "{}")).Problems);
    }

    [Fact]
    public async Task An_atlas_or_a_cut_image_that_does_not_import_is_listed_until_it_is_fixed()
    {
        var project = NewProject();
        var assets = new ProjectAssets(project.Assets);
        File.WriteAllText(Path.Combine(project.Assets, "Units.atlas"), "{ \"folder\": \"Units\" }");
        PngEncoder.Save(Path.Combine(project.Assets, "sheet.png"), 8, 8, new byte[256]);
        var meta = assets.Metadata("sheet.png");
        Workspace.Write(Path.Combine(project.Assets, "sheet.png.meta"), JsonSerializer.Serialize(
            meta with { Settings = meta.Settings with { Sprites = new() { CellWidth = 64, CellHeight = 64 } } }, Workspace.Json));

        Assert.Equal(["Units.atlas", "sheet.png"], (await Failures()).Order(StringComparer.Ordinal));

        Directory.CreateDirectory(Path.Combine(project.Assets, "Units"));
        PngEncoder.Save(Path.Combine(project.Assets, "Units", "knight.png"), 4, 4, Enumerable.Repeat((byte)255, 64).ToArray());
        assets.SetImportSettings("sheet.png", new());
        Assert.Empty(await Failures());

        async Task<string[]> Failures() => [.. (await Call(project, "problems_list", "{}")).Problems
            .Where(problem => problem.GetProperty("source").GetString() == "Assets").Select(problem => problem.GetProperty("asset").GetString()!)];
    }

    [Fact]
    public void A_player_run_replaces_only_its_own_problems()
    {
        var file = new ProblemFile(NewProject());
        Problem Of(ProblemOrigin origin, string message) => new(origin, ProblemSource.Play, LogLevel.Error, message);
        file.Write([Of(ProblemOrigin.Compile, "old error"), Of(ProblemOrigin.Scan, "missing"), Of(ProblemOrigin.Play, "old crash"), Of(ProblemOrigin.Renderer, "old layout")]);

        file.Update([], ProblemOrigin.Compile);
        // The editor checks the project while the player runs.
        file.Write([.. file.Read(), Of(ProblemOrigin.Import, "bad image")]);
        file.Update([Of(ProblemOrigin.Play, "new crash")], ProblemOrigin.Play, ProblemOrigin.Report, ProblemOrigin.Renderer);

        Assert.Equal(["bad image", "missing", "new crash"], file.Read().Select(problem => problem.Message).Order());
    }

    [Fact]
    public void A_report_stays_the_same_entry_while_its_message_changes()
    {
        var reports = new ProblemReports();
        var node = new Node("Generator");
        var report = reports.Report("Fuel 10%", node);
        var other = reports.Report("Fuel 5%", node);
        var before = PlayProblems.Describe(report, _root.FullName);
        report.Message = "Fuel 5%";
        var after = PlayProblems.Describe(report, _root.FullName);
        Assert.Equal(("Fuel 5%", before.Identity), (after.Message, after.Identity));
        Assert.NotEqual(after.Identity, PlayProblems.Describe(other, _root.FullName).Identity);
    }

    [Fact]
    public async Task Clearing_from_the_command_line_forgets_what_the_editor_saved()
    {
        var project = NewProject();
        var file = new ProblemFile(project);
        file.Write([new(ProblemOrigin.Play, ProblemSource.Play, LogLevel.Error, "Boom") { File = "Assets/Door.cs", Line = 4, Frames = [new("Door.Update", "Assets/Door.cs", 4)] },
            new(ProblemOrigin.Report, ProblemSource.Reported, LogLevel.Warning, "No key") { Count = 3 }]);

        var (_, saved) = await Call(project, "problems_list", """{ "refresh": false }""");
        Assert.Equal(["Boom", "No key"], saved.Select(problem => problem.GetProperty("message").GetString()));
        Assert.Equal(1, (await Call(project, "problems_clear", """{ "source": "Play" }""")).Result.GetProperty("cleared").GetInt32());
        var kept = Assert.Single((await Call(project, "problems_list", """{ "refresh": false }""")).Problems);
        Assert.Equal(3, kept.GetProperty("count").GetInt32());
        await Call(project, "problems_clear", "{}");
        Assert.Empty((await Call(project, "problems_list", """{ "refresh": false }""")).Problems);

        File.WriteAllText(file.Path, "damaged");
        Assert.Empty(file.Read());
    }

    [Fact]
    public void The_example_script_reports_its_node_updates_the_problem_and_takes_it_back()
    {
        using var game = new ScriptLifecycleTests.Game();
        var crate = game.Scene.Root.Add(new Node("Crate"));
        game.Add(new FallWatch(), crate);
        game.Frame();
        Assert.Empty(game.App.Problems.All);

        crate.Transform.Position = new Vector3(0, -15, 0);
        game.Frame();
        var problem = Assert.Single(game.App.Problems.All);
        Assert.Equal((crate, LogLevel.Error, "Fell out of the scene, 10 m below the floor."), (problem.Node!, problem.Level, problem.Message));
        crate.Transform.Position = new Vector3(0, -25, 0);
        game.Frame();
        Assert.Equal("Fell out of the scene, 20 m below the floor.", Assert.Single(game.App.Problems.All).Message);

        crate.Transform.Position = Vector3.Zero;
        game.Frame();
        Assert.Empty(game.App.Problems.All);
        Assert.False(problem.Active);
    }

    private sealed class Script(Action<Behaviour> update) : Behaviour
    {
        public override void Update(Time time) => update(this);
    }

    [Fact]
    public void A_problem_reported_every_frame_is_listed_once_about_the_node_of_the_script()
    {
        using var game = new ScriptLifecycleTests.Game();
        var door = game.Scene.Root.Add(new Node("Door"));
        game.Add(new Script(script => script.App.Problems.Report("No key.")), door);
        game.Frame(count: 3);

        var problem = Assert.Single(game.App.Problems.All);
        Assert.Equal((door, 3, LogLevel.Warning), (problem.Node!, problem.Count, problem.Level));
        Assert.EndsWith("ProblemsTests.cs", problem.File);
        game.App.Problems.Clear();
        Assert.Empty(game.App.Problems.All);
        for (var index = 0; index <= ProblemReports.Capacity; index++) game.App.Problems.Report($"Problem {index}");
        Assert.Equal((ProblemReports.Capacity, "Problem 1"), (game.App.Problems.All.Count, game.App.Problems.All[0].Message));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_exception_names_the_node_and_line_of_the_script_that_threw_it(bool inTimer)
    {
        var project = NewProject();
        var list = new ProblemList();
        using var watched = new PlayProblems(project, list);
        using var game = new ScriptLifecycleTests.Game();
        var node = AddNode(project, "Trap", _ => { });
        var trap = game.Scene.Root.Add(new Node("Trap") { Id = node.Id });
        game.Add(new Script(script =>
        {
            if (inTimer) script.App.After(0, Spring);
            else Spring();
        }), trap);
        var stopped = "";

        try { game.Frame(count: 3); }
        catch (InvalidOperationException error) when (ScriptContext.Blame(error))
        {
            watched.Fail(error);
            stopped = watched.Fail(error).Brief();
        }
        Assert.Equal("Trap: The trap has no spring.", stopped);
        Assert.Equal("Assets/Trap.cs:4 on Trap: Boom", new Problem(ProblemOrigin.Play, ProblemSource.Play, LogLevel.Error, "Boom\r\nmore") { File = "Assets/Trap.cs", Line = 4, Node = "Trap" }.Brief());

        var problem = Assert.Single(list.Items(), item => item.Message.Contains("The trap has no spring."));
        Assert.Equal((trap.Id, "Trap", "Main", 1), (problem.NodeId!.Value, problem.Node!, problem.Scene!, problem.Count));
        Assert.Contains(problem.Frames!, frame => frame.File.EndsWith("ProblemsTests.cs") && frame.Method.Contains(nameof(Spring)) && frame.Line > 0);

        static void Spring() => throw new InvalidOperationException("The trap has no spring.");
    }

    [Fact]
    public void A_failed_build_is_told_in_one_line_with_its_place()
    {
        const string first = @"C:\Game\Assets\Door.cs(12,5): error CS1002: ; expected [C:\Game\Game.csproj]";
        const string second = @"C:\Game\Assets\Key.cs(3,1): error CS0103: The name 'x' does not exist [C:\Game\Game.csproj]";
        var one = ScriptDiagnostics.Parse(first, @"C:\Game", failed: true);
        Assert.EndsWith("Door.cs:12: ; expected", ScriptDiagnostics.Summary(one));
        Assert.EndsWith("Door.cs:12: ; expected (1 more in Problems)", ScriptDiagnostics.Summary(ScriptDiagnostics.Parse(first + "\n" + second, @"C:\Game", failed: true)));
        Assert.Equal("The C# build failed without a message.", ScriptDiagnostics.Summary(ScriptDiagnostics.Parse("", @"C:\Game", failed: true)));
    }

    [Fact]
    public void A_shader_that_does_not_reload_is_listed_by_line_until_it_does()
    {
        var project = NewProject();
        var path = Path.Combine(project.Assets, "glow.glsl");
        File.WriteAllText(path, "good");
        var list = new ProblemList();
        using var watched = new PlayProblems(project, list);
        using var shader = new WatchedShader<string>(path, source => source == "bad"
            ? throw new VulkanException($"Shader 'glow.glsl (surface)': {path}:2: error: 'a' : undeclared\n{path}:5: error: 'b' : undeclared") : source, _ => { });

        Edit("bad", 1);
        Assert.Equal([("Assets/glow.glsl", 2, "'a' : undeclared"), ("Assets/glow.glsl", 5, "'b' : undeclared")],
            Shaders().Select(problem => (problem.File!, problem.Line, problem.Message)));
        Edit("good again", 2);
        Assert.Empty(Shaders());

        IEnumerable<Problem> Shaders() => list.Items().Where(problem => problem.File == "Assets/glow.glsl");

        void Edit(string source, int seconds)
        {
            File.WriteAllText(path, source);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(seconds));
            shader.Poll();
        }
    }

    [Fact]
    public void A_runtime_problem_goes_away_when_its_script_is_edited()
    {
        var project = NewProject();
        var list = new ProblemList();
        var script = Path.Combine(project.Assets, "Door.cs");
        File.WriteAllText(script, "");
        File.SetLastWriteTimeUtc(script, DateTime.UtcNow.AddMinutes(-1));
        list.Add(new(ProblemOrigin.Play, ProblemSource.Play, LogLevel.Error, "Boom") { File = "Assets/Door.cs", Line = 4 });

        list.ForgetEdited(project);
        Assert.Single(list.Items());
        File.SetLastWriteTimeUtc(script, DateTime.UtcNow.AddMinutes(1));
        list.ForgetEdited(project);
        Assert.Empty(list.Items());
    }

    [Fact]
    public void A_play_that_a_missing_asset_stopped_no_longer_blocks_after_the_next_check()
    {
        var list = new ProblemList();
        list.Add(new(ProblemOrigin.Play, ProblemSource.Play, LogLevel.Error, "Could not find poster.png") { BlocksPlay = true });
        list.Add(new(ProblemOrigin.Play, ProblemSource.Play, LogLevel.Error, "Boom") { BlocksPlay = true, File = "Assets/Door.cs" });
        list.ReplaceScan([]);
        Assert.Equal("Boom", Assert.Single(list.Items()).Message);
    }

    [Fact]
    public void Each_code_editor_gets_the_arguments_that_open_a_line()
    {
        var project = new Workspace(Path.Combine(_root.FullName, "My Game"));
        var file = Path.Combine(project.Assets, "Door.cs");
        string[] Arguments(string executable) => [.. ProjectIde.Command(project, "Game.slnx", executable, file, 12, 5).ArgumentList];

        Assert.Equal(["/Edit", file, "/Command", "Edit.GoTo 12"], Arguments("devenv.exe"));
        Assert.Equal([project.PathOnDisk, "--goto", $"{file}:12:5"], Arguments("Code.exe"));
        Assert.Equal(["Game.slnx", "--line", "12", file], Arguments("rider64.exe"));

        var custom = new CodeEditorSettings(CodeEditorKind.Custom, "\"C:/My Tools/edit.exe\" -n {file}:{line}:{column} \"--root={project}\"");
        var start = ProjectIde.Command(project, "Game.slnx", custom, file, 12);
        Assert.Equal("C:/My Tools/edit.exe", start.FileName);
        Assert.Equal(["-n", $"{file}:12:1", $"--root={project.PathOnDisk}"], start.ArgumentList);
    }

    [Fact]
    public void The_code_editor_is_saved_per_user_and_refuses_a_command_that_cannot_run()
    {
        var path = Path.Combine(_root.FullName, "user", "code-editor.json");
        Assert.Equal(new CodeEditorSettings(), CodeEditorSettings.Read(path));
        var settings = new CodeEditorSettings(CodeEditorKind.Custom, "vim +{line} {file}");
        settings.Save(path);
        Assert.Equal(settings, CodeEditorSettings.Read(path));
        Assert.Throws<ArgumentException>(() => new CodeEditorSettings(CodeEditorKind.Custom, " ").Save(path));
        Assert.Throws<ArgumentException>(() => new CodeEditorSettings(CodeEditorKind.Custom, "\"vim {file}").Save(path));
        Assert.Equal(settings, CodeEditorSettings.Read(path));
    }
}
