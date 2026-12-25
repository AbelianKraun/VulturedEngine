using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vultured.Editor;
using Vultured.Logic;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>State machines and behaviour trees in a project: the steps of the Logic graph window, the tools, the Problems list, what names the files and what a build carries.</summary>
public sealed class LogicEditingTests : IDisposable
{
    private const string Script = """
        using Vultured;
        using Vultured.Logic;

        namespace Game;

        [LogicNode("Hum", "Sounds", Description = "Hums for a while.")]
        public sealed class Hum : LogicTask
        {
            [Range(0, 10)] public float Pitch = 2;
            [BlackboardKey(BlackboardType.Node)] public string To = "";
            [Asset(AssetKind.Prefab)] public string Note = "";
            public override LogicStatus Update(Time time) => LogicStatus.Succeeded;
        }

        [LogicNode("Is late")]
        public sealed class IsLate : LogicCondition
        {
            public override bool Check() => true;
        }

        public sealed class Unlisted : LogicTask
        {
            public override LogicStatus Update(Time time) => LogicStatus.Succeeded;
        }
        """;

    private readonly string _path = Directory.CreateTempSubdirectory("vultured-logic-").FullName;
    private readonly Workspace _project;
    private readonly ProjectAssets _assets;

    public LogicEditingTests()
    {
        _project = new Workspace(_path);
        _project.Initialize("Logic", demo: false);
        _project.CreateScene("Level", demo: false);
        _assets = new ProjectAssets(_project.Assets);
    }

    public void Dispose() => Directory.Delete(_path, recursive: true);

    private async Task<JsonElement> Call(string tool, object args) =>
        JsonSerializer.SerializeToElement(await new EditorTools(_project).Execute(tool, JsonSerializer.SerializeToElement(args), default), Workspace.Json);

    private static StateMachineGraph Nested => new()
    {
        Machine = new()
        {
            Entry = "Fight",
            States = [new("Idle"), new("Fight") { Machine = new() { Entry = "Aim", States = [new("Reload"), new("Aim")], Transitions = [new("Reload", "Aim") { After = 1 }] } }],
            Transitions = [new("Idle", "Fight/Reload") { Event = "seen" }, new("Fight", "Idle") { Event = "lost" }],
        },
    };

    private static BehaviourTreeGraph Tree => new()
    {
        Root = 1,
        Nodes =
        [
            new(1, TreeNodeKind.Selector) { Children = [2, 3] }, new(2, TreeNodeKind.Guard) { Children = [4], Position = new(-100, 80), Conditions = [GraphPart.Of<IsSet>(set => set.Key = "enemy")] },
            new(3, TreeNodeKind.Task) { Position = new(100, 80), Task = GraphPart.Of<Wait>() }, new(4, TreeNodeKind.Task) { Position = new(-100, 160), Task = GraphPart.Of<MoveTo>(move => move.Target = "enemy") },
        ],
        Blackboard = [new("enemy", BlackboardType.Node)],
    };

    [Fact]
    public void A_renamed_state_keeps_the_transitions_that_go_into_it_and_a_removed_one_takes_them_along()
    {
        var graph = LogicGraphEditing.RenameState(Nested, "Fight", "Reload", "Load");
        graph.Validate();
        Assert.Equal(("Fight/Load", "Load"), (graph.Machine.Transitions[0].To, graph.Machine.Find("Fight")!.Machine!.Transitions[0].From));
        graph = LogicGraphEditing.RenameState(graph, "", "Fight", "Battle");
        graph.Validate();
        Assert.Equal(("Battle", "Battle/Load", "Battle"), (graph.Machine.Entry, graph.Machine.Transitions[0].To, graph.Machine.Transitions[1].From));
        Assert.Throws<ArgumentException>(() => LogicGraphEditing.RenameState(graph, "", "Battle", "Idle"));

        var without = LogicGraphEditing.RemoveState(Nested, "Fight", "Reload");
        without.Validate();
        Assert.Equal(("Fight", 1), (Assert.Single(without.Machine.Transitions).From, without.Machine.Find("Fight")!.Machine!.States.Length));
        without = LogicGraphEditing.RemoveState(Nested, "", "Fight");
        without.Validate();
        Assert.Equal((null, 0), (without.Machine.Entry, without.Machine.Transitions.Length));
        Assert.Equal(["Idle", "Fight", "Fight/Reload", "Fight/Aim"], LogicGraphEditing.Paths(Nested.Machine));
    }

    [Fact]
    public void Transitions_trade_places_with_those_of_the_same_state()
    {
        var graph = LogicGraphEditing.AddTransition(Nested, "", "Idle", "Fight", out var number);
        graph = LogicGraphEditing.MoveTransition(graph, "", number, earlier: true, out var moved);
        Assert.Equal((0, "Fight", "Fight/Reload"), (moved, graph.Machine.Transitions[0].To, graph.Machine.Transitions[2].To));
        Assert.Same(graph, LogicGraphEditing.MoveTransition(graph, "", 0, earlier: true, out _));
    }

    [Fact]
    public void Tree_nodes_connect_in_the_order_they_stand_and_never_in_a_circle()
    {
        var tree = LogicGraphEditing.MoveNode(Tree, 3, new(-300, 80));
        Assert.Equal([3, 2], tree.Find(1)!.Children);
        Assert.Throws<ArgumentException>(() => LogicGraphEditing.Connect(tree, 2, 1));
        Assert.Throws<ArgumentException>(() => LogicGraphEditing.Connect(tree, 3, 4));

        // A decorator lets go of what it held.
        tree = LogicGraphEditing.Connect(tree, 2, 3);
        tree.Validate();
        Assert.Equal([2], tree.Find(1)!.Children);
        Assert.Equal([3], tree.Find(2)!.Children);
        Assert.Null(LogicGraphEditing.ParentOf(tree, 4));

        // A node put above the root becomes the root.
        tree = LogicGraphEditing.AddNode(tree, new(0, TreeNodeKind.Repeat), null, out var top);
        tree = LogicGraphEditing.Connect(tree, top, 1);
        tree.Validate();
        Assert.Equal((5, 5), (top, tree.Root));
        tree = LogicGraphEditing.RemoveNode(tree, 1);
        tree.Validate();
        Assert.Empty(tree.Find(5)!.Children);
        Assert.Equal([5], LogicGraphEditing.Reached(tree));
    }

    [Fact]
    public void A_node_changes_its_kind_and_keeps_only_what_the_new_one_has()
    {
        var tree = LogicGraphEditing.ChangeKind(Tree, 2, TreeNodeKind.Cooldown);
        tree.Validate();
        Assert.Equal((TreeNodeKind.Cooldown, 1f, 0, 4), (tree.Find(2)!.Kind, tree.Find(2)!.Seconds, tree.Find(2)!.Conditions.Length, tree.Find(2)!.Children[0]));
        Assert.DoesNotContain(TreeNodeKind.Selector, LogicGraphEditing.KindsLike(TreeNodeKind.Guard));
    }

    [Fact]
    public void Blackboard_values_change_with_the_fields_that_name_them()
    {
        var graph = (BehaviourTreeGraph)LogicGraphEditing.RenameValue(Tree, "enemy", "prey", LogicType.BuiltIn);
        graph.Validate();
        Assert.Equal(("prey", "prey"), ((string?)graph.Find(2)!.Conditions[0].Fields!["Key"], (string?)graph.Find(4)!.Task!.Fields!["Target"]));
        Assert.Empty(LogicProblems.Check(graph, LogicType.BuiltIn));
        Assert.Equal("enemy", (string?)Tree.Find(4)!.Task!.Fields!["Target"]);
        Assert.Throws<ArgumentException>(() => LogicGraphEditing.RenameValue(LogicGraphEditing.AddValue(graph, BlackboardType.Node, out var added), added, "prey", LogicType.BuiltIn));
    }

    [Fact]
    public void A_field_at_its_default_is_not_kept()
    {
        var type = LogicProblems.Find(LogicType.BuiltIn, typeof(Wait).FullName!)!;
        var seconds = type.Fields.Single(field => field.Name == nameof(Wait.Seconds));
        var part = LogicGraphEditing.SetField(new(type.Type), seconds, 3);
        Assert.Equal(3, (float)part.Fields!["Seconds"]!);
        Assert.Null(LogicGraphEditing.SetField(part, seconds, 1).Fields);
        Assert.Throws<ArgumentException>(() => LogicGraphEditing.SetField(part, seconds, 900));
    }

    [Fact]
    public void Graphs_without_places_are_laid_out()
    {
        Assert.False(LogicGraphEditing.Unplaced(Tree));
        var tree = (BehaviourTreeGraph)LogicGraphEditing.Arrange(Tree);
        Assert.Equal(4, tree.Nodes.Select(node => node.Position).Distinct().Count());
        Assert.True(tree.Find(2)!.Position.X < tree.Find(3)!.Position.X && tree.Find(4)!.Position.Y > tree.Find(2)!.Position.Y);
        Assert.True(LogicGraphEditing.Unplaced(Nested));
        var machine = (StateMachineGraph)LogicGraphEditing.Arrange(Nested);
        Assert.False(LogicGraphEditing.Unplaced(machine));
        Assert.All(machine.Machine.States, state => Assert.NotEqual(machine.Machine.AnyPosition, state.Position));
    }

    [Fact]
    public void Taking_a_machine_out_of_a_state_takes_what_leads_into_it_along()
    {
        var graph = new StateMachineGraph
        {
            Machine = new()
            {
                States = [new("Alpha"), new("Beta") { Machine = new() { States = [new("Aim"), new("Reload")], Transitions = [new("Aim", "Reload")] } }],
                Transitions = [new("Alpha", "Beta/Reload"), new("Alpha", "Beta")],
            },
        };
        var plain = LogicGraphEditing.RemoveMachine(graph, "", "Beta");
        plain.Validate();
        Assert.Null(plain.Machine.States[1].Machine);
        Assert.Equal("Beta", Assert.Single(plain.Machine.Transitions).To);
    }

    [Fact]
    public void A_transition_moves_only_past_one_of_the_same_state()
    {
        var machine = new LogicMachine { States = [new("Alpha"), new("Beta")], Transitions = [new("Alpha", "Beta"), new("Beta", "Alpha"), new("Alpha", "Alpha")] };
        Assert.Equal([(false, true), (false, false), (true, false)],
            Enumerable.Range(0, 3).Select(number => (LogicGraphEditing.CanMove(machine, number, earlier: true), LogicGraphEditing.CanMove(machine, number, earlier: false))));
    }

    [Fact]
    public void An_open_file_undoes_by_gesture_and_takes_over_what_others_write()
    {
        _assets.WriteGraph("Guard.behaviourtree", Tree, overwrite: false);
        var document = new LogicDocument(_assets, "Guard.behaviourtree");
        for (var x = 1; x <= 5; x++) document.Change(graph => LogicGraphEditing.MoveNode((BehaviourTreeGraph)graph, 3, new(100 + x, 80)));
        document.Save();
        Assert.Throws<ArgumentException>(() => document.Change(graph => (BehaviourTreeGraph)graph with { Root = 99 }));
        Assert.Equal(105, ((BehaviourTreeGraph)_assets.ReadGraph("Guard.behaviourtree")).Find(3)!.Position.X);
        document.Undo(redo: false);
        Assert.Equal((100f, false, true), (((BehaviourTreeGraph)document.Graph).Find(3)!.Position.X, document.CanUndo, document.CanRedo));
        document.Undo(redo: true);
        document.Save();

        _assets.WriteGraph("Guard.behaviourtree", Tree with { Blackboard = [new("enemy", BlackboardType.Node), new("other")] }, overwrite: true);
        File.SetLastWriteTimeUtc(_assets.TextureFile("Guard.behaviourtree"), DateTime.UtcNow.AddSeconds(5));
        Assert.True(document.Sync());
        Assert.Equal(2, document.Graph.Blackboard.Length);
        document.Undo(redo: false);
        Assert.Single(document.Graph.Blackboard);
        File.Delete(_assets.TextureFile("Guard.behaviourtree"));
        Assert.False(document.Sync());
    }

    [Fact]
    public void An_edit_never_overwrites_a_graph_that_cannot_be_read()
    {
        _assets.WriteGraph("Guard.behaviourtree", Tree, overwrite: false);
        var path = _assets.TextureFile("Guard.behaviourtree");
        var document = new LogicDocument(_assets, "Guard.behaviourtree");
        document.Change(graph => LogicGraphEditing.MoveNode((BehaviourTreeGraph)graph, 3, new(105, 80)));
        document.Save();

        var kept = File.ReadAllText(path);
        File.WriteAllText(path, "<<<<<<< ours\n" + kept);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(5));
        for (var time = 0; time < 2; time++)
        {
            Assert.True(document.Sync());
            Assert.NotNull(document.Error);
        }
        Assert.False(document.CanUndo);
        document.Undo(redo: false);
        Assert.Throws<InvalidOperationException>(() => document.Change(LogicGraphEditing.Arrange));
        document.Save();
        Assert.StartsWith("<<<<<<<", File.ReadAllText(path));

        File.WriteAllText(path, kept);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(10));
        Assert.True(document.Sync());
        Assert.Null(document.Error);
        document.Change(graph => LogicGraphEditing.MoveNode((BehaviourTreeGraph)graph, 3, new(200, 80)));
    }

    [Fact]
    public void An_edit_that_waits_does_not_overwrite_a_graph_that_another_program_wrote()
    {
        _assets.WriteGraph("Guard.behaviourtree", Tree, overwrite: false);
        var document = new LogicDocument(_assets, "Guard.behaviourtree");
        document.Change(graph => LogicGraphEditing.MoveNode((BehaviourTreeGraph)graph, 3, new(105, 80)));
        _assets.WriteGraph("Guard.behaviourtree", Tree with { Blackboard = [new("enemy", BlackboardType.Node), new("other")] }, overwrite: true);
        File.SetLastWriteTimeUtc(_assets.TextureFile("Guard.behaviourtree"), DateTime.UtcNow.AddSeconds(5));

        Assert.Throws<InvalidOperationException>(document.Save);
        Assert.Equal(2, _assets.ReadGraph("Guard.behaviourtree").Blackboard.Length);
        Assert.True(document.Sync());
        Assert.Equal((2, true, false), (document.Graph.Blackboard.Length, document.Overtaken, document.Unsaved));
        document.Undo(redo: false);
        document.Save();
        Assert.Equal(105, ((BehaviourTreeGraph)_assets.ReadGraph("Guard.behaviourtree")).Find(3)!.Position.X);
    }

    [Fact]
    public async Task The_tools_write_a_graph_change_part_of_it_and_list_the_projects_own_nodes()
    {
        File.WriteAllText(Path.Combine(_project.Assets, "Hum.cs"), Script);
        var nodes = (await Call("logic_nodes", new { })).GetProperty("nodes").EnumerateArray().ToDictionary(node => node.GetProperty("type").GetString()!);
        Assert.Equal(("Hum", "Sounds", "task"), (nodes["Game.Hum"].GetProperty("label").GetString(), nodes["Game.Hum"].GetProperty("category").GetString(), nodes["Game.Hum"].GetProperty("use").GetString()));
        Assert.Equal("condition", nodes["Game.IsLate"].GetProperty("use").GetString());
        Assert.DoesNotContain("Game.Unlisted", nodes.Keys);
        Assert.Contains("Vultured.Logic.MoveTo", nodes.Keys);

        var written = await Call("logic_graph_set", new
        {
            asset = "Hero.behaviourtree",
            settings = new
            {
                root = 1, blackboard = new[] { new { name = "enemy", type = "Node" } },
                nodes = new object[] { new { id = 1, kind = "Sequence", children = new[] { 2, 3 } }, new { id = 2, kind = "Task", task = new { type = "Game.Hum", fields = new { To = "enemy" } } },
                    new { id = 3, kind = "Task", task = new { type = "Game.Gone" } } },
            },
        });
        Assert.Contains("Game.Gone", Assert.Single(written.GetProperty("problems").EnumerateArray()).GetString());
        Assert.False(LogicGraphEditing.Unplaced(_assets.ReadGraph("Hero.behaviourtree")));
        await Call("logic_graph_set", new { asset = "Hero.behaviourtree", settings = new { blackboard = new[] { new { name = "enemy", type = "Text" } } } });
        var problems = (await Call("logic_graph_read", new { asset = "Hero.behaviourtree" })).GetProperty("problems").EnumerateArray().Select(problem => problem.GetString()!).ToArray();
        Assert.Contains(problems, problem => problem.Contains("'enemy' is a Text"));

        await Assert.ThrowsAnyAsync<Exception>(() => Call("logic_graph_set", new { asset = "Hero.behaviourtree", settings = new { machine = new { } } }));
        await Assert.ThrowsAnyAsync<Exception>(() => Call("logic_graph_set", new { asset = "Hero.behaviourtree", settings = new { root = 7 } }));
        await Assert.ThrowsAnyAsync<Exception>(() => Call("logic_graph_set", new { asset = "Hero.json", settings = new { } }));
        Assert.Equal(3, ((BehaviourTreeGraph)_assets.ReadGraph("Hero.behaviourtree")).Nodes.Length);
    }

    private async Task<Guid> Character(string component, object settings)
    {
        var id = (await Call("node_add", new { scene = "Level", name = "Guard" })).GetProperty("changed").GetProperty("id").GetGuid();
        await Call("component_set", new { scene = "Level", nodeId = id, component, settings });
        return id;
    }

    [Fact]
    public async Task The_component_takes_start_values_one_by_one_and_only_a_file_of_its_kind()
    {
        _assets.WriteGraph("Guard.behaviourtree", Tree, overwrite: false);
        _assets.WriteGraph("Door.statemachine", Nested, overwrite: false);
        var id = await Character("behaviourTree", new { graph = "Guard.behaviourtree", values = new { alert = true } });
        await Call("component_set", new { scene = "Level", nodeId = id, component = "behaviourTree", settings = new { values = new { round = 3 } } });
        BehaviourTreeSettings Saved() => SceneEditing.Find(_project.Load("Level").Scene, id).Components!.BehaviourTree!;
        Assert.Equal((true, 3), ((bool)Saved().Values!["alert"]!, (int)Saved().Values!["round"]!));
        await Call("component_set", new { scene = "Level", nodeId = id, component = "behaviourTree", settings = new { values = new { alert = (bool?)null } } });
        Assert.Equal("round", Assert.Single(Saved().Values!).Key);
        await Assert.ThrowsAnyAsync<Exception>(() => Character("behaviourTree", new { graph = "Door.statemachine" }));
        await Assert.ThrowsAnyAsync<Exception>(() => Character("stateMachine", new { graph = "Gone.statemachine" }));
        // One that a script registers has no ending.
        await Character("stateMachine", new { graph = "door" });
    }

    [Fact]
    public async Task Problems_name_missing_classes_loose_nodes_and_values_the_graph_does_not_have()
    {
        var tree = LogicGraphEditing.AddNode(Tree, new(0, TreeNodeKind.Task) { Task = new("Game.Gone") }, 1, out _);
        tree = LogicGraphEditing.AddNode(tree, new(0, TreeNodeKind.Sequence) { Name = "Loose" }, null, out _);
        _assets.WriteGraph("Guard.behaviourtree", tree, overwrite: false);
        _assets.WriteGraph("Door.statemachine", LogicGraphEditing.AddState(Nested, "", new("Lost") { Enter = [new(typeof(IsSet).FullName!)] }, out _), overwrite: false);
        var id = await Character("behaviourTree", new { graph = "Guard.behaviourtree", values = new { gold = 3, enemy = new { node = Guid.NewGuid() } } });

        var problems = ProjectScan.Run(_project, [], LogicType.BuiltIn);
        Assert.Contains(problems, problem => problem is { Asset: "Guard.behaviourtree", Level: LogLevel.Error, Source: ProblemSource.References } && problem.Message.Contains("Game.Gone"));
        Assert.Contains(problems, problem => problem.Asset == "Guard.behaviourtree" && problem.Message.StartsWith("Loose:", StringComparison.Ordinal));
        Assert.Contains(problems, problem => problem.Asset == "Door.statemachine" && problem.Message.Contains("Lost") && problem.Message.Contains("No transition"));
        Assert.Contains(problems, problem => problem.Asset == "Door.statemachine" && problem.Message.Contains("is a condition"));
        Assert.Contains(problems, problem => problem.NodeId == id && problem.Message.Contains("'gold'"));
        Assert.Contains(problems, problem => problem.NodeId == id && problem.Message.Contains("'enemy'") && problem.Message.Contains("not in the scene"));
        Assert.DoesNotContain(problems, problem => problem.BlocksPlay);

        // While the scripts do not compile nothing can tell which classes are missing.
        Assert.DoesNotContain(ProjectScan.Run(_project, null), problem => problem.Message.Contains("Game.Gone"));

        File.WriteAllText(_assets.TextureFile("Door.statemachine"), "{ broken");
        Assert.Contains(ProjectScan.Import(_assets), problem => problem.Asset == "Door.statemachine" && problem.Level == LogLevel.Error);
    }

    [Fact]
    public async Task What_names_a_graph_follows_it_and_a_build_carries_it_with_what_it_uses()
    {
        _assets.WriteGraph("Inner.statemachine", Nested, overwrite: false);
        _assets.WriteGraph("Guard.behaviourtree", LogicGraphEditing.AddNode(Tree, new(0, TreeNodeKind.Task) { Task = GraphPart.Of<RunGraph>(run => run.Graph = "Inner.statemachine") }, 1, out _), overwrite: false);
        var id = await Character("behaviourTree", new { graph = "Guard.behaviourtree" });
        _assets.MoveAsset("Guard.behaviourtree", "Watch.behaviourtree");
        _assets.NewFolder("", "Graphs");
        _assets.MoveAsset("Inner.statemachine", "Graphs/Inner.statemachine");
        var scene = _project.Load("Level");
        Assert.Equal("Watch.behaviourtree", SceneEditing.Find(scene.Scene, id).Components!.BehaviourTree!.Graph);
        Assert.Equal("Graphs/Inner.statemachine", (string?)((BehaviourTreeGraph)_assets.ReadGraph("Watch.behaviourtree")).Nodes[^1].Task!.Fields!["Graph"]!["asset"]);
        Assert.Empty(_assets.MissingReferences());

        var shipped = BuildExport.Requested(_project, _assets, [scene], [], []).Select(asset => asset.Key).ToArray();
        Assert.Contains("Watch.behaviourtree", shipped);
        Assert.Contains("Graphs/Inner.statemachine", shipped);
    }

    [Fact]
    public void Each_copy_of_a_prefab_keeps_the_nodes_of_its_own_start_values()
    {
        var (_, scene) = (0, _project.Load("Level").Scene);
        var guard = scene.Root.Add(new Node("Guard"));
        var post = guard.Add(new Node("Post"));
        guard.Components = new() { BehaviourTree = new BehaviourTreeSettings { Graph = "guard" }.With("post", post) };
        _project.Prefabs.Create("Guard.prefab.json", guard);
        var copy = _project.Prefabs.Instantiate(scene, "Guard.prefab.json", null);
        Assert.NotEqual(post.Id, copy.Children[0].Id);
        Assert.Equal(copy.Children[0].Id, (Guid)copy.Components!.BehaviourTree!.Values!["post"]!["node"]!);
    }

    [Fact]
    public async Task Scripts_of_a_project_are_found_by_their_attribute()
    {
        File.WriteAllText(Path.Combine(_project.Assets, "Hum.cs"), Script);
        var assembly = new ScriptAssembly((await new ScriptSources(_project).Compile(default)).Assembly);
        try
        {
            Assert.Equal(["Game.Hum", "Game.IsLate"], assembly.LogicNames);
            var hum = assembly.DescribeLogic().Single(type => type.Type == "Game.Hum");
            Assert.Equal((10d, AssetKind.Prefab), (hum.Fields.Single(field => field.Name == "Pitch").Max, hum.Fields.Single(field => field.Name == "Note").Asset));
        }
        finally { assembly.Unload(); }
    }
}
