using System.Numerics;
using System.Text.Json;
using System.Xml.Linq;
using Silk.NET.Vulkan;
using Vultured.Editor;
using Vultured.Physics;
using Vultured.Player;
using Vultured.Testing;
using Assert = Xunit.Assert;

namespace Vultured.Tests;

/// <summary>Whether this computer can draw. The CI service has no graphics card with Vulkan 1.3.</summary>
internal static class Graphics
{
    public static string? Missing { get; } = !HasVulkan() ? "This computer has no Vulkan 1.3 device."
        : !PhysicsWorld.IsNativeAvailable ? "libmagicphysx.dll is not built: run tools/build-physx.ps1." : null;

    private static unsafe bool HasVulkan()
    {
        try
        {
            using var vk = Vk.GetApi();
            var application = new ApplicationInfo { SType = StructureType.ApplicationInfo, ApiVersion = Vk.Version13 };
            var create = new InstanceCreateInfo { SType = StructureType.InstanceCreateInfo, PApplicationInfo = &application };
            if (vk.CreateInstance(in create, null, out var instance) != Result.Success) return false;
            try
            {
                return vk.GetPhysicalDevices(instance).Any(device =>
                {
                    vk.GetPhysicalDeviceProperties(device, out var properties);
                    return properties.ApiVersion >= Vk.Version13 && properties.DeviceType != PhysicalDeviceType.Cpu;
                });
            }
            finally { vk.DestroyInstance(instance, null); }
        }
        catch (Exception error) when (error is FileNotFoundException or DllNotFoundException) { return false; }
    }
}

public sealed class GraphicsFactAttribute : FactAttribute
{
    public GraphicsFactAttribute() => Skip = Graphics.Missing;
}

public sealed class GraphicsTheoryAttribute : TheoryAttribute
{
    public GraphicsTheoryAttribute() => Skip = Graphics.Missing;
}

/// <summary>A project for tests that start the game in a process of its own.</summary>
public abstract class GameTestProject : IDisposable
{
    private protected readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("vultured-game-tests-");
    private readonly ProjectTemplates _templates;

    protected GameTestProject() => _templates = new(Path.Combine(AppContext.BaseDirectory, "Templates"), Path.Combine(_root.FullName, "user"));

    public void Dispose() => _root.Delete(recursive: true);

    private protected Workspace Project(string? tests, string template = "starter-3d")
    {
        var project = _templates.Create(template, Path.Combine(_root.FullName, "game"), "Game");
        if (tests is null) return project;
        var folder = Path.Combine(project.PathOnDisk, ScriptSources.TestRoot);
        foreach (var file in Directory.GetFiles(folder)) File.Delete(file);
        File.WriteAllText(Path.Combine(folder, "Checks.cs"), $$"""
            using Vultured.Testing;
            namespace Game;
            public sealed class Checks : GameTest
            {
            {{tests}}
            }
            """);
        return project;
    }

    private protected static async Task<JsonElement> Call(Workspace project, string tool, object arguments) =>
        JsonSerializer.SerializeToElement(await new EditorTools(project).Execute(tool, JsonSerializer.SerializeToElement(arguments), CancellationToken.None), Workspace.Json);

    private protected static async Task<RenderCaptureImage[]> Capture(Workspace project, object options)
    {
        var arguments = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(options))!.AsObject();
        arguments["output"] = $"Captures/{Guid.NewGuid():N}.png";
        return JsonSerializer.Deserialize<RenderCaptureResult>(await Call(project, "render_capture", arguments), Workspace.Json)!.Images;
    }
}

public sealed class GameTestRunnerTests : GameTestProject
{
    private static GameTestResult Result(string name, GameTestOutcome outcome, string? message = null) =>
        new(name, "Main", outcome, 1.5, 90, message, outcome == GameTestOutcome.Passed ? [] : [new("Game.Checks.Opens()", "Tests/Checks.cs", 12)],
            $"{name}/log.txt", outcome == GameTestOutcome.Passed ? null : $"{name}/failure.png", []);

    [Fact]
    public void The_results_are_written_for_programs_and_for_ci()
    {
        var report = GameTestReport.Create(_root.FullName, [Result("Game.Checks.Opens", GameTestOutcome.Passed), Result("Game.Checks.Closes", GameTestOutcome.Failed, "Expected <1> \u0001"),
            Result("Game.Checks.Waits", GameTestOutcome.TimedOut, "Too long"), Result("Game.Checks.Starts", GameTestOutcome.Error, "Crashed")]);
        report.Write("My game");

        var read = GameTestReport.Read(_root.FullName)!;
        Assert.Equal((4, 1, 3), (read.Total, read.Passed, read.Failed));
        Assert.Equal(GameTestOutcome.TimedOut, read.Tests[2].Outcome);
        Assert.Contains("\"outcome\": \"TimedOut\"", File.ReadAllText(Path.Combine(_root.FullName, "results.json")));

        var suite = XDocument.Load(Path.Combine(_root.FullName, "junit.xml")).Root!.Element("testsuite")!;
        Assert.Equal(("My game", "4", "2", "1", "6"), ((string)suite.Attribute("name")!, (string)suite.Attribute("tests")!, (string)suite.Attribute("failures")!,
            (string)suite.Attribute("errors")!, (string)suite.Attribute("time")!));
        var cases = suite.Elements("testcase").ToArray();
        Assert.Equal(("Game.Checks", "Opens"), ((string)cases[0].Attribute("classname")!, (string)cases[0].Attribute("name")!));
        Assert.Equal("Expected <1> ?", (string)cases[1].Element("failure")!.Attribute("message")!);
        Assert.Contains("Tests/Checks.cs:line 12", cases[1].Element("failure")!.Value);
        Assert.NotNull(cases[2].Element("failure"));
        Assert.NotNull(cases[3].Element("error"));
    }

    [Fact]
    public void Tests_are_chosen_by_name_and_by_scene()
    {
        GameTestCase[] tests = [new("Game.Doors.Open", "Game.Doors", "Open", null, 60, 1, 1), new("Game.Doors.Close", "Game.Doors", "Close", "Cellar", 60, 1, 1)];
        Assert.Equal(2, GameTestRunner.Select(tests, "Main", new()).Length);
        Assert.Equal("Open", Assert.Single(GameTestRunner.Select(tests, "Main", new(Filter: "doors.op"))).Method);
        Assert.Equal("Open", Assert.Single(GameTestRunner.Select(tests, "Main", new(Scene: "main"))).Method);
        Assert.Equal("Close", Assert.Single(GameTestRunner.Select(tests, "Main", new(Scene: "Cellar"))).Method);
        Assert.Equal("Close", Assert.Single(GameTestRunner.Select(tests, "Main", new(Names: ["Game.Doors.Close"]))).Method);
    }

    [Fact]
    public async Task Tests_compile_with_the_scripts_and_stay_out_of_the_game()
    {
        var project = Project("    [Test(Scene = \"Main\")] public void Turns() => Assert.NotNull(typeof(Rotate));");
        Assert.Equal(["Tests/Checks.cs"], new ScriptSources(project).ListTests());

        var listed = (await Call(project, "tests_list", new { })).GetProperty("tests");
        Assert.Equal("Game.Checks.Turns", Assert.Single(listed.EnumerateArray()).GetProperty("name").GetString());

        var game = new ScriptAssembly((await new ScriptSources(project).Compile(CancellationToken.None)).Assembly);
        try { Assert.DoesNotContain(game.Defined, type => type.Name == "Checks"); }
        finally { game.Unload(); }
    }

    [Fact]
    public async Task The_script_tools_write_tests_but_nothing_else_outside_assets()
    {
        var project = Project(null, "empty");
        await Call(project, "script_write", new { file = "Tests/MoreTests.cs", source = "// More" });
        Assert.Contains("Tests/MoreTests.cs", new ScriptSources(project).ListTests());
        await Assert.ThrowsAsync<ArgumentException>(() => Call(project, "script_write", new { file = "Scenes/A.cs", source = "" }));
    }

    [GraphicsFact]
    public async Task Each_kind_of_ending_is_reported()
    {
        var project = Project("""
                [Test] public async Task Passes()
                {
                    var cube = Find("Cube");
                    var before = cube.Transform.Rotation;
                    await Seconds(0.5);
                    Assert.NotEqual(before, cube.Transform.Rotation);
                    Assert.Equal(0, App.Settings.Get("runs", 0));
                    App.Settings.Set("runs", 1);
                }
                [Test] public async Task Passes_with_its_own_saves() { await Frames(1); Assert.Equal(0, App.Settings.Get("runs", 0)); }
                [Test] public async Task Fails() { await Frames(3); Assert.Equal("Sphere", Find("Cube").Name); }
                [Test(TimeLimit = 1)] public async Task Waits_forever() => await Until(() => false, timeout: 100000);
                [Test(TimeLimit = 0.5)] public async Task Never_returns() { await Frames(1); while (true) { } }
                [Test(Width = 320, Height = 180)] public async Task Matches() => await MatchImage("start");
            """);
        var first = await Call(project, "tests_run", new { filter = "matches", update = true });
        Assert.Equal(1, first.GetProperty("passed").GetInt32());
        var reference = Path.Combine(project.PathOnDisk, "Tests/References/start.png");
        var picture = Picture.Load(reference);
        Assert.Equal((320, 180), (picture.Width, picture.Height));
        // A black band that the game does not draw.
        Array.Clear(picture.Rgba, 0, 320 * 40 * 4);
        PngEncoder.Save(reference, picture.Width, picture.Height, picture.Rgba);

        var output = Path.Combine(_root.FullName, "results");
        var report = JsonSerializer.Deserialize<GameTestReport>(await Call(project, "tests_run", new { output }), Workspace.Json)!;

        Assert.Equal((6, 2, 4), (report.Total, report.Passed, report.Failed));
        var results = report.Tests.ToDictionary(test => test.Name["Game.Checks.".Length..]);
        Assert.Equal((GameTestOutcome.Passed, 30), (results["Passes"].Outcome, results["Passes"].Frames));
        Assert.True(results["Passes_with_its_own_saves"].Passed);

        var failed = results["Fails"];
        Assert.Equal((GameTestOutcome.Failed, 3), (failed.Outcome, failed.Frames));
        Assert.Contains("\"Sphere\"", failed.Message);
        Assert.Equal("Tests/Checks.cs", failed.Trace[0].File);
        Assert.Equal(1280, Picture.Load(Path.Combine(output, failed.Capture!)).Width);
        Assert.Contains("Scene loaded: Main", File.ReadAllText(Path.Combine(output, failed.Log)));

        Assert.Equal(GameTestOutcome.TimedOut, results["Waits_forever"].Outcome);
        Assert.Equal(GameTestOutcome.TimedOut, results["Never_returns"].Outcome);
        Assert.Contains("never returned", results["Never_returns"].Message);

        var image = Assert.Single(results["Matches"].Images);
        Assert.False(image.Passed);
        Assert.InRange(image.DifferingFraction, 0.2, 0.25);
        Assert.All([image.Actual, image.Reference, image.Diff], file => Assert.True(File.Exists(Path.Combine(output, file!))));
        Assert.True(File.Exists(Path.Combine(output, GameTestReport.JUnitFile)));
    }

    [Fact]
    public async Task A_time_limit_of_nothing_is_refused_with_the_right_range() => Assert.Equal("The time limit must be above 0 and up to 86400 seconds.",
        (await Assert.ThrowsAsync<ArgumentException>(() => GameTestRunner.Run(Project(null), new(TimeLimit: 0), CancellationToken.None))).Message);

    [Fact]
    public void A_work_folder_that_is_in_use_does_not_hide_the_result()
    {
        var folder = _root.CreateSubdirectory("work");
        using (File.Create(Path.Combine(folder.FullName, "busy")))
            WorkFolder.Delete(folder.FullName);
        WorkFolder.Delete(folder.FullName);
        Assert.False(Directory.Exists(folder.FullName));
        WorkFolder.Delete(folder.FullName);
    }

    [GraphicsFact]
    public async Task A_test_plays_on_the_quality_tier_of_the_project()
    {
        var project = Project("    [Test] public void Tier() => Assert.Equal(\"Handheld\", App.Options.Quality);");
        await Call(project, "project_quality_set", new { tier = "Handheld", position = 0, desktop = "Handheld" });
        var result = Assert.Single((await GameTestRunner.Run(project, new(), CancellationToken.None)).Tests);
        Assert.True(result.Passed, result.Message);
    }

    [GraphicsFact]
    public async Task A_picture_has_the_size_the_test_asks_for_on_any_screen()
    {
        var project = Project("""
                [Test(Width = 100, Height = 60)] public async Task Small() => await Capture("small");
                [Test(Width = 1080, Height = 2400)] public async Task Tall() => await Capture("tall");
            """);
        var output = Path.Combine(_root.FullName, "results");

        var report = await GameTestRunner.Run(project, new(Output: output), CancellationToken.None);

        Assert.All(report.Tests, test => Assert.True(test.Passed, test.Message));
        Assert.Equal([(100, 60), (1080, 2400)], Directory.GetFiles(output, "*.png", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            .Select(Picture.Load).Select(picture => (picture.Width, picture.Height)).Order());
    }

    [GraphicsFact]
    public async Task A_handler_that_throws_when_the_camera_dives_fails_like_any_script()
    {
        var project = Project("""
                [Test] public async Task Dives()
                {
                    Scene.Underwater.Entered += _ => throw new InvalidOperationException("Too wet");
                    await Frames(5);
                }
            """);
        project.Edit("Main", null, scene => scene.Root.Add(new Node("Sea") { Components = new() { Water = new() { Shape = WaterShape.Infinite } }, Transform = { Position = new(0, 50, 0) } }));

        var test = Assert.Single((await GameTestRunner.Run(project, new(), CancellationToken.None)).Tests);

        Assert.Equal((GameTestOutcome.Failed, "InvalidOperationException: Too wet"), (test.Outcome, test.Message));
        // The game went on to draw the picture of the failure.
        Assert.NotNull(test.Capture);
    }

    [GraphicsFact]
    public async Task Rain_falls_on_the_water_and_not_under_it()
    {
        var project = Project("""
                [Test(Width = 320, Height = 180)] public async Task Looks()
                {
                    Scene.MainCamera.Position = new(0, -4, 0);
                    Scene.MainCamera.LookAt(new(0, -8, -10));
                    await Frames(200);
                    await Capture("a");
                    await Frames(7);
                    await Capture("b");
                }
            """, "empty");
        project.Edit("Main", null, scene =>
        {
            scene.Weather = new(WeatherPreset.Storm) { TransitionSeconds = 0.01f };
            return scene.Root.Add(new Node("Sea") { Components = new() { Water = new() { Shape = WaterShape.Infinite, RainRipples = false, Underwater = new() { Density = 0.1f, LightFade = 0, GodRays = 0, Particles = 0 } } } });
        });
        var output = Path.Combine(_root.FullName, "results");

        var test = Assert.Single((await GameTestRunner.Run(project, new(Output: output), CancellationToken.None)).Tests);

        Assert.True(test.Passed, test.Message);
        var pictures = Directory.GetFiles(output, "*.png", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(Picture.Load).ToArray();
        // Streaks near the camera would be in other places.
        Assert.InRange(ImageComparer.Compare(pictures[0], pictures[1], 4, out _).DifferingFraction, 0, 0.002);
    }

    [GraphicsFact]
    public async Task A_driven_2D_game_draws_the_same_picture_again()
    {
        var project = Project("""
                [Test(Width = 640, Height = 360)] public async Task Runs()
                {
                    var lantern = Find("Lantern");
                    var start = lantern.WorldMatrix.Translation.X;
                    await Seconds(0.5);
                    Input.Set("Move", 1);
                    await Seconds(0.7);
                    Input.Press("Jump");
                    await Seconds(0.2);
                    Assert.True(lantern.WorldMatrix.Translation.X > start + 1);
                    await MatchImage("jump");
                }
            """, "2d-platformer");

        Assert.True(Assert.Single((await GameTestRunner.Run(project, new(Update: true), CancellationToken.None)).Tests).Passed);
        var again = Assert.Single((await GameTestRunner.Run(project, new(), CancellationToken.None)).Tests);

        Assert.True(again.Passed, again.Message);
        Assert.False(Assert.Single(again.Images).Updated);
    }
}

/// <summary>What <c>render_capture</c> shows.</summary>
public sealed class GameCaptureTests : GameTestProject
{
    [GraphicsFact]
    public async Task A_capture_looks_from_where_it_is_told()
    {
        var project = Project(null);
        project.Edit("Main", null, scene => scene.Root.Add(new Node("Shot") { Components = new() { VirtualCamera = new() { Enabled = false } }, Transform = { Position = new(0, 3, 12) } }));

        var angles = await Capture(new { nodes = new[] { "Cube" }, angles = new[] { "front", "top" }, labels = true });
        Assert.Equal(["front", "top"], angles.Select(image => image.View));
        foreach (var image in angles)
        {
            var label = Assert.Single(image.Labels!);
            Assert.Equal("Cube", label.Name);
            var size = Picture.Load(image.Output);
            // In the middle and large.
            Assert.Equal(size.Width / 2f, label.X + label.Width / 2, 2f);
            Assert.InRange(label.Height, size.Height * 0.5f, size.Height);
        }

        var isolated = Picture.Load((await Capture(new { nodes = new[] { "Cube" }, isolate = true, angles = new[] { "top" } }))[0].Output);
        Assert.True(Differs(isolated, Picture.Load((await Capture(new { nodes = new[] { "Cube" }, angles = new[] { "top" } }))[0].Output)) > 0.1, "The ground is still there.");

        var plain = Picture.Load((await Capture(new { debugView = "Unlit" }))[0].Output);
        var position = Assert.Single(await Capture(new { cameraPosition = new[] { 0, 3, 12 }, cameraTarget = new[] { 0, 3, 0 } }));
        var shot = Assert.Single(await Capture(new { camera = "Shot" }));
        Assert.Equal(("position", "camera"), (position.View, shot.View));
        Assert.True(Differs(Picture.Load(position.Output), Picture.Load(shot.Output)) < 0.01, "The virtual camera stands at the same place.");
        Assert.True(Differs(plain, Picture.Load(shot.Output)) > 0.1);

        var normals = Picture.Load((await Capture(new { camera = "Shot", debugView = "Normals" }))[0].Output);
        Assert.True(Differs(normals, Picture.Load(shot.Output)) > 0.1);

        var sheet = Assert.Single(await Capture(new { angles = new[] { "front", "right", "top" }, contactSheet = true }));
        Assert.Equal(("front; right; top", 1920), (sheet.View, Picture.Load(sheet.Output).Width));

        await Assert.ThrowsAsync<ArgumentException>(() => Capture(new { editor = true, camera = "Shot" }));
        Assert.False(File.Exists(Path.Combine(project.PathOnDisk, "Library/SceneView.json")));

        Task<RenderCaptureImage[]> Capture(object options) => GameTestProject.Capture(project, options);

        static double Differs(Picture a, Picture b) => ImageComparer.Compare(a, b, 16, out _).DifferingFraction;
    }
}

public sealed class GameCapture2DTests : GameTestProject
{
    [GraphicsFact]
    public async Task Pictures_of_a_2D_game_show_and_name_things_where_they_are()
    {
        var project = Project(null, "2d-platformer");

        // The view of the editor, with its 2D mode and hidden layers, has no part in a capture and stays as it is.
        await Call(project, "scene_view", new { mode2D = "On", hiddenLayers = new[] { "Background" } });
        var view = (await Call(project, "scene_view", new { })).GetRawText();

        // The moon follows the camera of the game, and stands still for one that looks at it.
        var moon = Assert.Single(await Capture(project, new { nodes = new[] { "Moon" }, angles = new[] { "front" }, labels = true }));
        var size = Picture.Load(moon.Output);
        var label = Assert.Single(moon.Labels!);
        Assert.Equal(size.Width / 2f, label.X + label.Width / 2, 2f);
        var plain = Picture.Load(Assert.Single(await Capture(project, new { nodes = new[] { "Moon" }, angles = new[] { "front" }, isolate = true })).Output);
        var middle = (size.Height / 2 * size.Width + size.Width / 2) * 4;
        Assert.True(plain.Rgba[middle] + plain.Rgba[middle + 1] + plain.Rgba[middle + 2] > 300, "The moon is not in the middle.");
        Assert.Equal(view, (await Call(project, "scene_view", new { })).GetRawText());

        // In the game's own picture its name is where the game draws it.
        var game = Assert.Single(await Capture(project, new { labels = true }));
        label = Assert.Single(game.Labels!, item => item.Name == "Moon");
        var picture = Picture.Load(Assert.Single(await Capture(project, new { })).Output);
        middle = ((int)(label.Y + label.Height / 2) * picture.Width + (int)(label.X + label.Width / 2)) * 4;
        Assert.True(picture.Rgba[middle] + picture.Rgba[middle + 1] + picture.Rgba[middle + 2] > 300, "The label is not on the moon.");
    }
}

public sealed class GameTemplateTests : GameTestProject
{
    [GraphicsTheory]
    [MemberData(nameof(ProjectTemplateTests.ShippedTemplates), MemberType = typeof(ProjectTemplateTests))]
    public async Task The_tests_of_a_shipped_template_pass(string template)
    {
        var report = await GameTestRunner.Run(Project(null, template), new(), CancellationToken.None);
        Assert.All(report.Tests, test => Assert.True(test.Passed, $"{test.Name}: {test.Message}"));
        Assert.NotEmpty(report.Tests);
    }
}
