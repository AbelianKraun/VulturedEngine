using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using Vultured.Logic;

namespace Vultured.Tests;

/// <summary>State machines and behaviour trees on nodes of a scene that runs as the player runs it, driven from scripts.</summary>
[Collection("Physics")]
public sealed class LogicGraphTests
{
    private const float Frame = 1f / 60;

    private sealed class Stage : IDisposable
    {
        private readonly ScriptAssembly _scripts = new(Type.EmptyTypes);
        private readonly string _saves = Directory.CreateTempSubdirectory("vultured-logic-").FullName;
        private readonly Time _time = new();
        private SceneRuntime? _runtime;

        public Scene Scene { get; } = new();
        public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal);
        public AppServices App => Runtime.App;

        private SceneRuntime Runtime => _runtime ??= new(null!, Scene, null, new()
        {
            Saves = new(new SaveGames(new FileSaveStorage(_saves))),
            OpenAsset = key => Files.TryGetValue(key, out var text) ? new MemoryStream(Encoding.UTF8.GetBytes(text)) : throw new FileNotFoundException($"no {key}", key),
        }, isolatedWidgets: true, sharedScripts: _scripts);

        public Node Add(string name, NodeComponents? components = null, Vector3 position = default)
        {
            var node = new Node(name) { Components = components };
            node.Transform.Position = position;
            return App.Spawn(node);
        }

        /// <summary>A node with a graph that a script built.</summary>
        public LogicRunner Run(LogicGraph graph, Func<LogicSettings, LogicSettings>? configure = null)
        {
            App.RegisterLogic<Note>();
            App.RegisterLogic<Hold>();
            App.RegisterGraph("graph", graph);
            LogicSettings settings = graph is BehaviourTreeGraph ? new BehaviourTreeSettings { Graph = "graph" } : new StateMachineSettings { Graph = "graph" };
            settings = configure?.Invoke(settings) ?? settings;
            var node = Add("Guard", new() { BehaviourTree = settings as BehaviourTreeSettings, StateMachine = settings as StateMachineSettings, Saveable = new() });
            return (graph is BehaviourTreeGraph ? App.GetBehaviourTree(node) : App.GetStateMachine(node))!;
        }

        public void Step(int frames = 1)
        {
            for (var frame = 0; frame < frames; frame++)
            {
                _time.Advance(Frame);
                Runtime.Update(_time);
            }
        }

        public string Problems => string.Join('\n', App.Problems.All.Select(problem => problem.Message));

        public void Dispose()
        {
            _runtime?.Dispose();
            _scripts.Unload();
            try { Directory.Delete(_saves, true); }
            catch (IOException) { }
        }
    }

    /// <summary>Appends to the blackboard value "log" when it begins, and when it ends.</summary>
    [LogicNode("Note")]
    private sealed class Note : LogicTask
    {
        public string Text = "";
        public LogicStatus Result = LogicStatus.Succeeded;

        public override LogicStatus Update(Time time)
        {
            Blackboard.Set("log", Blackboard.Get<string>("log") + Text);
            return Result;
        }
    }

    /// <summary>Runs until it is broken off.</summary>
    [LogicNode("Hold")]
    private sealed class Hold : LogicTask
    {
        public string Text = "";
        public override void Enter() => Blackboard.Set("log", Blackboard.Get<string>("log") + Text + "(");
        public override LogicStatus Update(Time time) => LogicStatus.Running;
        public override void Exit() => Blackboard.Set("log", Blackboard.Get<string>("log") + ")");
    }

    private static readonly BlackboardEntry[] Values =
        [new("log", BlackboardType.Text), new("alarm"), new("count", BlackboardType.Int), new("target", BlackboardType.Node), new("speed", BlackboardType.Float) { Default = 2 }];

    private static GraphPart Says(string text) => GraphPart.Of<Note>(note => note.Text = text);
    private static GraphPart Holds(string text) => GraphPart.Of<Hold>(hold => hold.Text = text);
    private static GraphPart Alarm(bool not = false) => GraphPart.Of<Compare>(compare => compare.Key = "alarm", not);
    private static string Log(LogicRunner runner) => runner.Blackboard.Get<string>("log");

    // ---- State machine ---------------------------------------------------------------------------------------------

    private static StateMachineGraph Fight { get; } = new()
    {
        Blackboard = Values,
        Machine = new()
        {
            Entry = "Idle",
            States =
            [
                new("Idle") { Enter = [Says("i")], Exit = [Says("I")] },
                new("Fight")
                {
                    Enter = [Says("f")], Exit = [Says("F")],
                    Machine = new()
                    {
                        States = [new("Aim") { Enter = [Says("a")] }, new("Shoot") { Enter = [Says("s")], Exit = [Says("S")] }, new("Again") { History = StateHistory.Shallow }],
                        Transitions = [new("Aim", "Shoot") { Event = "fire" }],
                    },
                },
                new("Dead") { Final = true },
            ],
            Transitions =
            [
                new("Idle", "Fight") { Conditions = [Alarm()] },
                new("Fight", "Idle") { Conditions = [Alarm(not: true)] },
                new("Idle", "Fight/Again") { Event = "resume" },
                new(null, "Dead") { Event = "die" },
            ],
        },
    };

    [Fact]
    public void StatesFollowConditionsEventsAndHistory()
    {
        using var stage = new Stage();
        var runner = stage.Run(Fight);
        stage.Step();
        Assert.Equal("Idle", runner.ActiveState);

        runner.Blackboard.Set("alarm", true);
        stage.Step();
        Assert.Equal("Fight/Aim", runner.ActiveState);
        Assert.True(runner.IsIn("Fight"));
        Assert.Equal("iIfa", Log(runner));

        runner.Send("fire");
        stage.Step();
        Assert.Equal("Fight/Shoot", runner.ActiveState);
        runner.Blackboard.Set("alarm", false);
        stage.Step();
        Assert.Equal("iIfasSFi", Log(runner));

        // The history state brings back the state that was active in the machine last.
        runner.Send("resume");
        runner.Blackboard.Set("alarm", true);
        stage.Step();
        Assert.Equal("Fight/Shoot", runner.ActiveState);

        runner.Send("die");
        stage.Step();
        Assert.False(runner.IsRunning);
        Assert.Equal(LogicStatus.Succeeded, runner.Status);
        Assert.Contains(runner.History, change => change is { From: "Fight/Aim", To: "Fight/Shoot", Reason: "event fire" });
    }

    [Fact]
    public void AStateEndsWithItsTasksAndAfterATime()
    {
        using var stage = new Stage();
        var runner = stage.Run(new StateMachineGraph
        {
            Blackboard = Values,
            Machine = new()
            {
                States =
                [
                    new("Work") { Update = [GraphPart.Of<Wait>(wait => wait.Seconds = 0.5f), Says("w")] },
                    new("Rest") { Update = [Holds("r")] },
                ],
                Transitions = [new("Work", "Rest") { Outcome = StateOutcome.Succeeded }, new("Rest", "Work") { After = 0.25f }],
            },
        });
        stage.Step(29);
        Assert.Equal("Work", runner.ActiveState);
        stage.Step(3);
        Assert.Equal("Rest", runner.ActiveState);
        stage.Step(12);
        Assert.Equal("Rest", runner.ActiveState);
        stage.Step(4);
        Assert.Equal("Work", runner.ActiveState);
        Assert.StartsWith("wr()w", Log(runner));
    }

    [Fact]
    public void AnEventMovesOneTransitionAndIsGoneAfterwards()
    {
        using var stage = new Stage();
        var runner = stage.Run(new StateMachineGraph
        {
            Machine = new()
            {
                States = [new("A"), new("B"), new("C")],
                Transitions = [new("A", "B") { Event = "next" }, new("B", "C") { Event = "next" }],
            },
        });
        stage.Step();
        runner.Send("next");
        stage.Step(5);
        Assert.Equal("B", runner.ActiveState);
        runner.Send("next");
        runner.Send("unknown");
        stage.Step();
        Assert.Equal("C", runner.ActiveState);
    }

    // ---- Behaviour tree --------------------------------------------------------------------------------------------

    /// <summary>Numbers nodes and links them from a nested form.</summary>
    private static BehaviourTreeGraph Tree(Branch root)
    {
        var nodes = new List<TreeNode>();
        Add(root);
        return new() { Blackboard = Values, Root = 1, Nodes = [.. nodes] };

        int Add(Branch branch)
        {
            var id = nodes.Count + 1;
            nodes.Add(null!);
            nodes[id - 1] = branch.Node with { Id = id, Children = [.. branch.Below.Select(Add)] };
            return id;
        }
    }

    private sealed record Branch(TreeNode Node, params Branch[] Below);
    private static Branch Do(GraphPart task) => new(new(0, TreeNodeKind.Task) { Task = task });
    private static Branch Of(TreeNodeKind kind, params Branch[] below) => new(new(0, kind), below);
    private static GraphPart Fails(string text) => GraphPart.Of<Note>(note => { note.Text = text; note.Result = LogicStatus.Failed; });
    private static LogicSettings Once(LogicSettings settings) => (BehaviourTreeSettings)settings with { Loop = false };

    [Theory]
    [InlineData(TreeNodeKind.Sequence, "ab", LogicStatus.Failed)]
    [InlineData(TreeNodeKind.Selector, "a", LogicStatus.Succeeded)]
    [InlineData(TreeNodeKind.Parallel, "abc", LogicStatus.Failed)]
    public void CompositesRunTheirChildren(TreeNodeKind kind, string log, LogicStatus status)
    {
        using var stage = new Stage();
        var runner = stage.Run(Tree(Of(kind, Do(Says("a")), Do(Fails("b")), Do(Says("c")))), Once);
        stage.Step(2);
        Assert.False(runner.IsRunning);
        Assert.Equal((log, status), (Log(runner), runner.Status));
    }

    [Fact]
    public void DecoratorsChangeWhatTheirChildReturns()
    {
        using var stage = new Stage();
        var runner = stage.Run(Tree(Of(TreeNodeKind.Sequence,
            Of(TreeNodeKind.Inverter, Do(Fails("a"))),
            Of(TreeNodeKind.Succeed, Do(Fails("b"))),
            new(new(0, TreeNodeKind.Repeat) { Count = 3 }, Do(Says("c"))),
            Of(TreeNodeKind.Inverter, new Branch(new(0, TreeNodeKind.TimeLimit) { Seconds = 0.2f }, Do(Holds("d")))),
            Do(Says("e")))), Once);
        stage.Step(4);
        Assert.Equal("abcccd(", Log(runner));
        stage.Step(20);
        Assert.Equal("abcccd()e", Log(runner));
        Assert.Equal(LogicStatus.Succeeded, runner.Status);
    }

    [Fact]
    public void ACooldownKeepsItsChildFromRunning()
    {
        using var stage = new Stage();
        var runner = stage.Run(Tree(Of(TreeNodeKind.Selector, new Branch(new(0, TreeNodeKind.Cooldown) { Seconds = 0.5f }, Do(Says("shout "))), Do(Says(".")))));
        stage.Step(20);
        Assert.StartsWith("shout ...", Log(runner));
        Assert.DoesNotContain("shout", Log(runner)[6..]);
        stage.Step(15);
        Assert.Contains("shout", Log(runner)[6..]);
    }

    [Fact]
    public void AGuardTakesOverFromLowerPrioritiesAndGivesUpWhenItNoLongerHolds()
    {
        using var stage = new Stage();
        var runner = stage.Run(Tree(Of(TreeNodeKind.Selector,
            new Branch(new(0, TreeNodeKind.Guard) { Conditions = [Alarm()], Abort = TreeAbort.Both }, Do(Holds("chase"))),
            Do(Holds("patrol")))));
        stage.Step(3);
        Assert.Equal(["Selector", "Hold"], runner.RunningNodes);
        runner.Blackboard.Set("alarm", true);
        stage.Step(2);
        Assert.Equal("patrol()chase(", Log(runner));
        runner.Blackboard.Set("alarm", false);
        stage.Step(2);
        Assert.Equal("patrol()chase()patrol(", Log(runner));
    }

    [Theory]
    [InlineData(TreeAbort.None, "patrol(")]
    [InlineData(TreeAbort.Self, "patrol(")]
    [InlineData(TreeAbort.LowerPriority, "patrol()chase(")]
    public void AGuardBreaksOffOnlyWhatItIsSetTo(TreeAbort abort, string log)
    {
        using var stage = new Stage();
        var runner = stage.Run(Tree(Of(TreeNodeKind.Selector,
            new Branch(new(0, TreeNodeKind.Guard) { Conditions = [Alarm()], Abort = abort }, Do(Holds("chase"))),
            Do(Holds("patrol")))));
        stage.Step(2);
        runner.Blackboard.Set("alarm", true);
        stage.Step(2);
        Assert.Equal(log, Log(runner));
        runner.Blackboard.Set("alarm", false);
        stage.Step(2);
        // Without Self the child goes on although the condition no longer holds.
        Assert.Equal(log, Log(runner));
    }

    [Fact]
    public void ASubTreeSharesTheBlackboard()
    {
        using var stage = new Stage();
        stage.Files["Logic/inner.behaviourtree"] = Tree(Do(Says("inner"))).ToJson();
        var runner = stage.Run(Tree(Of(TreeNodeKind.Sequence, Do(GraphPart.Of<RunGraph>(run => run.Graph = "Logic/inner.behaviourtree")), Do(Says(" outer")))), Once);
        stage.Step(2);
        Assert.Equal("inner outer", Log(runner));
        Assert.Equal("", stage.Problems);
    }

    [Fact]
    public void AGraphThatRunsItselfIsReported()
    {
        using var stage = new Stage();
        stage.Files["loop.behaviourtree"] = Tree(Do(GraphPart.Of<RunGraph>(run => run.Graph = "loop.behaviourtree"))).ToJson();
        stage.Add("Guard", new() { BehaviourTree = new() { Graph = "loop.behaviourtree" } });
        stage.Step(2);
        Assert.Contains("probably runs itself", stage.Problems);
    }

    // ---- Built-in tasks --------------------------------------------------------------------------------------------

    [Fact]
    public void MoveToWalksAroundAHoleInTheNavigationMeshAndFollowsAMovingNode()
    {
        using var stage = new Stage();
        // A wall splits the floor but for a gap at the far side.
        stage.Scene.Navigation.Mesh = NavMeshBaker.Bake(
            [.. Quad(-5, -5, 5, -0.5f), .. Quad(-5, 0.5f, 5, 5), .. Quad(3, -0.5f, 5, 0.5f)], new(0.25f, 0, 1));
        var thief = stage.Add("Thief", position: new(-3, 0, 3));
        var runner = stage.Run(Tree(Do(GraphPart.Of<MoveTo>(move => (move.Target, move.Speed, move.StopDistance) = ("target", 5, 0.5f)))),
            settings => ((BehaviourTreeSettings)Once(settings)).With("target", thief));
        runner.Node.Transform.Position = new(-3, 0, -3);
        var crossed = float.NegativeInfinity;
        for (var frame = 0; frame < 300 && (frame == 0 || runner.IsRunning); frame++)
        {
            thief.Transform.Position += new Vector3(0.01f, 0, 0);
            stage.Step();
            if (MathF.Abs(runner.Node.Transform.Position.Z) < 0.4f) crossed = MathF.Max(crossed, runner.Node.Transform.Position.X);
        }
        Assert.Equal(LogicStatus.Succeeded, runner.Status);
        Assert.True(crossed > 2.7f, $"It crossed at {crossed}.");
        Assert.True(Vector3.Distance(runner.Node.Transform.Position, thief.Transform.Position) < 0.6f);

        static IEnumerable<BakeTriangle> Quad(float x0, float z0, float x1, float z1) =>
            [new(new(x0, 0, z0), new(x0, 0, z1), new(x1, 0, z1)), new(new(x0, 0, z0), new(x1, 0, z1), new(x1, 0, z0))];
    }

    [Fact]
    public void MoveToFailsWhenItsTargetIsGone()
    {
        using var stage = new Stage();
        var thief = stage.Add("Thief", position: new(3, 0, 0));
        var runner = stage.Run(Tree(Do(GraphPart.Of<MoveTo>(move => move.Target = "target"))), settings => ((BehaviourTreeSettings)Once(settings)).With("target", thief));
        stage.Step(5);
        Assert.True(runner.IsRunning);
        Assert.True(runner.Node.Transform.Position.X > 0.05f);
        stage.App.Destroy(thief);
        stage.Step(2);
        Assert.False(runner.Blackboard.IsSet("target"));
        Assert.Equal(LogicStatus.Failed, runner.Status);
    }

    private sealed class Listener : Behaviour
    {
        public List<string> Heard { get; } = [];
        public override void OnLogicEvent(LogicEvent raised) => Heard.Add(raised.Name);
    }

    [Fact]
    public void ValuesEventsAndScriptsReachEachOther()
    {
        using var stage = new Stage();
        var runner = stage.Run(Tree(Of(TreeNodeKind.Selector,
            new Branch(new(0, TreeNodeKind.Guard) { Conditions = [GraphPart.Of<EventSent>(sent => sent.Event = "wake")] }, Of(TreeNodeKind.Sequence,
                Do(GraphPart.Of<SetValue>(set => (set.Key, set.Source, set.Value) = ("count", ValueSource.Add, "2"))),
                Do(GraphPart.Of<SetValue>(set => (set.Key, set.Value) = ("speed", "3.5"))),
                Do(GraphPart.Of<SetValue>(set => (set.Key, set.Source) = ("target", ValueSource.Self))),
                Do(GraphPart.Of<SendEvent>(send => send.Event = "awake")))))));
        var listener = stage.App.AddBehaviour<Listener>(runner.Node);
        stage.Step(3);
        Assert.Empty(listener.Heard);
        runner.Send("wake");
        stage.Step(3);
        runner.Send("wake");
        stage.Step(3);
        Assert.Equal(["awake", "awake"], listener.Heard);
        Assert.Equal(4, runner.Blackboard.Get<int>("count"));
        Assert.Equal(3.5f, runner.Blackboard.Get<float>("speed"));
        Assert.Same(runner.Node, runner.Blackboard.Get<Node>("target"));
    }

    [Fact]
    public void ConditionsReadTheWorldAndTheBlackboard()
    {
        using var stage = new Stage();
        var thief = stage.Add("Thief", position: new(0, 0, -4));
        var runner = stage.Run(Tree(Of(TreeNodeKind.Selector,
            new Branch(new(0, TreeNodeKind.Guard)
            {
                Conditions =
                [
                    GraphPart.Of<IsNear>(near => (near.Target, near.Distance, near.ViewAngle) = ("target", 5, 90)),
                    GraphPart.Of<Compare>(compare => (compare.Key, compare.Is, compare.Value) = ("speed", ValueComparison.AtLeast, "2")),
                ],
                Abort = TreeAbort.Both,
            }, Do(Holds("see"))),
            Do(Holds("blind")))), settings => ((BehaviourTreeSettings)settings).With("target", thief));
        stage.Step(2);
        Assert.True(runner.IsIn("Guard"));
        thief.Transform.Position = new(0, 0, 4);
        stage.Step(2);
        Assert.False(runner.IsIn("Guard"));
        thief.Transform.Position = new(0, 0, -4);
        stage.Step(2);
        Assert.True(runner.IsIn("Guard"));
        runner.Blackboard.Set("speed", 1f);
        stage.Step(2);
        Assert.Equal("see()blind()see()blind(", Log(runner));
    }

    // ---- Control, saves, cost --------------------------------------------------------------------------------------

    [Fact]
    public void AScriptStopsStartsAndRemovesAGraph()
    {
        using var stage = new Stage();
        var runner = stage.Run(Tree(Do(Holds("x"))), settings => settings with { AutoStart = false });
        stage.Step(3);
        Assert.False(runner.IsRunning);
        runner.Start();
        stage.Step(2);
        Assert.Equal("x(", Log(runner));
        runner.Stop();
        Assert.Equal("x()", Log(runner));
        runner.Start();
        stage.Step();
        Assert.Equal("x(", Log(runner));
        runner.Node.Components = runner.Node.Components! with { BehaviourTree = null };
        stage.Step();
        Assert.False(runner.IsRunning);
        Assert.Equal("x()", Log(runner));
        Assert.Null(stage.App.GetBehaviourTree(runner.Node));
    }

    [Fact]
    public void ATaskThatThrowsStopsItsGraphOnly()
    {
        using var stage = new Stage();
        var runner = stage.Run(Tree(Do(GraphPart.Of<SetValue>(set => (set.Key, set.Source) = ("nothing", ValueSource.Self)))));
        stage.Step(3);
        Assert.False(runner.IsRunning);
        Assert.Contains("The blackboard has no value 'nothing'", stage.Problems);
    }

    [Fact]
    public void AMissingClassIsReportedAndItsTaskFails()
    {
        using var stage = new Stage();
        var runner = stage.Run(Tree(Of(TreeNodeKind.Selector, Do(new("Game.Gone")), Do(Holds("plan b")))));
        stage.Step(2);
        Assert.Contains("no task class 'Game.Gone'", stage.Problems);
        Assert.Equal("plan b(", Log(runner));
    }

    [Fact]
    public void ATreeGoesOnWhereASaveLeftIt()
    {
        using var stage = new Stage();
        var thief = stage.Add("Thief");
        var runner = stage.Run(Tree(Of(TreeNodeKind.Sequence, Do(Says("a")), Do(GraphPart.Of<Wait>(wait => wait.Seconds = 1)), Do(Says("b")), Do(Holds("c")))));
        stage.Step(30);
        runner.Blackboard.Set("count", 7);
        runner.Blackboard.Set("target", thief);
        stage.App.Saves.Save("slot");
        stage.Step(60);
        runner.Blackboard.Set("count", 9);
        runner.Blackboard.Clear("target");
        Assert.Equal("abc(", Log(runner));

        stage.App.Saves.Load("slot");
        stage.Step(1);
        runner = stage.App.GetBehaviourTree(runner.Node)!;
        Assert.Equal((7, "a"), (runner.Blackboard.Get<int>("count"), Log(runner)));
        Assert.Same(thief, runner.Blackboard.Get<Node>("target"));
        stage.Step(25);
        Assert.Equal("a", Log(runner));
        stage.Step(10);
        Assert.Equal("abc(", Log(runner));
    }

    [Fact]
    public void AStateMachineGoesOnWhereASaveLeftIt()
    {
        using var stage = new Stage();
        var runner = stage.Run(Fight);
        runner.Blackboard.Set("alarm", true);
        stage.Step(2);
        runner.Send("fire");
        stage.Step(2);
        stage.App.Saves.Save("slot");
        runner.Blackboard.Set("alarm", false);
        stage.Step(2);
        Assert.Equal("Idle", runner.ActiveState);
        stage.App.Saves.Load("slot");
        stage.Step(2);
        runner = stage.App.GetStateMachine(runner.Node)!;
        Assert.Equal("Fight/Shoot", runner.ActiveState);
        runner.Blackboard.Set("alarm", false);
        stage.Step();
        Assert.EndsWith("SFi", Log(runner));
    }

    [Fact]
    public void StepsAllocateNothing()
    {
        using var stage = new Stage();
        var thief = stage.Add("Thief", position: new(0, 0, 50));
        var tree = stage.Run(Tree(Of(TreeNodeKind.Selector,
            new Branch(new(0, TreeNodeKind.Guard) { Conditions = [Alarm(), GraphPart.Of<IsNear>(near => near.Target = "target")], Abort = TreeAbort.Both }, Do(Holds("x"))),
            Of(TreeNodeKind.Parallel,
                Do(GraphPart.Of<MoveTo>(move => (move.Target, move.Speed) = ("target", 0.1f))),
                Of(TreeNodeKind.Repeat, Do(GraphPart.Of<SetValue>(set => (set.Key, set.Source, set.Value) = ("count", ValueSource.Add, "1"))))))),
            settings => ((BehaviourTreeSettings)settings).With("target", thief));
        stage.Step(5);
        for (var step = 0; step < 100; step++) tree.Step(Frame);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var step = 0; step < 1000; step++) tree.Step(Frame);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.True(tree.IsRunning);
        Assert.Equal(1105, tree.Blackboard.Get<int>("count"));
    }

    // ---- Beginnings ------------------------------------------------------------------------------------------------

    [Fact]
    public void AGraphSavedBeforeItsFirstStepBeginsAfterTheLoad()
    {
        using var stage = new Stage();
        var runner = stage.Run(Tree(Do(Holds("x"))));
        runner.Blackboard.Set("count", 7);
        runner.Send("early");
        stage.App.Saves.Save("slot");
        stage.Step(3);
        stage.App.Saves.Load("slot");
        stage.Step(3);
        runner = stage.App.GetBehaviourTree(runner.Node)!;
        Assert.True(runner.IsRunning);
        Assert.Equal((7, "x("), (runner.Blackboard.Get<int>("count"), Log(runner)));
    }

    [Fact]
    public void ASaveOfAnotherGraphLeavesTheOneOfNowToBegin()
    {
        using var stage = new Stage();
        var runner = stage.Run(Tree(Do(Holds("old"))));
        stage.Step(3);
        stage.App.Saves.Save("slot");
        stage.App.RegisterGraph("newer", Tree(Do(Holds("new"))));
        runner.Node.Components = runner.Node.Components! with { BehaviourTree = new() { Graph = "newer" } };
        stage.App.Saves.Load("slot");
        stage.Step(3);
        runner = stage.App.GetBehaviourTree(runner.Node)!;
        Assert.Equal("new(", Log(runner));
        // A graph that runs goes on when a save of another comes.
        stage.App.Saves.Load("slot");
        stage.Step(3);
        Assert.True(stage.App.GetBehaviourTree(runner.Node)!.IsRunning);
    }

    [Fact]
    public void AnEventSentRightAfterTheComponentWasSetIsHeard()
    {
        using var stage = new Stage();
        stage.App.RegisterGraph("door", new StateMachineGraph { Machine = new() { States = [new("Closed"), new("Open")], Transitions = [new("Closed", "Open") { Event = "open" }] } });
        var door = stage.Add("Door");
        door.Components = new() { StateMachine = new() { Graph = "door" } };
        stage.App.GetStateMachine(door)!.Send("open");
        stage.Step(3);
        Assert.Equal("Open", stage.App.GetStateMachine(door)!.ActiveState);
    }

    /// <summary>Makes a node and asks for its own graph in every step.</summary>
    [LogicNode("Spawner")]
    private sealed class Spawner : LogicTask
    {
        public override LogicStatus Update(Time time)
        {
            App.Spawn(new Node("Bullet"));
            App.GetBehaviourTree(Node)!.Blackboard.Set("count", Blackboard.Get<int>("count") + 1);
            return LogicStatus.Running;
        }
    }

    [Fact]
    public void ATaskThatSpawnsAndLooksUpAGraphHoldsNoOtherUp()
    {
        using var stage = new Stage();
        stage.App.RegisterLogic<Spawner>();
        stage.App.RegisterGraph("spawner", Tree(Do(GraphPart.Of<Spawner>())));
        var nodes = Enumerable.Range(0, 3).Select(index => stage.Add($"Guard {index}", new() { BehaviourTree = new() { Graph = "spawner" } })).ToArray();
        stage.Step(20);
        Assert.Single(nodes.Select(node => stage.App.GetBehaviourTree(node)!.Blackboard.Get<int>("count")).Distinct());
        Assert.True(stage.App.GetBehaviourTree(nodes[2])!.Blackboard.Get<int>("count") > 10);
    }

    [LogicNode("Faulty")]
    private sealed class Faulty : LogicTask
    {
        public override void Created() => throw new NullReferenceException("half made");
        public override LogicStatus Update(Time time) => LogicStatus.Succeeded;
    }

    [LogicNode("Counted")]
    private sealed class Counted : LogicTask
    {
        public static int Alive;
        public override void Created() => Alive++;
        public override void Released() => Alive--;
        public override LogicStatus Update(Time time) => LogicStatus.Running;
    }

    [Fact]
    public void ATaskThatCannotBeMadeStopsItsGraphOnly()
    {
        using var stage = new Stage();
        stage.App.RegisterLogic<Faulty>();
        stage.App.RegisterLogic<Counted>();
        stage.App.RegisterGraph("faulty", Tree(Of(TreeNodeKind.Sequence, Do(GraphPart.Of<Counted>()), Do(GraphPart.Of<Faulty>()))));
        var broken = stage.Add("Broken", new() { BehaviourTree = new() { Graph = "faulty" } });
        var runner = stage.Run(Tree(Do(Holds("x"))));
        stage.Step(3);
        Assert.Contains("half made", stage.Problems);
        Assert.False(stage.App.GetBehaviourTree(broken)!.IsRunning);
        Assert.Equal((0, "x("), (Counted.Alive, Log(runner)));
    }

    [Fact]
    public void ATaskStartsAConversationAndWaitsForItsEnd()
    {
        using var stage = new Stage();
        stage.Files["talk.dialogue"] = "speaker guard \"Guard\"\n:: start\nguard: Halt!\n";
        var runner = stage.Run(Tree(Of(TreeNodeKind.Sequence, Do(GraphPart.Of<StartDialogue>(talk => talk.Dialogue = "talk.dialogue")), Do(Holds("x")))));
        stage.Step(2);
        var conversation = stage.App.Dialogue.Current!;
        Assert.Same(runner.Node, conversation.Owner);
        Assert.Equal("", Log(runner));
        conversation.Skip();
        stage.Step(2);
        Assert.Equal("x(", Log(runner));
        // Broken off, it ends the conversation.
        runner.Start();
        stage.Step(2);
        conversation = stage.App.Dialogue.Current!;
        runner.Stop();
        Assert.True(conversation.IsOver);
    }

    // ---- Files -----------------------------------------------------------------------------------------------------

    [Fact]
    public void GraphsKeepTheirContentInFiles()
    {
        var tree = Tree(Of(TreeNodeKind.Selector, new Branch(new(0, TreeNodeKind.Guard) { Conditions = [Alarm(not: true)], Abort = TreeAbort.Both, Position = new(10, 20) }, Do(Says("a")))));
        Assert.Equal(tree.ToJson(), BehaviourTreeGraph.Parse(tree.ToJson()).ToJson());
        Assert.Equal(Fight.ToJson(), StateMachineGraph.Parse(Fight.ToJson()).ToJson());
        Assert.Contains("\"kind\": \"Guard\"", tree.ToJson());
    }

    public static TheoryData<string, string> Broken { get; } = new()
    {
        { """{"root":1,"nodes":[{"id":1,"kind":"Sequence","children":[2]}]}""", "does not exist" },
        { """{"root":1,"nodes":[{"id":1},{"id":2,"children":[3]},{"id":3,"children":[2]}]}""", "below itself" },
        { """{"root":1,"nodes":[{"id":1,"children":[2,2]},{"id":2,"kind":"Task"}]}""", "more than one place" },
        { """{"blackboard":[{"name":"a"},{"name":"a"}]}""", "two blackboard values" },
        { """{"blackboard":[{"name":"a","type":"Int","default":"x"}]}""", "whole number" },
    };

    [Theory]
    [MemberData(nameof(Broken))]
    public void ATreeThatIsNotInOrderIsRefused(string json, string problem) =>
        Assert.Contains(problem, Assert.Throws<InvalidDataException>(() => BehaviourTreeGraph.Parse(json)).Message);

    [Fact]
    public void AStateMachineThatIsNotInOrderIsRefused()
    {
        void Refuses(string problem, LogicMachine machine) =>
            Assert.Contains(problem, Assert.Throws<ArgumentException>(new StateMachineGraph { Machine = machine }.Validate).Message);
        Refuses("two states", new() { States = [new("A"), new("A")] });
        Refuses("not one of the states", new() { States = [new("A")], Transitions = [new("A", "B")] });
        Refuses("without '/'", new() { States = [new("A/B")] });
        Refuses("only history states", new() { States = [new("A") { History = StateHistory.Deep }] });
    }

    [Fact]
    public void ABlackboardKeepsItsTypes()
    {
        using var stage = new Stage();
        var values = stage.Run(Tree(Do(Holds("")))).Blackboard;
        Assert.Equal(2, values.Get<float>("speed"));
        Assert.False(values.IsSet("count"));
        values.Set("count", 3);
        Assert.Equal(3f, values.Get<float>("count"));
        Assert.Contains("is a Int, not a String", Assert.Throws<ArgumentException>(() => values.Get<string>("count")).Message);
        Assert.Throws<ArgumentException>(() => values.Set("speed", float.NaN));
        Assert.Throws<ArgumentException>(() => values.Set("other", 1));
    }
}
