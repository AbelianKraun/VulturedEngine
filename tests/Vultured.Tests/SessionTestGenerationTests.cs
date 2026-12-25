using Silk.NET.Input;
using Vultured.Editor;

namespace Vultured.Tests;

/// <summary>Recordings of play sessions in the editor's tools, and the tests it writes from them.</summary>
public sealed class SessionTestGenerationTests : GameTestProject
{
    /// <summary>A recording of one second of Main, in which Space is pressed.</summary>
    private static string Record(Workspace project, string name)
    {
        var path = SessionFiles.Free(project, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = File.Create(path);
        using var devices = new ScriptedInput("", null, reportGamepad: false);
        using var writer = new SessionWriter(new() { Game = "Game", Scene = "Main", Width = 320, Height = 180, Platform = PlaySession.Platform, PlayerSettings = true },
            devices, file, 0, add => new(new FileSaveStorage(project.PathOnDisk), add));
        for (var frame = 0; frame < 60; frame++)
        {
            if (frame is 20 or 30) devices.Apply(new InputStep.KeyChange(Key.Space, frame == 20));
            writer.BeginFrame(1 / 60.0, SessionBlocks.None, 320, 180, resumed: false);
        }
        return path;
    }

    private static Workspace WithDoor(Workspace project)
    {
        File.WriteAllText(Path.Combine(project.PathOnDisk, "Assets", "Scripts", "Door.cs"), """
            using Vultured;
            namespace Game;
            public sealed class Door : Behaviour { public bool Open = true; public int Knocks = 3; public string Label => "in"; }
            """);
        return project;
    }

    [Fact]
    public async Task A_recording_is_listed_and_becomes_a_test_that_compiles()
    {
        var project = WithDoor(Project(null));
        Record(project, "stuck");
        var listed = Assert.Single((await Call(project, "session_list", new { })).GetProperty("sessions").EnumerateArray());
        Assert.Equal(("stuck", 60), (listed.GetProperty("name").GetString(), listed.GetProperty("frames").GetInt32()));

        var made = await Call(project, "session_test", new
        {
            recording = "stuck", name = "StuckDoor", ends = new[] { "Level/Door=0,2.5,-1" }, reaches = new[] { "Ball=1,0,0" },
            values = new[] { "Door:Door.Open=true", "Door:Door.Knocks=3", "Door:Door.Label=in" },
        });
        var source = made.GetProperty("source").GetString()!;
        foreach (var line in new[]
        {
            "Assert.Matches(replay);", "Assert.NoProblems(App);", "Assert.Near(new(0f, 2.5f, -1f), Find(\"Level/Door\").WorldMatrix.Translation, 0.1f);",
            "Assert.True(Get<Door>(Find(\"Door\")).Open);", "Assert.Near(3, Get<Door>(Find(\"Door\")).Knocks);", "Assert.True(reached1, ",
        }) Assert.Contains(line, source);
        Assert.True(File.Exists(Path.Combine(project.PathOnDisk, "Tests", "Recordings", "StuckDoor.session")));
    }

    [Fact]
    public async Task A_trim_does_not_replace_a_recording()
    {
        var project = Project(null);
        var path = Record(project, "kept");
        var before = File.ReadAllBytes(path);
        var refused = await Assert.ThrowsAsync<IOException>(() => Call(project, "session_trim", new { recording = "kept", seconds = 0.5, output = path }));
        Assert.StartsWith("Recording output already exists:", refused.Message);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [GraphicsFact]
    public async Task A_trim_that_cannot_start_gives_the_reason()
    {
        var project = Project(null);
        Record(project, "broken");
        File.WriteAllText(project.ScenePath("Main"), "{ \"root\": 5 }");
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => Call(project, "session_trim", new { recording = "broken", seconds = 0.5, output = "short" }));
        Assert.DoesNotContain("short.session", refused.Message);
        Assert.IsType<InvalidOperationException>(refused);
    }

    [Fact]
    public void The_list_reads_a_finished_recording_once_and_goes_on_past_one_that_does_not_read()
    {
        var project = Project(null);
        var path = Record(project, "first");
        var list = new SessionList();
        var first = Assert.Single(list.Read(project));
        Assert.Same(first, Assert.Single(list.Read(project)));

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) Assert.Same(first, Assert.Single(list.Read(project)));
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Record(project, "second");
            var entries = list.Read(project);
            Assert.Equal([true, false], entries.Select(entry => entry.Recording is not null));
            Assert.NotEmpty(entries[1].Error);
        }
        Assert.All(list.Read(project), entry => Assert.NotNull(entry.Recording));
    }

    [Fact]
    public async Task A_check_that_names_nothing_of_the_game_leaves_no_test_behind()
    {
        var project = Project(null);
        Record(project, "stuck");
        await Assert.ThrowsAnyAsync<Exception>(() => Call(project, "session_test", new { recording = "stuck", name = "StuckDoor", values = new[] { "Door:Gate.Open=true" } }));
        await Assert.ThrowsAsync<ArgumentException>(() => Call(project, "session_test", new { recording = "stuck", name = "StuckDoor", ends = new[] { "Door=up" } }));
        Assert.False(File.Exists(Path.Combine(project.PathOnDisk, "Tests", "StuckDoor.cs")));
        Assert.False(File.Exists(Path.Combine(project.PathOnDisk, "Tests", "Recordings", "StuckDoor.session")));
    }

    [GraphicsFact]
    public async Task The_test_plays_the_recording()
    {
        var project = Project("");
        File.WriteAllText(Path.Combine(project.PathOnDisk, "Assets", "Scripts", "Jumps.cs"), """
            using Silk.NET.Input;
            using Vultured;
            namespace Game;
            public sealed class Jumps : Behaviour
            {
                public int Count;
                private bool _down;
                public override void Update(Time time)
                {
                    var down = Input.Keyboards[0].IsKeyPressed(Key.Space);
                    if (down && !_down) Count++;
                    _down = down;
                }
            }
            """);
        var node = await Call(project, "node_add", new { scene = "Main", name = "Jumper", primitive = "Cube" });
        await Call(project, "script_bind", new { scene = "Main", nodeId = node.GetProperty("changed").GetProperty("id").GetString(), type = "Game.Jumps" });
        Record(project, "jump");
        // The recording has no checksums of this game, so only what the player did counts.
        await Call(project, "session_test", new { recording = "jump", name = "Jumping", divergence = false, values = new[] { "Jumper:Jumps.Count=1" } });
        var report = await Call(project, "tests_run", new { filter = "Jumping" });
        var result = Assert.Single(report.GetProperty("tests").EnumerateArray());
        Assert.True(result.GetProperty("outcome").GetString() == "Passed", result.ToString());
    }
}
