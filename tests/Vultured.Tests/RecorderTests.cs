using System.Numerics;
using Vultured.Editor;
using Vultured.Physics;
using Vultured.Physics2D;

namespace Vultured.Tests;

/// <summary>Recording a running scene, taking it back, playing it again and saving it, through the desktop's scene runtime without a window.</summary>
[Collection("Physics")]
public sealed class RecorderTests : IDisposable
{
    private const float Frame = 1f / 60;

    /// <summary>The example of a behaviour that takes its own state along: health that a timer drains.</summary>
    private sealed class Health : Behaviour, IRecordable
    {
        public int Points = 100;
        public string Mood = "calm";
        public GameTimer Drain = null!;
        public override void Start() => Drain = App.Every(0.25, () => (Points, Mood) = (Points - 1, Points < 98 ? "hurt" : "calm"));
        public void Record(RecordWriter state)
        {
            state.Write(Points);
            state.Write(Mood);
        }

        public void Restore(RecordReader state) => (Points, Mood) = (state.ReadInt(), state.ReadString()!);
    }

    private readonly ScriptAssembly _scripts = new([typeof(Health)]);
    private readonly Scene _scene = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("vultured-recorder-tests").FullName;
    private readonly SceneRuntime _runtime;

    public RecorderTests() => _runtime = new(null!, _scene, null,
        new() { Saves = new(new SaveGames(new FileSaveStorage(Path.Combine(_folder, "saves")))), AssetPath = key => Path.Combine(_folder, key) }, isolatedWidgets: true, sharedScripts: _scripts);

    private AppServices App => _runtime.App;

    public void Dispose()
    {
        _runtime.Dispose();
        _scripts.Unload();
        Directory.Delete(_folder, recursive: true);
    }

    private void Run(int frames)
    {
        for (var frame = 0; frame < frames; frame++)
        {
            App.Time.Advance(Frame);
            _runtime.Update(App.Time);
        }
    }

    private Node Add(string name, Vector3 position, NodeComponents? components = null, Node? parent = null)
    {
        var node = new Node(name) { Components = components };
        node.Transform.Position = position;
        return App.Spawn(node, parent);
    }

    private Node Box(string name, Vector3 position, Node? parent = null) =>
        Add(name, position, new() { Body = new() { Motion = BodyMotion.Dynamic, BoxSize = Vector3.One, Mass = 2 } }, parent);

    private void Floor() => Add("Floor", new(0, -0.5f, 0), new() { Body = new() { BoxSize = new(60, 1, 60) } });

    private static void Near(Vector3 expected, Vector3 actual, float tolerance = 1e-4f) =>
        Assert.True(Vector3.Distance(expected, actual) <= tolerance, $"expected {expected}, got {actual}");

    /// <summary>Graphs are not a part of the past: they wait while it is shown and go on from the present.</summary>
    [Fact]
    public void A_rewind_leaves_the_graphs_where_they_are()
    {
        App.RegisterGraph("lamp", new Vultured.Logic.StateMachineGraph
        {
            Blackboard = [new("lit", Vultured.Logic.BlackboardType.Int)],
            Machine = new() { States = [new("Off"), new("On")], Transitions = [new("Off", "On") { After = 0.5f }, new("On", "Off") { Event = "off" }] },
        });
        var node = Add("Lamp", default, new() { StateMachine = new() { Graph = "lamp" } });
        App.Recorder.Start();
        Run(20);
        var then = App.Recorder.End;
        Run(40);
        var graph = App.GetStateMachine(node)!;
        graph.Blackboard.Set("lit", 7);
        Assert.Equal("On", graph.ActiveState);
        var seconds = graph.StateSeconds;

        App.Recorder.Seek(then);
        Run(30);
        Assert.Equal(("On", 7), (graph.ActiveState, graph.Blackboard.Get<int>("lit")));
        Assert.Equal(seconds, graph.StateSeconds, 0.05);
        App.Recorder.Resume();
        graph.Send("off");
        Run(2);
        Assert.Equal("Off", graph.ActiveState);
        Run(40);
        Assert.Equal("On", graph.ActiveState);
    }

    // ---- The log ----------------------------------------------------------------------------------------------

    [Fact]
    public void A_log_gives_every_word_back_and_drops_whole_stretches()
    {
        var random = new Random(3);
        var layout = new StateLayout([], [], 40);
        var log = new StateLog();
        var frames = new List<int[]>();
        var words = new int[40];
        for (var frame = 0; frame < 400; frame++)
        {
            for (var word = 0; word < words.Length; word++)
                words[word] = word switch { < 10 => word, < 20 => words[word] + word, < 30 => random.Next(int.MinValue, int.MaxValue), _ => frame % 50 == 0 ? random.Next() : words[word] };
            frames.Add([.. words]);
            log.Append(layout, words, frame);
        }
        foreach (var frame in new[] { 0, 399, 200, 61, 60, 59, 7 }) Assert.Equal(frames[frame], log.Read(frame, out _));

        log.Trim(long.MaxValue, 100);
        Assert.InRange(log.Count, 100, 100 + log.KeyInterval);
        Assert.Equal(399, log.Last);
        var first = log.First;
        Assert.Equal(frames[(int)first], log.Read(first, out _));

        log.Cut(first + 30);
        Assert.Equal(first + 30, log.Last);
        log.Append(layout, frames[0], first + 31);
        Assert.Equal(frames[(int)first + 30], log.Read(first + 30, out _));
        Assert.Equal(frames[0], log.Read(first + 31, out _));
        Assert.Equal(log.Bytes, log.Segments.Sum(static segment => segment.Bytes) + layout.Bytes);

        log.Clear();
        Assert.Equal(0, log.Bytes);
    }

    // ---- Rewinding --------------------------------------------------------------------------------------------

    [PhysXFact]
    public void A_stack_that_was_knocked_over_stands_again_and_falls_the_same_way()
    {
        Floor();
        var boxes = Enumerable.Range(0, 5).Select(index => Box($"Box {index}", new(0, 0.5f + index, 0))).ToArray();
        Run(60);
        App.Recorder.Start();
        Run(30);
        var stood = boxes.Select(box => box.Transform.Position).ToArray();
        var knock = App.Recorder.End;
        App.GetBody(boxes[3])!.LinearVelocity = new(6, 1, 0);
        Run(20);
        var falling = App.Recorder.End;
        var (at, speeds) = (boxes.Select(box => App.GetBody(box)!.Position).ToArray(), boxes.Select(box => App.GetBody(box)!.LinearVelocity).ToArray());
        Run(70);
        var fallen = boxes.Select(box => App.GetBody(box)!.Position).ToArray();
        Assert.True(Vector3.Distance(stood[3], fallen[3]) > 1);

        // Back in the middle of the fall they have the speed they had, and end up close to where they did.
        App.Recorder.Seek(falling);
        for (var box = 0; box < boxes.Length; box++) Near(at[box], boxes[box].Transform.Position);
        App.Recorder.Resume();
        for (var box = 0; box < boxes.Length; box++) Near(speeds[box], App.GetBody(boxes[box])!.LinearVelocity);
        Run(70);
        for (var box = 0; box < boxes.Length; box++) Near(fallen[box], App.GetBody(boxes[box])!.Position, 0.6f);

        App.Recorder.Seek(knock);
        App.Recorder.Resume();
        Run(120);
        for (var box = 0; box < boxes.Length; box++) Near(stood[box], boxes[box].Transform.Position, 0.02f);
    }

    [PhysXFact]
    public void Rewinding_runs_back_in_real_time_while_the_game_stands_still()
    {
        var ball = Box("Ball", new(0, 50, 0));
        App.Recorder.Start();
        Run(121);
        List<string> events = [];
        App.Recorder.RewindStarted += () => events.Add("start");
        App.Recorder.BeginReached += () => events.Add("begin");
        App.Recorder.EndReached += () => events.Add("end");
        App.Recorder.Resumed += back => events.Add($"resumed {back}");

        App.Recorder.Rewind(2);
        Assert.Equal((RecorderState.Rewinding, true, 0f), (App.Recorder.State, App.Time.IsHeld, App.Time.Delta));
        var (total, now) = (App.Time.Total, ball.Transform.Position.Y);
        Run(30);
        Assert.Equal(total, App.Time.Total);
        Assert.Equal(1, App.Recorder.Cursor, 0.02);
        Assert.True(ball.Transform.Position.Y > now + 10);
        Run(40);
        Assert.Equal(App.Recorder.Begin, App.Recorder.Cursor);
        App.Recorder.Speed = 4;
        Run(60);
        App.Recorder.Cancel();
        Assert.Equal(["start", "begin", "end", "resumed 0"], events);
        Assert.False(App.Time.IsHeld);
        // The body is up to a step ahead of where the node was drawn.
        Near(new(0, now, 0), ball.Transform.Position, 0.4f);
        var speed = App.GetBody(ball)!.LinearVelocity.Y;
        Assert.True(speed < -15, $"It falls on with {speed} m/s.");
    }

    [PhysXFact]
    public void Nodes_that_came_later_are_hidden_and_go_with_the_rewind()
    {
        App.Recorder.Start();
        var old = Add("Old", default);
        Run(10);
        var later = Box("Later", new(0, 5, 0));
        Run(10);
        App.Recorder.Seek(0.05);
        Assert.False(later.Visible);
        App.Recorder.Cancel();
        Assert.True(later.Visible);
        Run(5);
        App.Recorder.Seek(0.05);
        App.Recorder.Resume();
        Assert.Null(later.Parent);
        Assert.NotNull(old.Parent);
        Assert.Equal(0.05, App.Recorder.End, 3);
        Run(6);
        Assert.Equal(0.15, App.Recorder.End, 3);
    }

    [Fact]
    public void A_node_from_the_pool_is_another_one_each_time()
    {
        App.Prefabs.Register("spark", new Node("Spark"));
        App.Recorder.Start();
        var first = App.Prefabs.Spawn("spark", new Vector3(1, 0, 0));
        Run(10);
        App.Prefabs.Despawn(first);
        Run(10);
        var later = App.Prefabs.Spawn("spark", new Vector3(9, 0, 0));
        Assert.Same(first, later);
        Run(10);
        App.Recorder.Seek(5 * Frame);
        Assert.False(later.Visible);
        Near(new(9, 0, 0), later.Transform.Position);
        // What scripts add while they look back is of now.
        var marker = Add("Marker", default);
        App.Recorder.Seek(6 * Frame);
        Assert.True(marker.Visible);
        App.Recorder.Cancel();
        Assert.True(later.Visible && marker.Visible);
        Run(1);
        App.Recorder.Seek(5 * Frame);
        App.Recorder.Resume();
        Assert.Null(later.Parent);
        Assert.Null(marker.Parent);
    }

    [Fact]
    public void Timers_and_the_state_of_behaviours_go_back_with_their_nodes()
    {
        var player = Add("Player", default);
        var other = Add("Other", default);
        var (health, bystander) = (App.AddBehaviour<Health>(player), App.AddBehaviour<Health>(other));
        List<string> calls = [];
        App.AddBehaviour<Planner>(player, planner => planner.Plan = app => app.After(1.5, () => calls.Add("once")));
        App.Recorder.Start(player);
        Run(61);
        Assert.Equal((96, 96), (health.Points, bystander.Points));
        App.AddBehaviour<Planner>(player, planner => planner.Plan = app => app.After(0.1, () => calls.Add("later")));
        App.AddBehaviour<Planner>(player, planner => planner.Plan = app => app.After(1.2, () => calls.Add("never")));
        Run(60);
        Assert.Equal(["later", "once"], calls);
        Assert.Equal((92, "hurt"), (health.Points, health.Mood));

        App.Recorder.Seek(0.1);
        Assert.Equal((100, "calm"), (health.Points, health.Mood));
        Assert.Equal(92, bystander.Points);
        App.Recorder.Resume();
        Run(60);
        Assert.Equal(96, health.Points);
        Assert.Equal(["later", "once"], calls);
        Run(36);
        // The call that had run comes again; the ones planned after the moment do not.
        Assert.Equal(["later", "once", "once"], calls);
        Assert.Equal(92 - 6, bystander.Points);

        // A second time, further back than where the first one went.
        App.Recorder.Seek(0);
        App.Recorder.Resume();
        Run(97);
        Assert.Equal(["later", "once", "once", "once"], calls);
        // The other node's timer never noticed: a call every quarter of a second of all the game that ran.
        Assert.InRange(bystander.Points, 79, 80);
    }

    [Fact]
    public void Scripts_on_the_root_of_the_scene_go_back_too()
    {
        Add("Node", default);
        App.Recorder.Start();
        Run(2);
        var health = App.AddBehaviour<Health>(_scene.Root);
        Run(10);
        health.Points = 7;
        Run(10);
        App.Recorder.Seek(5 * Frame);
        Assert.Equal(100, health.Points);
        App.Recorder.Resume();
        Assert.Equal(100, health.Points);
        // What is saved holds the nodes below it, as before.
        Assert.Equal(["Node"], App.Recorder.Capture().Nodes);
    }

    private sealed class Planner : Behaviour
    {
        public Action<AppServices>? Plan;
        public override void Start() => Plan?.Invoke(App);
    }

    [Fact]
    public void Flat_bodies_and_characters_go_back()
    {
        Add("Ground", new(0, -1, 0), new() { RigidBody2D = new() { Motion = BodyMotion.Static }, Colliders = null });
        var parent = Add("Parent", new(3, 0, 0));
        parent.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.4f);
        var body = Add("Body", new(0, 8, 0), new() { RigidBody2D = new() }, parent);
        App.GetBody2D(body)!.AngularVelocity = 2;
        App.Recorder.Start();
        Run(20);
        var recorded = App.GetBody2D(body)!;
        var (position, angle, speed, end) = (recorded.Position, recorded.Angle, recorded.LinearVelocity, App.Recorder.End);
        Run(40);
        App.Recorder.Seek(end);
        App.Recorder.Resume();
        Assert.Equal((position, speed), (recorded.Position, recorded.LinearVelocity));
        Assert.Equal(angle, recorded.Angle, 5);
        Near(new(position, 0), body.WorldMatrix.Translation, 1e-3f);
        Run(1);
        Assert.True(Vector2.Distance(position, recorded.Position) is > 0.01f and < 0.5f);
    }

    [Fact]
    public void An_animator_goes_back_to_the_clips_it_played()
    {
        var bone = new Node("Bone");
        var figure = new Node("Figure");
        figure.Add(bone);
        App.Spawn(figure);
        var clips = new[] { Slide("Walk", 2, 4), Slide("Run", 1, 10) };
        var animator = new Animator(new ModelInstance(figure, clips, new() { [0] = bone }, []));
        animator.Play("Walk");
        App.SetAnimator(figure, animator);
        App.Recorder.Start();
        Run(30);
        var at = bone.Transform.Position;
        animator.Play("Run", fade: 0.5f);
        Run(15);
        var (fading, end) = (bone.Transform.Position, App.Recorder.End);
        Run(60);
        App.Recorder.Seek(end);
        Near(fading, bone.Transform.Position, 1e-3f);
        App.Recorder.Seek(29 * Frame);
        Near(at, bone.Transform.Position, 1e-3f);
        App.Recorder.Resume();
        Assert.Equal("Walk", clips[animator.ClipIndex].Name);
        Run(10);
        Near(at + new Vector3(10 * Frame * 2, 0, 0), bone.Transform.Position, 1e-3f);

        static AnimationClip Slide(string name, float seconds, float to) =>
            new(name, [new VectorChannel(0, AnimationPath.Translation, AnimationInterpolation.Linear, [0, seconds], [Vector3.Zero, new(to, 0, 0)])]);
    }

    [PhysXFact]
    public void What_broke_is_whole_again()
    {
        App.Breakables.Register("slab", FractureData.Create(FractureTests.Box(new(2, 2, 0.1f)), new() { Pieces = 20, Seed = 1 }));
        var wall = Add("Wall", new(0, 1, 0), new() { MeshRenderer = new(), Body = new() { BoxSize = new(2, 2, 0.1f) }, Breakable = new() { Fracture = "slab" } });
        var breakable = App.GetBreakable(wall)!;
        App.Recorder.Start();
        Run(10);
        breakable.Break(new(0.5f, 1.5f, 0), 0.3f);
        Run(20);
        var (some, middle) = (breakable.Attached.ToArray(), App.Recorder.End);
        breakable.Break(new(-0.5f, 0.5f, 0), 0.4f);
        Run(20);
        Assert.True(breakable.Attached.Count < some.Length && some.Length < 20);

        App.Recorder.Seek(middle);
        App.Recorder.Resume();
        Assert.Equal(some, breakable.Attached);
        var debris = _scene.Breakables.Debris.Sum(static part => part.Pieces.Count);
        Assert.Equal(20 - some.Length, debris);

        App.Recorder.Seek(0);
        Assert.False(breakable.ShowsPieces);
        App.Recorder.Resume();
        Assert.False(breakable.IsBroken);
        Assert.Empty(_scene.Breakables.Debris);
    }

    [PhysXFact]
    public void A_character_goes_back_with_its_fall()
    {
        Floor();
        var walker = Add("Walker", new(0, 8, 0), new() { Character = new() { Keyboard = false } });
        var character = App.GetCharacter(walker)!;
        App.Recorder.Start();
        Fall(30);
        var end = App.Recorder.End;
        var (foot, motion) = (character.FootPosition, character.Motion);
        Assert.True(motion.Vertical < -3);
        Fall(90);
        Assert.True(character.IsGrounded);
        App.Recorder.Seek(end);
        App.Recorder.Resume();
        Near(foot, character.FootPosition, 1e-3f);
        Assert.Equal(motion, character.Motion);
        Fall(90);
        Assert.True(character.IsGrounded);

        void Fall(int frames)
        {
            for (var frame = 0; frame < frames; frame++)
            {
                character.Move(Vector3.Zero, Frame);
                Run(1);
            }
        }
    }

    [PhysXTheory]
    [InlineData(VehicleBackend.PhysX)]
    [InlineData(VehicleBackend.Raycast)]
    public void A_vehicle_goes_on_as_it_was(VehicleBackend backend)
    {
        Floor();
        var car = Add("Car", new(0, 1, 0), new() { Vehicle = new() { Backend = backend, ProceduralBody = false, EngineSound = false, PlayerControlled = false, FollowCamera = false } });
        var vehicle = App.GetVehicle(car)!;
        Run(30);
        App.Recorder.Start();
        vehicle.Throttle = 1;
        Run(90);
        var (position, speed, spin, end) = (vehicle.Body.Position, vehicle.Body.LinearVelocity, vehicle.Wheels[2].AngularVelocity, App.Recorder.End);
        Assert.True(speed.Length() > 2, $"It drives at {speed}.");
        vehicle.Throttle = 0;
        vehicle.Brake = 1;
        Run(60);
        var braked = vehicle.Body.Position;
        App.Recorder.Seek(end);
        App.Recorder.Resume();
        Near(position, vehicle.Body.Position);
        Near(speed, vehicle.Body.LinearVelocity, 1e-3f);
        Assert.Equal(spin, vehicle.Wheels[2].AngularVelocity, 3);
        Assert.Equal((1f, 0f), (vehicle.Throttle, vehicle.Brake));
        vehicle.Throttle = 0;
        vehicle.Brake = 1;
        Run(60);
        // The wheels and the engine of the PhysX vehicle start over, so it brakes a little later.
        Near(braked, vehicle.Body.Position, backend == VehicleBackend.PhysX ? 1.5f : 0.05f);
    }

    [Fact]
    public void An_animator_controller_goes_back_to_its_state_and_its_blend()
    {
        var node = Character(out var animator, new()
        {
            Parameters = [new() { Name = "speed" }, new() { Name = "go", Kind = AnimatorParameterKind.Trigger }],
            Base = new()
            {
                States = [new() { Name = "Stand", Clip = "Idle" }, new() { Name = "Gait", Blend = new() { ParameterX = "speed", Points = [new() { Clip = "Walk" }] } }],
                Transitions = [new() { From = "Stand", To = "Gait", Duration = 0.5f, Conditions = [new() { Parameter = "go", Is = AnimatorComparison.On }] },
                    new() { From = "Gait", To = "Stand", ExitTime = 1 }],
            },
        });
        App.Recorder.Start();
        Run(20);
        animator.SetTrigger("go");
        Run(15);
        var (machine, end) = (animator.StateMachine!, App.Recorder.End);
        var (blend, leg) = (machine.Transition!.Value, node.Find("UpperLeg.L")!.Transform.Rotation);
        Assert.Equal("Gait", machine.State);
        Run(100);
        Assert.Equal("Stand", machine.State);

        App.Recorder.Seek(10 * Frame);
        Assert.Equal(("Stand", null), (machine.State, machine.Transition));
        App.Recorder.Seek(end);
        Assert.Equal("Gait", machine.State);
        Assert.Equal(blend.Progress, machine.Transition!.Value.Progress, 1e-3f);
        Assert.True(MathF.Abs(Quaternion.Dot(leg, node.Find("UpperLeg.L")!.Transform.Rotation)) > 0.99999f);
        App.Recorder.Resume();
        Run(16);
        Assert.Equal(("Gait", null), (machine.State, machine.Transition));
        Run(100);
        Assert.Equal("Stand", machine.State);
    }

    [PhysXFact]
    public void A_character_that_fell_stands_again_and_lies_again()
    {
        Floor();
        var node = Character(out _);
        var ragdoll = App.GetCharacterRagdoll(node)!;
        App.Recorder.Start();
        Run(30);
        var standing = Head();
        Assert.True(ragdoll.Fall(new(0, 0, 120), "Chest"));
        Run(20);
        var (falling, end) = (Head(), App.Recorder.End);
        Run(200);
        var lying = Head();
        Assert.InRange(lying.Y, 0, 0.45f);

        App.Recorder.Seek(20 * Frame);
        Run(1);
        Assert.Equal(RagdollState.Animated, ragdoll.State);
        Near(standing, Head(), 0.03f);
        App.Recorder.Seek(end);
        Run(1);
        Assert.Equal(RagdollState.Ragdoll, ragdoll.State);
        Near(falling, Head(), 0.12f);
        App.Recorder.Cancel();
        Run(1);
        Near(lying, Head(), 0.02f);

        App.Recorder.Seek(end);
        App.Recorder.Resume();
        Run(200);
        Assert.InRange(Head().Y, 0, 0.45f);
        App.Recorder.Seek(20 * Frame);
        App.Recorder.Resume();
        Run(30);
        Assert.Equal(RagdollState.Animated, ragdoll.State);
        Near(standing, Head(), 0.03f);

        Vector3 Head() => node.Find("Head")!.WorldMatrix.Translation;
    }

    [PhysXFact]
    public void The_fall_of_a_character_becomes_a_clip()
    {
        Floor();
        var node = Character(out _);
        App.Recorder.Start(node);
        Run(10);
        App.GetCharacterRagdoll(node)!.Fall(new(0, 0, 120), "Chest");
        Run(200);
        var lying = node.Find("Head")!.WorldMatrix.Translation;
        App.SaveClip(App.Recorder.Capture(), "Clips/fall.glb");
        // The character lies where it did.
        Run(2);
        Near(lying, node.Find("Head")!.WorldMatrix.Translation, 0.02f);

        var saved = GltfImporter.Import(Path.Combine(_folder, "Clips", "fall.glb"));
        var copy = ModelHierarchy.CreateHierarchy(saved, "fall.glb");
        var player = new Animator(ModelInstance.Bind(saved, copy)) { Loop = false };
        player.Play("fall");
        Assert.True(copy.Find("Head")!.WorldMatrix.Translation.Y > 1.2f);
        player.Seek(200f / 60);
        player.Evaluate();
        Assert.InRange(copy.Find("Head")!.WorldMatrix.Translation.Y, 0, 0.45f);

        // A state machine plays it, and a step of a cutscene asks for it and waits until the figure lies.
        App.Destroy(node);
        copy.Transform.Position = new(4, 0, 0);
        App.Spawn(copy);
        var stunt = new AnimatorSettings().Create(ModelInstance.Bind(saved, copy), new AnimatorController
        {
            Parameters = [new() { Name = "trip", Kind = AnimatorParameterKind.Trigger }],
            Base = new()
            {
                States = [new() { Name = "Stand", Clip = "fall", Speed = 0 }, new() { Name = "Fall", Clip = "fall", Loop = false }, new() { Name = "Lie" }],
                Transitions = [new() { From = "Stand", To = "Fall", Duration = 0, Conditions = [new() { Parameter = "trip", Is = AnimatorComparison.On }] },
                    new() { From = "Fall", To = "Lie", ExitTime = 1, Duration = 0 }],
            },
        });
        App.SetAnimator(copy, stunt);
        Run(5);
        Assert.Equal("Stand", stunt.StateMachine!.State);
        var before = App.Problems.All.Count;
        var film = App.Cutscenes.Play(new CutsceneSettings
        {
            Steps = [new() { Action = CutsceneAction.Parameter, Parameter = "trip", State = "Fall" }, new() { Action = CutsceneAction.Parameter, State = "Lie" }],
        }, copy);
        Run(60);
        Assert.Equal(("Fall", false), (stunt.StateMachine.State, film.IsOver));
        Run(170);
        Assert.Equal(("Lie", true), (stunt.StateMachine.State, film.IsOver));
        Assert.Equal(before, App.Problems.All.Count);
        // Skipping goes straight to the state.
        stunt.StateMachine.Play("Stand");
        App.Cutscenes.Play(new CutsceneSettings { Steps = [new() { Action = CutsceneAction.Parameter, Parameter = "trip", State = "Lie" }] }, copy).Skip();
        Assert.Equal("Lie", stunt.StateMachine.State);
    }

    private Node Character(out Animator animator, AnimatorController? controller = null)
    {
        var model = RagdollHumanoid.Create(Vector4.One);
        var root = ModelHierarchy.CreateHierarchy(model, "mannequin.glb");
        root.Name = "Mannequin";
        root.Components = new() { CharacterRagdoll = controller is null ? new() : null };
        App.Spawn(root);
        animator = new AnimatorSettings { ClipIndex = 0 }.Create(ModelInstance.Bind(model, root), controller);
        App.SetAnimator(root, animator);
        return root;
    }

    /// <summary>The runtime draws a ragdoll with the graphics card, so here it stands alone.</summary>
    [PhysXFact]
    public void A_ragdoll_falls_on_from_where_it_was()
    {
        using var world = new PhysicsWorld();
        world.CreateStatic(new ColliderShape.Box(new(100, 1, 100)), new(0, -0.5f, 0));
        var model = RagdollHumanoid.Create(Vector4.One);
        var place = Matrix4x4.CreateTranslation(8, 1, 0);
        using var rig = RagdollBuilder.Build(world, new SkinPose(new Skeleton(model, 0)), RagdollHumanoid.Description, place);
        rig.SetAnimation(model.Animations[0], 0, place, 0);
        rig.EnterRagdoll();
        Fall(30);
        var names = new RecordNames();
        var state = new RecordWriter(names);
        rig.Write(state);
        var words = state.Words.ToArray();
        var (at, speeds) = (rig.Bodies.Select(static body => body.Position).ToArray(), rig.Bodies.Select(static body => body.LinearVelocity).ToArray());
        Fall(60);
        var end = rig.Bodies.Select(static body => body.Position).ToArray();

        foreach (var getUp in new[] { false, true })
        {
            // It goes back from another mode too.
            if (getUp) rig.BeginRecovery(1);
            rig.Show(new(words, 0, words.Length, names), null, 0);
            rig.Continue(new(words, 0, words.Length, names), 0);
            Assert.Equal(RagdollMode.Ragdoll, rig.Mode);
            for (var limb = 0; limb < at.Length; limb++)
            {
                Near(at[limb], rig.Bodies[limb].Position);
                Near(speeds[limb], rig.Bodies[limb].LinearVelocity, 1e-3f);
            }
            Fall(60);
            for (var limb = 0; limb < at.Length; limb++) Near(end[limb], rig.Bodies[limb].Position, 0.6f);
        }

        void Fall(int steps)
        {
            for (var step = 0; step < steps; step++) world.Advance(Frame);
        }
    }

    [PhysXFact]
    public void It_keeps_within_its_seconds_and_its_memory()
    {
        Floor();
        for (var index = 0; index < 20; index++) Box($"Box {index}", new(index % 5 * 1.3f, 2 + index, 0)).Transform.Rotation = Quaternion.CreateFromYawPitchRoll(index, 1, 0);
        using var brief = App.CreateRecorder(new() { Seconds = 2 });
        using var small = App.CreateRecorder(new() { Budget = 64 * 1024 });
        using var sparse = App.CreateRecorder(new() { StepInterval = 3 });
        foreach (var recorder in new[] { brief, small, sparse }) recorder.Start();
        Run(600);
        Assert.InRange(brief.Duration, 2, 3.1);
        Assert.Equal(9.98, brief.End, 0.05);
        Assert.InRange(small.Bytes, 20_000, 64 * 1024 + 20_000);
        Assert.Equal(200, sparse.Frames);
        sparse.Seek(1.025);
        Assert.Equal(1.025, sparse.Cursor, 3);
        sparse.Cancel();
        Assert.Throws<ArgumentOutOfRangeException>(() => App.CreateRecorder(new() { Seconds = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => App.CreateRecorder(new() { Budget = 5 }));
    }

    // ---- Replays ----------------------------------------------------------------------------------------------

    /// <summary>A node a script moves 2 m a second along X for a second.</summary>
    private (Node Node, Recording Recording) Walk()
    {
        var node = Add("Runner", default);
        var hand = Add("Hand", Vector3.UnitY, parent: node);
        App.Recorder.Start(node);
        for (var frame = 0; frame <= 60; frame++)
        {
            node.Transform.Position = new(frame / 30f, 0, 0);
            hand.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, frame / 60f);
            Run(1);
        }
        return (node, App.Recorder.Capture());
    }

    [Fact]
    public void A_ghost_repeats_the_path_beside_the_node()
    {
        var (node, recording) = Walk();
        Assert.Equal(["Runner", "Hand"], recording.Nodes);
        Assert.Equal(1, recording.Duration, 3);
        node.Transform.Position = new(0, 0, 9);
        var replay = App.Replay(recording, new() { Speed = 2 });
        var ghost = Assert.Single(replay.Nodes);
        Assert.NotSame(node, ghost);
        List<string> events = [];
        replay.Started += () => events.Add("start");
        replay.Ended += () => events.Add("end");
        Run(16);
        Assert.Equal(0.5, replay.Cursor, 2);
        Near(new(1, 0, 0), ghost.Transform.Position, 1e-3f);
        Near(new(0, 0, 9), node.Transform.Position);
        Assert.Equal(0.5f, 2 * MathF.Asin(ghost.Children[0].Transform.Rotation.Z), 0.02f);
        Run(20);
        Assert.Equal(["start", "end"], events);
        Assert.False(replay.Playing);
        Assert.Null(ghost.Parent);

        var loop = App.Replay(recording, new() { Loop = true, Speed = -1 });
        Run(91);
        Assert.True(loop.Playing);
        Assert.Equal(0.5, loop.Cursor, 2);
        loop.Stop();
        Assert.Null(loop.Nodes[0].Parent);
        // A ghost is no part of what is recorded next.
        Assert.Equal(1, recording.PoseAt(0, 0.5)!.Value.Position.X, 3);
    }

    [PhysXFact]
    public void A_whole_scene_replay_brings_the_present_back()
    {
        var ball = Box("Ball", new(0, 60, 0));
        App.Recorder.Start();
        Run(90);
        var recording = App.Recorder.Capture(0.5, 1);
        var (height, speed) = (ball.Transform.Position.Y, App.GetBody(ball)!.LinearVelocity);
        var replay = App.Replay(recording, new() { Mode = ReplayMode.WholeScene, Speed = 0.5f });
        Assert.True(App.Time.IsHeld);
        Run(10);
        Assert.True(ball.Transform.Position.Y > height + 3);
        Assert.Equal(1.483, App.Recorder.End, 2);
        Run(60);
        Assert.False(replay.Playing);
        Assert.False(App.Time.IsHeld);
        Assert.True(App.GetBody(ball)!.LinearVelocity.Y < speed.Y);
        Assert.True(ball.Transform.Position.Y < height + 0.5f);
    }

    [Fact]
    public void Edits_of_other_nodes_cost_no_memory_and_leave_the_movement_smooth()
    {
        long Record(bool edits)
        {
            var node = Add("Mover", default);
            App.Recorder.Start(node);
            for (var frame = 0; frame < 30; frame++)
            {
                node.Transform.Position = new(frame, 0, 0);
                if (edits) App.Destroy(Add("Spark", default));
                Run(1);
            }
            return App.Recorder.Bytes;
        }

        var quiet = Record(edits: false);
        Assert.InRange(Record(edits: true), quiet - 8, quiet + 8);
        var recording = App.Recorder.Capture();
        Near(recording.PoseAt(0, 10 * Frame)!.Value.Position + new Vector3(0.5f, 0, 0), recording.PoseAt(0, 10.5 * Frame)!.Value.Position, 1e-3f);
    }

    [PhysXFact]
    public void A_replay_in_place_moves_the_body_and_lets_it_go()
    {
        var ball = Box("Ball", new(0, 60, 0));
        App.Recorder.Start(ball);
        Run(60);
        var recording = App.Recorder.Capture();
        App.Recorder.Stop();
        var bystander = Box("Bystander", new(20, 60, 0));
        var replay = App.Replay(recording, new() { Mode = ReplayMode.InPlace });
        Run(31);
        Assert.Equal(recording.PoseAt(0, 0.5)!.Value.Position.Y, ball.Transform.Position.Y, 0.05);
        Assert.True(App.GetBody(ball)!.IsKinematic);
        Assert.True(bystander.Transform.Position.Y < 59.5f);
        replay.Stop();
        var height = ball.Transform.Position.Y;
        Run(30);
        Assert.True(ball.Transform.Position.Y < height - 0.5f);
    }

    [PhysXFact]
    public void A_replay_in_place_leaves_a_kinematic_body_as_it_was()
    {
        var lift = Add("Lift", default, new() { Body = new() { Motion = BodyMotion.Kinematic, BoxSize = Vector3.One } });
        App.Recorder.Start(lift);
        for (var frame = 0; frame < 30; frame++)
        {
            lift.Transform.Position = new(0, frame * 0.1f, 0);
            Run(1);
        }
        var recording = App.Recorder.Capture();
        // A node that appears makes the engine look everything up again, in the middle of the replay.
        App.Replay(recording, new() { Mode = ReplayMode.InPlace });
        Run(5);
        Add("Spark", default);
        Run(60);
        Assert.True(App.GetBody(lift)!.IsKinematic);
        lift.Transform.Position = new(0, 9, 0);
        Run(2);
        Near(new(0, 9, 0), App.GetBody(lift)!.Position);
    }

    [PhysXFact]
    public void A_replay_that_cannot_begin_leaves_the_game_running_and_no_ghosts()
    {
        var box = Box("Box", new(0, 50, 0));
        App.Recorder.Start(box);
        Run(20);
        var recording = App.Recorder.Capture();
        Assert.ThrowsAny<ArgumentException>(() => App.Replay(recording, new() { Parent = new Node("Nowhere") }));
        Assert.DoesNotContain(_scene.Root.Children, static node => node.Name.Contains("ghost"));
        Assert.False(App.Time.IsHeld);

        // Another vehicle than the one that drove has other wheels and gears, so the replay moves it without them.
        var car = Add("Car", new(5, 1, 0), Car(VehicleBackend.PhysX));
        App.Recorder.Start(car);
        Run(20);
        var drive = App.Recorder.Capture();
        var other = Add("Other", new(5, 1, 9), Car(VehicleBackend.Raycast));
        foreach (var mode in new[] { ReplayMode.WholeScene, ReplayMode.InPlace })
        {
            var replay = App.Replay(drive, new() { Mode = mode, Source = other });
            Run(5);
            Near(drive.PoseAt(0, replay.Cursor)!.Value.Position, other.Transform.Position, 0.05f);
            replay.Stop();
            Assert.False(App.Time.IsHeld);
        }

        static NodeComponents Car(VehicleBackend backend) =>
            new() { Vehicle = new() { Backend = backend, ProceduralBody = false, EngineSound = false, PlayerControlled = false, FollowCamera = false } };
    }

    [PhysXFact]
    public void Two_that_hold_the_game_give_way_to_each_other()
    {
        var ball = Box("Ball", new(0, 60, 0));
        App.Recorder.Start();
        Run(90);
        var recording = App.Recorder.Capture(0, 0.5);
        var present = ball.Transform.Position;
        var speed = App.GetBody(ball)!.LinearVelocity;

        var first = App.Replay(recording, new() { Mode = ReplayMode.WholeScene });
        Run(5);
        var second = App.Replay(recording, new() { Mode = ReplayMode.WholeScene, Speed = 0.5f });
        Assert.False(first.Playing);
        App.Recorder.Seek(0.2);
        Assert.False(second.Playing);
        var third = App.Replay(recording, new() { Mode = ReplayMode.WholeScene });
        Assert.Equal(RecorderState.Recording, App.Recorder.State);
        third.Stop();
        Assert.False(App.Time.IsHeld);
        Near(present, ball.Transform.Position, 0.5f);
        Near(speed, App.GetBody(ball)!.LinearVelocity, 1e-3f);
    }

    [Fact]
    public void A_replay_file_plays_in_another_run_and_on_another_node()
    {
        var (node, recording) = Walk();
        Assert.Equal("Replays/walk.replay", App.SaveReplay(recording, "Replays/walk.replay"));
        var loaded = App.LoadReplay("Replays/walk.replay");
        Assert.Equal((recording.Frames, recording.Duration), (loaded.Frames, loaded.Duration));
        Assert.Equal(recording.PoseAt(1, 0.4), loaded.PoseAt(1, 0.4));
        var other = Add("Other", new(0, 0, 5));
        var replay = App.Replay(loaded, new() { Mode = ReplayMode.InPlace, Source = other, StayAtEnd = true });
        Run(70);
        Assert.True(replay.Playing);
        Near(new(2, 0, 0), other.Transform.Position, 1e-3f);
        App.Destroy(node);
        Assert.Throws<ArgumentException>(() => App.Replay(loaded));

        var bytes = File.ReadAllBytes(Path.Combine(_folder, "Replays", "walk.replay"));
        Assert.Throws<InvalidDataException>(() => Recording.Load(new MemoryStream(bytes[..(bytes.Length / 2)])));
        Assert.Throws<InvalidDataException>(() => Recording.Load(new MemoryStream([1, 2, 3, 4, 5, 6, 7, 8, 9])));
        Assert.Throws<ArgumentException>(() => App.SaveReplay(recording, "../out.replay"));
        Assert.Throws<ArgumentException>(() => App.SaveReplay(recording, "walk.glb"));
    }

    // ---- Clips ------------------------------------------------------------------------------------------------

    [Fact]
    public void A_clip_holds_the_movement_with_few_keys()
    {
        var parent = Add("Parent", new(0, 3, 0));
        var (node, recording) = Walk();
        parent.Add(node);
        Assert.Equal("Clips/walk.glb", App.SaveClip(recording, "Clips/walk.glb"));
        var model = GltfImporter.Import(Path.Combine(_folder, "Clips", "walk.glb"));
        var clip = Assert.Single(model.Animations);
        Assert.Equal("walk", clip.Name);
        Assert.Equal(1, clip.Duration, 3);
        var runner = model.Nodes.Select((item, index) => (item, index)).Single(entry => entry.item.Name == "Runner").index;
        var path = clip.Channels.OfType<VectorChannel>().Single(channel => channel.TargetNode == runner);
        Near(new(1, 3, 0), path.Sample(0.5f), 2e-3f);
        Assert.InRange(path.Times.Length, 2, 4);

        var sequence = recording.ToSequence();
        Assert.Equal([node.Id, node.Children[0].Id], sequence.Tracks.Select(static track => track.Target));
        sequence.Seek(_scene, 0.25f);
        Near(new(0.5f, 0, 0), node.Transform.Position, 2e-3f);
        Assert.InRange(sequence.Tracks[0].Keys.Length, 2, 4);
    }

    [Fact]
    public void The_whole_of_a_ghosts_run_is_left_out_of_the_recording_and_errors_name_the_problem()
    {
        var (node, recording) = Walk();
        App.Recorder.Start();
        App.Replay(recording, new() { Loop = true });
        Run(5);
        Assert.DoesNotContain(App.Recorder.Capture().Nodes, static name => name.Contains("ghost"));
        Assert.Throws<ArgumentException>(() => App.Recorder.Start(new Node("Stranger")));
        Assert.Throws<ArgumentException>(() => App.Recorder.Capture(0, 0));
        Assert.Throws<ArgumentException>(() => App.Recorder.Capture(null, null, Add("New", default)));
        App.Recorder.Clear();
        App.Recorder.Rewind();
        Assert.False(App.Time.IsHeld);
        Assert.Throws<InvalidOperationException>(() => App.Recorder.Capture());
        Assert.NotNull(node.Parent);
    }

    // ---- The editor -------------------------------------------------------------------------------------------

    [Fact]
    public void The_editor_looks_back_while_paused_and_goes_on_from_there()
    {
        var node = Add("Runner", Vector3.Zero);
        var clock = new PlayClock(null);
        var recorder = new PlayRecorder();
        recorder.Toggle();
        recorder.Update(App, clock, Frame);
        Walk(60);
        Assert.Equal(59 * Frame, recorder.End, 4);
        clock.TogglePause();
        recorder.Seek(20 * Frame);
        Near(new(20, 0, 0), node.Transform.Position, 1e-3f);
        recorder.MarkFrom();
        recorder.Speed = 1;
        for (var frame = 0; frame < 10; frame++) recorder.Update(App, clock, Frame);
        Near(new(30, 0, 0), node.Transform.Position, 1e-3f);
        recorder.MarkTo();
        Assert.Equal("Clips/run.replay", recorder.Save("Clips/run.replay", [node.Id]));
        Assert.Equal(10 * Frame, App.LoadReplay("Clips/run.replay").Duration, 4);
        Assert.Equal("Clips/run.glb", recorder.Save("Clips/run.glb", []));
        Assert.Throws<ArgumentException>(() => recorder.Save("Clips/run.txt", []));
        Assert.Throws<ArgumentException>(() => recorder.Save("Clips/run.glb", [Guid.NewGuid()]));

        recorder.Return();
        Near(new(59, 0, 0), node.Transform.Position, 1e-3f);
        recorder.Seek(20 * Frame);
        clock.Step();
        recorder.Update(App, clock, Frame);
        Assert.False(recorder.ShowsPast);
        Assert.Equal(20 * Frame, recorder.End, 4);
        Near(new(20, 0, 0), node.Transform.Position, 1e-3f);

        recorder.Toggle();
        Assert.True(recorder.HasFrames);
        recorder.Update(null, null, Frame);
        Assert.False(recorder.HasFrames);

        void Walk(int frames)
        {
            for (var frame = 0; frame < frames; frame++)
            {
                node.Transform.Position = new(frame, 0, 0);
                Run(1);
                recorder.Update(App, clock, Frame);
            }
        }
    }
}
