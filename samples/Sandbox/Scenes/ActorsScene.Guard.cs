using System.Numerics;
using Silk.NET.Input;
using Vultured;
using Vultured.Logic;

/// <summary>
/// The guard's yard to the side of the other stations. A behaviour tree walks the guard round four posts, sends it after an intruder it sees
/// and back to its round once it has caught or lost it. A state machine lights the beacon when the guard raises the alarm. H shows the
/// yard and N makes a noise at its far end. <see cref="GuardDemo"/> drives both graphs from script.
/// </summary>
internal sealed partial class ActorsScene
{
    private static readonly Vector3 YardOrigin = new(45, 0, 0);
    private GuardDemo _guard = null!;

    private void BuildGuardStation()
    {
        var game = _runtime.App;
        var floor = Paint(new(0.34f, 0.38f, 0.42f, 1), roughness: 0.9f);
        var wall = Paint(new(0.52f, 0.47f, 0.41f, 1), roughness: 0.85f);
        var line = Paint(new(0.85f, 0.70f, 0.25f, 1), roughness: 0.6f);
        Block("Yard floor", new(0, -0.1f, 0), new(17, 0.2f, 12), floor);
        Block("Yard wall", new(-2.6f, 0.9f, -1.2f), new(0.4f, 1.8f, 4.2f), wall);
        Block("Yard wall", new(2.6f, 0.9f, 1.2f), new(0.4f, 1.8f, 4.2f), wall);
        Block("Yard crate", new(0, 0.55f, 0), new(1.1f), wall);
        foreach (var post in GuardDemo.Posts) Add("Post", Shared.Cube, line, YardOrigin + post + new Vector3(0, 0.012f, 0), new(0.5f, 0.02f, 0.5f));
        Scene.Navigation.Mesh = NavMeshBaker.Bake(BakeGeometry.Capture(Scene).Navigation, new(0.2f, 0.35f, 1.6f, 0.2f));

        // Of a project's scripts the engine finds these by their attribute. The Sandbox is a program of its own and names them.
        game.RegisterLogic<Sees>();
        game.RegisterLogic<NextPost>();
        game.RegisterLogic<Glow>();
        game.RegisterGraph("guard", GuardDemo.Tree());
        game.RegisterGraph("beacon", GuardDemo.Beacon());

        var capsule = Own(Mesh.Create(Device, MeshData.Capsule(radius: 0.3f, height: 1.6f)));
        var dark = Paint(new(0.10f, 0.13f, 0.18f, 1));
        var intruder = Person("Intruder", new(7.4f, 0, 4.6f), Paint(new(0.85f, 0.25f, 0.18f, 1)));
        var beacon = Add("Beacon", Shared.Sphere, Paint(new(0.25f, 0.25f, 0.28f, 1)), YardOrigin + new Vector3(0, 3.1f, -5.4f), new(0.5f));
        Add("Beacon pole", Shared.Cube, dark, YardOrigin + new Vector3(0, 1.4f, -5.4f), new(0.12f, 2.8f, 0.12f));
        beacon.Components = beacon.Components! with { StateMachine = new() { Graph = "beacon" } };
        var guard = Person("Guard", GuardDemo.Posts[0], Paint(new(0.16f, 0.45f, 0.82f, 1)));
        guard.Components = (guard.Components ?? new()) with { BehaviourTree = new BehaviourTreeSettings { Graph = "guard" }.With("intruder", intruder).With("beacon", beacon) };
        game.AddBehaviour<Trespasser>(intruder).Center = YardOrigin;
        _guard = game.AddBehaviour<GuardDemo>(guard);
        _guard.Center = YardOrigin;

        Node Person(string name, Vector3 position, Material material)
        {
            var node = game.Spawn(new Node(name));
            node.Transform.Position = YardOrigin + position;
            Part("Body", capsule, new(0, 0.8f, 0), Vector3.One, material);
            Part("Visor", Shared.Cube, new(0, 1.25f, -0.24f), new(0.4f, 0.14f, 0.2f), dark);
            return node;

            void Part(string part, Mesh mesh, Vector3 place, Vector3 size, Material paint)
            {
                var child = node.Add(new Node($"{name} {part.ToLowerInvariant()}", mesh, paint));
                (child.Transform.Position, child.Transform.Scale) = (place, size);
            }
        }

        void Block(string name, Vector3 position, Vector3 size, Material material)
        {
            var node = new Node(name, Shared.Cube, material);
            node.Components = node.Components! with { Body = new(), BakeStatic = true };
            (node.Transform.Position, node.Transform.Scale) = (YardOrigin + position, size);
            game.Spawn(node);
        }
    }

    private void ShowYard()
    {
        (_play, _cameras.Active) = (false, false);
        _guard.Active = !_guard.Active;
        if (_guard.Active) PlaceCamera(YardOrigin + new Vector3(0, 10.5f, 9.5f), YardOrigin + new Vector3(0, 0, 0.3f));
        else Overview();
    }

    private void UpdateGuardStation()
    {
        _runtime.Update(Time);
        DrawHint($"H  back to the overview    N  make a noise\nThe guard {_guard.Doing}");
        DrawWorldLabel("BEHAVIOUR TREE", YardOrigin + new Vector3(0, 0.2f, 6.4f));
        DrawWorldLabel(string.Join(" > ", _guard.Running), _guard.Node.WorldMatrix.Translation + new Vector3(0, 2, 0));
        DrawWorldLabel(_guard.BeaconState, YardOrigin + new Vector3(0, 3.7f, -5.4f));
    }
}

/// <summary>
/// Example of graphs from script: builds the tree and the state machine, and then reads and drives the runner of its node. It writes
/// the blackboard and sends an event when there is a noise, listens to what the guard does, and counts the arrests on the blackboard.
/// </summary>
internal sealed class GuardDemo : KeyScript
{
    public static readonly Vector3[] Posts = [new(-6, 0, 4), new(-6, 0, -4), new(6, 0, -4), new(6, 0, 4)];

    private LogicRunner _tree = null!;
    private LogicRunner _beacon = null!;

    public Vector3 Center { get; set; }
    public bool Active { get; set; }
    public IReadOnlyList<string> Running => _tree?.RunningNodes ?? [];
    public string BeaconState => _beacon?.ActiveState ?? "";
    public string Doing => _tree is null ? "" : _tree.IsIn("Chase") ? "chases the intruder." : _tree.IsIn("Look") ? "looks where it last saw or heard something." : "walks its round.";

    public static BehaviourTreeGraph Tree() => new()
    {
        Blackboard =
        [
            new("intruder", BlackboardType.Node), new("beacon", BlackboardType.Node), new("post", BlackboardType.Vector),
            new("round", BlackboardType.Int), new("lead", BlackboardType.Vector) { Note = "Where it last saw or heard something." },
            new("arrests", BlackboardType.Int),
        ],
        Root = 1,
        Nodes =
        [
            new(1, TreeNodeKind.Selector) { Children = [2, 8, 14] },
            new(2, TreeNodeKind.Guard) { Name = "Sees the intruder", Children = [3], Abort = TreeAbort.Both, Conditions = [GraphPart.Of<Sees>(sees => sees.Target = "intruder")] },
            new(3, TreeNodeKind.Sequence) { Name = "Chase", Children = [4, 5, 6, 7] },
            Does(4, GraphPart.Of<SendEvent>(send => (send.Event, send.To) = ("alarm", "beacon"))),
            Does(5, GraphPart.Of<MoveTo>(move => (move.Target, move.Speed, move.StopDistance) = ("intruder", 3.4f, 0.9f))),
            Does(6, GraphPart.Of<SetValue>(set => (set.Key, set.Source, set.Value) = ("arrests", ValueSource.Add, "1"))),
            Does(7, GraphPart.Of<SendEvent>(send => (send.Event, send.To) = ("arrested", "intruder"))),
            new(8, TreeNodeKind.Guard) { Name = "Has a lead", Children = [9], Abort = TreeAbort.LowerPriority, Conditions = [GraphPart.Of<IsSet>(set => set.Key = "lead")] },
            new(9, TreeNodeKind.Sequence) { Name = "Look", Children = [10, 11, 12, 13] },
            Does(10, GraphPart.Of<MoveTo>(move => (move.Target, move.Speed) = ("lead", 2.6f))),
            Does(11, GraphPart.Of<Wait>(wait => wait.Seconds = 0.8f)),
            Does(12, GraphPart.Of<SetValue>(set => (set.Key, set.Source) = ("lead", ValueSource.Empty))),
            Does(13, GraphPart.Of<SendEvent>(send => (send.Event, send.To) = ("clear", "beacon"))),
            new(14, TreeNodeKind.Sequence) { Name = "Patrol", Children = [15, 16, 17] },
            Does(15, GraphPart.Of<NextPost>()),
            Does(16, GraphPart.Of<MoveTo>(move => (move.Target, move.Speed) = ("post", 2))),
            Does(17, GraphPart.Of<Wait>(wait => wait.Seconds = 0.4f)),
        ],
    };

    /// <summary>The beacon turns red at an alarm, blinks while it lasts, and goes out when the guard gives the all-clear or after a while.</summary>
    public static StateMachineGraph Beacon() => new()
    {
        Machine = new()
        {
            States =
            [
                new("Calm") { Enter = [Color(new(0.05f, 0.5f, 0.12f))] },
                new("Alarm")
                {
                    Machine = new()
                    {
                        States = [new("Bright") { Enter = [Color(new(4, 0.25f, 0.1f))] }, new("Dim") { Enter = [Color(new(0.7f, 0.05f, 0.03f))] }],
                        Transitions = [new("Bright", "Dim") { After = 0.3f }, new("Dim", "Bright") { After = 0.3f }],
                    },
                },
            ],
            Transitions = [new(null, "Alarm") { Event = "alarm" }, new("Alarm", "Calm") { Event = "clear" }, new("Alarm", "Calm") { After = 8 }],
        },
    };

    private static TreeNode Does(int id, GraphPart task) => new(id, TreeNodeKind.Task) { Task = task };
    private static GraphPart Color(Vector3 color) => GraphPart.Of<Glow>(glow => glow.Color = color);

    public override void Start()
    {
        _tree = App.GetBehaviourTree(Node)!;
        _beacon = App.GetStateMachine(_tree.Blackboard.Get<Node>("beacon"))!;
        _beacon.Changed += change =>
        {
            if (change.To is "Calm" || change.To?.StartsWith("Alarm", StringComparison.Ordinal) == true && change.From is "Calm") Log.Info($"Guard demo: the beacon goes from {change.From ?? "nothing"} to {change.To}.");
        };
        _tree.Blackboard.Changed += name =>
        {
            if (name == "arrests") Log.Info($"Guard demo: {_tree.Blackboard.Get<int>(name)} arrests.");
        };
    }

    public override void Update(Time time)
    {
        if (!Active || !Pressed(Key.N)) return;
        // The tree has a lead now, which outranks the round.
        _tree.Blackboard.Set("lead", Center + new Vector3(-6, 0, 0));
        Log.Info("Guard demo: a noise.");
    }
}

/// <summary>A condition of its own: the target is near, in front of the guard, and no wall is between them. What it saw last is the guard's lead.</summary>
[LogicNode("Sees", "Guard", Description = "Holds while nothing stands between the eyes and the target.")]
internal sealed class Sees : LogicCondition
{
    [BlackboardKey(BlackboardType.Node)] public string Target = "";
    [Range(0, 50)] public float Distance = 7;
    [Range(0, 360)] public float ViewAngle = 130;

    public override bool Check()
    {
        if (!Blackboard.TryGetPosition(Target, out var target)) return false;
        var eyes = Node.WorldMatrix.Translation + new Vector3(0, 1.2f, 0);
        var way = target + new Vector3(0, 1.2f, 0) - eyes;
        var distance = way.Length();
        if (distance > Distance || distance < 1e-3f) return false;
        var forward = Vector3.Normalize(Vector3.TransformNormal(-Vector3.UnitZ, Node.WorldMatrix));
        if (Vector3.Dot(forward, way / distance) < MathF.Cos(ViewAngle * MathF.PI / 360)) return false;
        if (App.Physics.Raycast(new Ray(eyes, way / distance), distance, out _)) return false;
        Blackboard.Set("lead", target);
        return true;
    }
}

/// <summary>A task of its own: puts the next post of the round on the blackboard.</summary>
[LogicNode("Next post", "Guard")]
internal sealed class NextPost : LogicTask
{
    public override LogicStatus Update(Time time)
    {
        var round = Blackboard.Get<int>("round") + 1;
        Blackboard.Set("round", round);
        Blackboard.Set("post", App.GetBehaviour<GuardDemo>(Node)!.Center + GuardDemo.Posts[round % GuardDemo.Posts.Length]);
        return LogicStatus.Succeeded;
    }
}

/// <summary>Sets the light a node's material gives off.</summary>
[LogicNode("Glow", "Guard")]
internal sealed class Glow : LogicTask
{
    public Vector3 Color;

    public override LogicStatus Update(Time time)
    {
        Node.MeshRenderer!.Material!.EmissiveColor = Color;
        return LogicStatus.Succeeded;
    }
}

/// <summary>Walks through the yard again and again. The event of the guard's tree puts it back outside.</summary>
internal sealed class Trespasser : Behaviour
{
    private static readonly Vector3[] Way = [new(7.4f, 0, 4.6f), new(4.4f, 0, 3.9f), new(4.4f, 0, -2.4f), new(1, 0, -3), new(-1, 0, 2.6f), new(-4.6f, 0, 3), new(-7.6f, 0, 0)];
    private int _next = 1;
    private float _pause = 1;

    public Vector3 Center { get; set; }

    public override void FixedUpdate(Time time)
    {
        if ((_pause -= time.Delta) > 0) return;
        var way = Center + Way[_next] - Node.Transform.Position;
        var stride = 2.1f * time.Delta;
        if (way.Length() <= stride)
        {
            if (++_next == Way.Length) Outside();
            return;
        }
        way = Vector3.Normalize(way);
        Node.Transform.Position += way * stride;
        Node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(-way.X, -way.Z));
    }

    public override void OnLogicEvent(LogicEvent raised)
    {
        if (raised.Name == "arrested") Outside();
    }

    private void Outside() => (Node.Transform.Position, _next, _pause) = (Center + Way[0], 1, 3);
}
