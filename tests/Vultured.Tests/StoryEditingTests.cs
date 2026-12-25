using System.Numerics;
using System.Text.Json;
using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>Dialogues, subtitle tracks and cutscenes in a project: files, references, problems, builds and the graph's edits.</summary>
public sealed class StoryEditingTests : IDisposable
{
    private const string Talk = """
        // By hand.
        speaker guard  "Guard"
        :: start
        guard: Halt!   [voice:Sounds/halt.wav , shot: Close]
        * Go -> pay
        * Leave -> end
        :: pay
        guard: Pass.
        """;

    private readonly string _path = Directory.CreateTempSubdirectory("vultured-story-editing-").FullName;
    private readonly Workspace _project;
    private readonly ProjectAssets _assets;

    public StoryEditingTests()
    {
        _project = new Workspace(_path);
        _project.Initialize("Story", demo: false);
        _assets = new ProjectAssets(_project.Assets);
        Directory.CreateDirectory(Path.Combine(_project.Assets, "Sounds"));
        File.WriteAllBytes(Path.Combine(_project.Assets, "Sounds/halt.wav"), Wave());
        Write("talk.dialogue", Talk);
    }

    public void Dispose() => Directory.Delete(_path, recursive: true);

    private void Write(string key, string text) => File.WriteAllText(Path.Combine(_project.Assets, key), text);

    private string Read(string key) => File.ReadAllText(Path.Combine(_project.Assets, key));

    private static byte[] Wave()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + 480);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(48000);
        writer.Write(96000);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(480);
        writer.Write(new byte[480]);
        return stream.ToArray();
    }

    private async Task<JsonElement> Call(string operation, object arguments) => JsonSerializer.SerializeToElement(
        await new EditorTools(_project).Execute(operation, JsonSerializer.SerializeToElement(arguments), CancellationToken.None), Workspace.Json);

    private Node Scene(params Node[] nodes)
    {
        _project.Edit("Main", null, scene =>
        {
            foreach (var node in nodes) scene.Root.Add(node);
            return 0;
        });
        return nodes[0];
    }

    private Problem[] Scan() => ProjectScan.Run(_project, []);

    [Fact]
    public async Task The_command_line_writes_reads_and_checks_a_dialogue()
    {
        var made = await Call("dialogue_set", new { asset = "Talks/new.dialogue" });
        Assert.Empty(made.GetProperty("problems").EnumerateArray());
        var wrong = await Call("dialogue_set", new { asset = "Talks/new.dialogue", text = ":: start\n* Go -> nowhere" });
        Assert.Equal(2, wrong.GetProperty("problems")[0].GetProperty("line").GetInt32());
        await Assert.ThrowsAsync<InvalidDataException>(() => Call("dialogue_set", new { asset = "Talks/new.dialogue", text = "what" }));
        Assert.Equal(":: start\n* Go -> nowhere", (await Call("dialogue_read", new { asset = "Talks/new.dialogue" })).GetProperty("text").GetString());

        await Call("dialogue_keys", new { asset = "talk.dialogue" });
        Assert.Contains("key: talk.start.1]", Read("talk.dialogue"));
        Assert.StartsWith("// By hand.\n", Read("talk.dialogue"));

        Write("Sounds/halt.srt", "1\n00:00:00,000 --> 00:00:01,000\nHalt");
        Assert.Equal("Sounds/halt.1", (await Call("subtitles_read", new { asset = "Sounds/halt.srt" })).GetProperty("cues")[0].GetProperty("key").GetString());
    }

    [Fact]
    public void The_problems_list_names_dangling_links_of_files_and_scenes()
    {
        Write("bad.dialogue", ":: start\n: Hi. [voice: gone.wav]\n-> nowhere\nnonsense");
        var camera = new Node("Close") { Components = new() { VirtualCamera = new() } };
        var guard = new Node("Guard") { Components = new() { Dialogue = new() { Asset = "talk.dialogue", StartAt = "lost" } } };
        var film = new Node("Film")
        {
            Components = new()
            {
                Cutscene = new()
                {
                    Steps =
                    [
                        new() { Action = CutsceneAction.Shot, TargetNode = guard.Id.ToString() }, new() { Action = CutsceneAction.Move, ToNode = Guid.NewGuid().ToString() },
                        new() { Action = CutsceneAction.Dialogue, TargetNode = guard.Id.ToString() }, new() { Action = CutsceneAction.Animate, Clip = "Wave" },
                    ],
                },
            },
        };
        Scene(guard, camera, film);
        var problems = Scan();
        Assert.Contains(problems, problem => problem is { Asset: "bad.dialogue", Line: 3, Level: LogLevel.Error } && problem.Message.Contains("'nowhere'"));
        Assert.Contains(problems, problem => problem is { Asset: "bad.dialogue", Line: 4, Level: LogLevel.Error });
        Assert.Contains(problems, problem => problem.Asset == "bad.dialogue" && problem.Message.Contains("'gone.wav' is missing"));
        Assert.DoesNotContain(problems, problem => problem.Asset == "talk.dialogue");
        Assert.Contains(problems, problem => problem.Node == "Guard" && problem.Message.Contains("no node 'lost'"));
        Assert.Equal(["Cutscene, step 1: 'Guard' has no Virtual camera.", "Cutscene, step 2: choose the node to move to.", "Cutscene, step 4: 'Film' has no Animator."],
            problems.Where(problem => problem.Node == "Film").Select(problem => problem.Message));
        Assert.DoesNotContain(problems, problem => problem.BlocksPlay);

        _project.Edit("Main", null, scene => { scene.Root.Remove(SceneEditing.Find(scene, camera.Id)); return 0; });
        Assert.Contains(Scan(), problem => problem.Node == "Guard" && problem.Message.Contains("camera 'Close'"));
    }

    [Fact]
    public void Moved_files_stay_connected_and_the_dialogue_keeps_its_form()
    {
        Write("halt.vtt", "WEBVTT\n\n00:00.000 --> 00:01.000\nHalt");
        var node = Scene(new Node("Guard")
        {
            Components = new()
            {
                Dialogue = new() { Asset = "talk.dialogue" }, Subtitles = new() { Track = "halt.vtt" },
                Cutscene = new() { Steps = [new() { Action = CutsceneAction.Dialogue, Dialogue = "talk.dialogue" }, new() { Action = CutsceneAction.Line, Text = "a", Voice = "Sounds/halt.wav" }] },
            },
        });
        Assert.Equal(["Assets/talk.dialogue", "Scenes/Main.scene.json"], _assets.ReferencesTo("Sounds/halt.wav"));
        foreach (var folder in new[] { "Voices", "Talks" }) Directory.CreateDirectory(Path.Combine(_project.Assets, folder));
        _assets.MoveAsset("Sounds/halt.wav", "Voices/a, b.wav");
        _assets.MoveAsset("talk.dialogue", "Talks/guard.dialogue");
        _assets.MoveAsset("halt.vtt", "Talks/halt.vtt");
        Assert.Equal(Talk.Replace("Sounds/halt.wav", "Voices/a\\, b.wav"), Read("Talks/guard.dialogue"));
        var moved = SceneEditing.Find(_project.Load("Main").Scene, node.Id)!.Components!;
        Assert.Equal(("Talks/guard.dialogue", "Talks/halt.vtt"), (moved.Dialogue!.Asset, moved.Subtitles!.Track));
        Assert.Equal(("Talks/guard.dialogue", "Voices/a, b.wav"), (moved.Cutscene!.Steps[0].Dialogue, moved.Cutscene.Steps[1].Voice));
        Assert.Empty(_assets.MissingReferences());
    }

    [Fact]
    public void An_export_carries_dialogues_with_their_voices_and_the_track_beside_a_sound()
    {
        Write("Sounds/halt.srt", "1\n00:00:00,000 --> 00:00:01,000\nHalt");
        Write("other.dialogue", ":: start\n: Hi.");
        Write("unused.dialogue", ":: start\n: Hi.");
        Write("Starter.cs", "// \nclass Starter { string a = \"other.dialogue\"; }");
        Scene(new Node("Guard") { Components = new() { Dialogue = new() { Asset = "talk.dialogue" } } });
        var shipped = BuildExport.Requested(_project, _assets, [_project.Load("Main")], [], []).Select(asset => asset.Key).ToArray();
        foreach (var key in new[] { "talk.dialogue", "Sounds/halt.wav", "Sounds/halt.srt", "other.dialogue" }) Assert.Contains(key, shipped);
        Assert.DoesNotContain("unused.dialogue", shipped);
    }

    [Fact]
    public async Task A_prefab_names_its_own_nodes_in_a_cutscene_and_a_dialogue()
    {
        var thing = new Node("Parent").Add(new Node("Thing"));
        var actor = thing.Add(new Node("Actor"));
        thing.Components = new()
        {
            Dialogue = new() { ActorNode = actor.Id.ToString() },
            Cutscene = new() { Steps = [new() { Action = CutsceneAction.Move, TargetNode = actor.Id.ToString(), ToNode = thing.Id.ToString() }] },
        };
        _project.Prefabs.Create("Thing.prefab.json", thing);
        var id = Guid.Parse((await Call("prefab_instantiate", new { scene = "Main", asset = "Thing.prefab.json" })).GetProperty("changed").GetProperty("id").GetString()!);
        var copy = SceneEditing.Find(_project.Load("Main").Scene, id)!;
        var step = copy.Components!.Cutscene!.Steps[0];
        Assert.Equal((copy.Children[0].Id.ToString(), copy.Id.ToString()), (step.TargetNode, step.ToNode));
        Assert.Equal(copy.Children[0].Id.ToString(), copy.Components.Dialogue!.ActorNode);
    }

    [Fact]
    public void The_graph_renames_links_and_places_nodes()
    {
        var talk = DialogueAsset.Parse(Talk, "talk");
        var renamed = DialogueEditing.Rename(talk, 1, "toll");
        Assert.Equal("toll", ((DialogueChoice)renamed.Nodes[0].Steps[1]).Target);
        Assert.Empty(renamed.Check());
        Assert.Throws<ArgumentException>(() => DialogueEditing.Rename(talk, 1, "start"));
        Assert.Throws<ArgumentException>(() => DialogueEditing.Rename(talk, 1, "end"));

        var added = DialogueEditing.AddNode(talk, out var name, new(10, 20));
        Assert.Equal(["pay", name], DialogueAsset.Links(DialogueEditing.Link(added, 0, 2, name).Nodes[0]).Select(link => link.Target));
        Assert.Contains(DialogueEditing.RemoveNode(talk, 1).Check(), problem => problem.Message.Contains("'pay'"));

        var places = DialogueEditing.Places(talk);
        // A node that gets a place leaves the others where they were shown.
        Assert.Equal([.. places, new Vector2(10, 20)], DialogueEditing.Places(DialogueAsset.Parse(added.ToText())));
        Assert.All(DialogueEditing.AddNode(talk, out _).Nodes, node => Assert.Null(node.Position));
        Assert.True(places[1].X > places[0].X + DialogueEditing.NodeWidth);
        var moved = DialogueEditing.Move(talk, 1, new(500, 300));
        Assert.Equal([places[0], new Vector2(500, 300)], DialogueAsset.Parse(moved.ToText()).Nodes.Select(node => node.Position!.Value));
        Assert.Equal("pay", DialogueEditing.MakeFirst(talk, 1).Nodes[0].Name);
    }

    [Fact]
    public void A_name_that_cannot_be_taken_says_why()
    {
        var talk = DialogueEditing.AddVariable(DialogueEditing.AddSpeaker(new DialogueAsset(), " guard "), "coins");
        Assert.Equal(("guard", "coins"), (talk.Speakers[0].Id, talk.Variables[0].Name));
        Assert.Equal("'Night guard' cannot name a speaker: use letters, digits, _ and dots.", Assert.Throws<ArgumentException>(() => DialogueEditing.AddSpeaker(talk, "Night guard")).Message);
        Assert.Contains("already", Assert.Throws<ArgumentException>(() => DialogueEditing.AddSpeaker(talk, "guard")).Message);
        Assert.Contains("already", Assert.Throws<ArgumentException>(() => DialogueEditing.AddVariable(talk, "coins")).Message);
        Assert.Throws<ArgumentException>(() => DialogueEditing.Name("", "an event"));
    }

    [Fact]
    public void A_step_changes_by_the_name_of_its_node()
    {
        var talk = DialogueAsset.Parse(Talk, "talk");
        var changed = DialogueEditing.ChangeStep(talk, "start", 0, step => step with { If = "coins > 3" });
        Assert.Equal("coins > 3", changed.Nodes[0].Steps[0].If);
        Assert.Same(talk, DialogueEditing.ChangeStep(talk, "gone", 0, _ => throw new InvalidOperationException()));
        Assert.Same(talk, DialogueEditing.ChangeStep(talk, "start", 99, _ => throw new InvalidOperationException()));
    }

    [Fact]
    public void One_of_something_is_counted_in_the_singular()
    {
        Assert.Equal("1 node, 1 line or choice, 1 speaker.", StoryEditing.Counts(DialogueAsset.Parse("speaker guard \"Guard\"\n:: start\nguard: Halt.", "talk")));
        Assert.Equal("0 nodes, 0 lines and choices, 0 speakers.", StoryEditing.Counts(new DialogueAsset()));
    }

    [Fact]
    public void Only_boxes_in_the_view_are_drawn()
    {
        Vector2 scroll = new(-100, 0), view = new(400, 300);
        Assert.True(DialogueEditing.InView(scroll, view, new(50, 50), new(150, 90)));
        Assert.False(DialogueEditing.InView(scroll, view, new(0, 50), new(90, 90)));
        Assert.False(DialogueEditing.InView(scroll, view, new(200, 310), new(300, 350)));
    }

    [Fact]
    public void The_window_writes_finished_changes_and_undoes_a_drag_as_one()
    {
        var document = new DialogueDocument(_assets, "talk.dialogue");
        var before = document.Text;
        document.Set(document.Dialogue with { Comment = "a" }, held: true);
        document.Set(document.Dialogue with { Comment = "ab" }, held: true);
        Assert.False(document.Sync(held: true));
        Assert.DoesNotContain("// ab", Read("talk.dialogue"));
        Assert.True(document.Sync(held: false));
        Assert.Contains("// ab", Read("talk.dialogue"));
        document.Undo();
        Assert.Equal(before, document.Text);
        document.Redo();
        Assert.Contains("// ab", document.Text);
        document.Sync(held: false);

        Write("talk.dialogue", ":: start\nnonsense");
        File.SetLastWriteTimeUtc(Path.Combine(_project.Assets, "talk.dialogue"), DateTime.UtcNow.AddMinutes(1));
        document.Sync(held: false);
        Assert.Equal(2, document.Unread);
    }

    [Fact]
    public void The_window_tries_again_when_the_dialogue_is_held()
    {
        var document = new DialogueDocument(_assets, "talk.dialogue");
        var path = Path.Combine(_project.Assets, "talk.dialogue");
        document.Set(document.Dialogue with { Comment = "kept" });
        File.SetAttributes(path, FileAttributes.ReadOnly);
        Assert.ThrowsAny<Exception>(() => document.Sync(held: false));
        File.SetAttributes(path, FileAttributes.Normal);
        Assert.True(document.Sync(held: false));
        Assert.Contains("// kept", Read("talk.dialogue"));

        Write("talk.dialogue", ":: other\n");
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)) document.Sync(held: false);
        Assert.NotNull(document.Error);
        document.Set(document.Dialogue with { Comment = "lost" });
        document.Sync(held: false);
        Assert.Equal(":: other\n", Read("talk.dialogue"));
    }

    [Fact]
    public void An_edit_that_waits_does_not_overwrite_what_another_program_wrote_meanwhile()
    {
        var document = new DialogueDocument(_assets, "talk.dialogue");
        document.Set(document.Dialogue with { Comment = "mine" });
        Write("talk.dialogue", ":: other\n");
        File.SetLastWriteTimeUtc(Path.Combine(_project.Assets, "talk.dialogue"), DateTime.UtcNow.AddMinutes(1));

        Assert.False(document.Sync(held: false));
        Assert.Equal((":: other\n", ":: other\n", true, false), (Read("talk.dialogue"), document.Text, document.Overtaken, document.Unsaved));
        document.Undo();
        Assert.True(document.Sync(held: false));
        Assert.False(document.Overtaken);
        Assert.Contains("// mine", Read("talk.dialogue"));
    }

    [Fact]
    public void The_graph_scrolls_only_to_a_node_that_is_out_of_view()
    {
        Vector2 view = new(400, 300), size = new(200, 100);
        Assert.Equal(new(10, 10), DialogueEditing.IntoView(new(10, 10), view, new(50, 50), size));
        Assert.Equal(new(-900, 100), DialogueEditing.IntoView(new(10, 10), view, new(1000, 0), size));
    }
}
