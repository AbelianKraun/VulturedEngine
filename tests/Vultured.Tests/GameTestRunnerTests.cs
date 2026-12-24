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

public sealed class GameTestRunnerTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("vultured-game-tests-");
    private readonly ProjectTemplates _templates;

    public GameTestRunnerTests() => _templates = new(Path.Combine(AppContext.BaseDirectory, "Templates"), Path.Combine(_root.FullName, "user"));

    public void Dispose() => _root.Delete(recursive: true);

    private Workspace Project(string? tests, string template = "starter-3d")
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

    private static async Task<JsonElement> Call(Workspace project, string tool, object arguments) =>
        JsonSerializer.SerializeToElement(await new EditorTools(project).Execute(tool, JsonSerializer.SerializeToElement(arguments), CancellationToken.None), Workspace.Json);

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

    [GraphicsTheory]
    [MemberData(nameof(ProjectTemplateTests.ShippedTemplates), MemberType = typeof(ProjectTemplateTests))]
    public async Task The_tests_of_a_shipped_template_pass(string template)
    {
        var report = await GameTestRunner.Run(Project(null, template), new(), CancellationToken.None);
        Assert.All(report.Tests, test => Assert.True(test.Passed, $"{test.Name}: {test.Message}"));
        Assert.NotEmpty(report.Tests);
    }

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

        async Task<RenderCaptureImage[]> Capture(object options)
        {
            var arguments = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(options))!.AsObject();
            arguments["output"] = $"Captures/{Guid.NewGuid():N}.png";
            return JsonSerializer.Deserialize<RenderCaptureResult>(await Call(project, "render_capture", arguments), Workspace.Json)!.Images;
        }

        static double Differs(Picture a, Picture b) => ImageComparer.Compare(a, b, 16, out _).DifferingFraction;
    }
}
