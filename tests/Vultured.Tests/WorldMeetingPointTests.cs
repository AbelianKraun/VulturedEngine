using System.Numerics;
using Vultured.Editor;
using Vultured.Player;
using Vultured.Testing;
using Assert = Xunit.Assert;

namespace Vultured.Tests;

/// <summary>Sculpted ground, rewinds, controllers, ragdolls, dialogues and string tables where one meets another, an export or the list of problems.</summary>
public sealed class WorldMeetingPointTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("vultured-world-points-");
    private readonly Workspace _project;
    private readonly ProjectAssets _assets;

    public WorldMeetingPointTests()
    {
        _project = new ProjectTemplates(Path.Combine(AppContext.BaseDirectory, "Templates"), Path.Combine(_root.FullName, "user")).Create("empty", Path.Combine(_root.FullName, "game"), "Game");
        _assets = new(_project.Assets);
    }

    public void Dispose() => _root.Delete(recursive: true);

    private void Author(Action<Scene> edit) => _project.Edit("Main", null, scene => { edit(scene); return true; });

    /// <summary>A stroke, the collision under it, a mark in it, a hole next to it and a rewind to before all of them but the hole.</summary>
    [GraphicsFact]
    public async Task A_rewind_gives_the_ground_its_shape_and_its_collision_back()
    {
        Author(scene => scene.Landscape = new() { Height = 0, Collision = true, Layers = [new(null, 1, 1) { Tint = new(0.3f) }] });
        var folder = Path.Combine(_project.PathOnDisk, ScriptSources.TestRoot);
        foreach (var file in Directory.GetFiles(folder)) File.Delete(file);
        File.WriteAllText(Path.Combine(folder, "Checks.cs"), """
            using System;
            using System.Numerics;
            using System.Threading.Tasks;
            using Vultured;
            using Vultured.Testing;
            namespace Game;
            public sealed class Checks : GameTest
            {
                private float Shape(Vector2 at) => App.Terrain.Heightfield!.GetHeight(at.X, at.Y);
                private float Solid(Vector2 at) => App.Physics.Raycast(new Ray(new(at.X, Shape(at) + 30, at.Y), -Vector3.UnitY), 60, out var hit) ? hit.Point.Y : float.NaN;

                [Test(Width = 160, Height = 90)] public async Task Goes_back()
                {
                    var place = new Vector2(8, 4);
                    var hole = new Vector2(30, 4);
                    var before = Shape(place);
                    Scene.GroundMarks.Enabled = true;
                    App.Recorder.Start();
                    await Seconds(1);
                    var then = App.Recorder.End;

                    App.Terrain.Sculpt(new(TerrainBrushMode.Raise, place, 6) { Amount = 5 });
                    App.Terrain.CutHole(hole, 3);
                    await Seconds(0.5f);
                    var raised = Shape(place);
                    Assert.True(raised > before + 4, $"The stroke gave {raised - before} m.");
                    Assert.True(MathF.Abs(Solid(place) - raised) < 0.1f, $"The collider is at {Solid(place)}, the ground at {raised}.");
                    Assert.True(Scene.GroundMarks.Stamp(new(new(place.X, raised, place.Y), new(1, 1)) { Marks = new() { Depth = 0.1f } }), "The sculpted ground takes a mark.");
                    Assert.True(Shape(place) == raised, "A mark does not change the shape of the ground.");
                    Assert.True(float.IsNaN(Solid(hole)), "The hole has ground.");

                    App.Recorder.Seek(then);
                    await Frames(2);
                    Assert.True(MathF.Abs(Shape(place) - before) < 0.01f, $"The rewind shows {Shape(place)}, not {before}.");
                    App.Recorder.Cancel();
                    await Frames(2);
                    Assert.True(MathF.Abs(Shape(place) - raised) < 0.01f, "Giving the rewind up brings the stroke back.");

                    App.Recorder.Seek(then);
                    App.Recorder.Resume();
                    await Seconds(0.5f);
                    Assert.True(MathF.Abs(Shape(place) - before) < 0.01f && MathF.Abs(Solid(place) - before) < 0.1f, $"Now {Shape(place)} with a collider at {Solid(place)}, not {before}.");
                    Assert.True(float.IsNaN(Solid(hole)), "What was cut stays cut.");
                }
            }
            """);
        var test = Assert.Single((await GameTestRunner.Run(_project, new(Output: Path.Combine(_root.FullName, "results")), CancellationToken.None)).Tests);
        Assert.True(test.Passed, test.Message);
    }

    [Fact]
    public void An_export_carries_what_scripts_and_the_language_name_and_no_tests()
    {
        const string Dialogue = """{ "start": "hello", "nodes": [{ "id": "hello", "text": "Hello" }] }""";
        foreach (var name in new[] { "Scene.dialogue", "Script.dialogue", "Unused.dialogue" }) File.WriteAllText(Path.Combine(_project.Assets, name), Dialogue);
        File.WriteAllText(Path.Combine(_project.Assets, "Lap.replay"), "a recording");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Assets", "AssetFormats", "swatch.png"), Path.Combine(_project.Assets, "Only.png"));
        Author(scene => scene.Root.Add(new Node("Guide") { Components = new() { Dialogue = new() { Asset = "Scene.dialogue" } } }));
        Directory.CreateDirectory(Path.Combine(_project.Assets, "Scripts"));
        File.WriteAllText(Path.Combine(_project.Assets, "Scripts", "Guide.cs"), """
            public sealed class Guide : Vultured.Behaviour
            {
                public override void Start() { App.Dialogue.Play("Script.dialogue"); App.LoadReplay("Lap.replay"); }
            }
            """);
        File.WriteAllText(Path.Combine(_project.PathOnDisk, ScriptSources.TestRoot, "Extra.cs"), """// "Only.png" """);

        var shipped = BuildExport.Requested(_project, _assets, [_project.Load("Main")], [], []).Select(static asset => asset.Key).ToHashSet();

        Assert.Superset(new HashSet<string> { "Scene.dialogue", "Script.dialogue", "Lap.replay" }, shipped);
        Assert.DoesNotContain(shipped, static key => key is "Unused.dialogue" or "Only.png" || key.Contains("Tests", StringComparison.Ordinal));
    }

    [Fact]
    public void Problems_name_every_file_of_a_character_or_a_story_that_cannot_be_read()
    {
        string[] broken = ["Man.animator", "Man.ragdoll", "Talk.dialogue", "Texts.strings.json", "Film.srt"];
        foreach (var name in broken) File.WriteAllText(Path.Combine(_project.Assets, name), "{ not a file");

        var problems = ProjectScan.Import(new(_project.Assets)).Select(static problem => problem.Asset).Concat(ProjectScan.Run(_project, []).Select(static problem => problem.Asset)).ToHashSet();

        Assert.Superset(new HashSet<string?>(broken), problems);
    }
}
