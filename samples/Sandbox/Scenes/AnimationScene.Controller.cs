using System.Numerics;
using System.Text;
using Vultured;
using Vultured.Animation;
using Vultured.Physics;
using Silk.NET.Input;

internal sealed partial class AnimationScene
{
    // On the other side of the parade ground from the faces.
    private static readonly Vector3 Running = new(-70, 0, 80);
    private static readonly string[] Plates = ["Idle", "Walk", "Run", "Air"];
    private readonly List<Material> _plates = [];
    private RunnerScript _runner = null!;

    /// <summary>
    /// A mannequin on a circle whose clips are chosen by a state machine: the script sets how fast it goes, whether it stands on
    /// the ground and that it should jump, and the transitions of the controller do the rest. A plate lights up for the state
    /// the machine is in.
    /// </summary>
    private (string Key, ImportedModel Model, Stream Controller) AddControllerStation()
    {
        var data = RunnerClips.Create(RagdollHumanoid.Create(new(0.95f, 0.78f, 0.42f, 1)));
        var floor = Add("Running ground", Shared.Cube, NoInk(Paint(new(0.2f, 0.25f, 0.28f, 1))), Running + new Vector3(0, -0.1f, -1), new(22, 0.2f, 16));
        floor.MeshRenderer!.Material!.Roughness = 0.9f;
        for (var index = 0; index < Plates.Length; index++)
        {
            var plate = NoInk(Paint(new(0.1f, 0.14f, 0.2f, 1)));
            _plates.Add(plate);
            Add($"{Plates[index]} plate", Shared.Cube, plate, Running + new Vector3((index - 1.5f) * 2.2f, 0.06f, -4.6f), new(1.9f, 0.12f, 1.1f));
        }

        var runner = Scene.Root.Add(ModelHierarchy.CreateHierarchy(data, "runner"));
        runner.Name = "Runner";
        runner.Transform.Scale = new(StrollerScript.Size);
        runner.Components = new()
        {
            Animator = new AnimatorSettings { Asset = "runner", Controller = "Runner.animator", RootMotion = RootMotionMode.Node },
        };
        DressMannequin(runner, Own(Model.Create(Device, Renderer, data)));
        return ("runner", data, new MemoryStream(Encoding.UTF8.GetBytes(RunnerClips.Controller.ToJson())));
    }

    private void AddRunnerScript() => _runner = _runtime!.App.AddBehaviour<RunnerScript>(Scene.Root.Find("Runner")!, script => script.Circle = Running);

    private void DrawRunnerLabels()
    {
        for (var index = 0; index < Plates.Length; index++)
        {
            _plates[index].EmissiveColor = _runner.Machine.IsIn(Plates[index]) ? new Vector3(0.25f, 1.1f, 0.45f) : default;
            DrawWorldLabel(Plates[index], Running + new Vector3((index - 1.5f) * 2.2f, 0.55f, -4.6f));
        }
        DrawWorldLabel(_runner.Shown, Running + new Vector3(0, 4.6f, -1.6f));
        DrawHint("N  Pace    M  Jump    C  Closer");
    }
}

/// <summary>
/// Drives a character through an animator controller: N changes the speed it wants, M jumps. The script knows nothing about
/// clips. It sets the parameters, moves the character through the air, and cheers when the machine leaves the air.
/// </summary>
internal sealed class RunnerScript : KeyScript
{
    private static readonly float[] Paces = [0, StrollerClips.WalkSpeed, StrollerClips.RunSpeed];
    private Animator _animator = null!;
    private int _pace;
    private float _climb;

    public Vector3 Circle;
    /// <summary>Radius of the run in metres.</summary>
    public float Radius = 2.4f;
    [Range(1, 12)] public float JumpSpeed = 6;
    [Range(1, 30)] public float Gravity = 13;

    public AnimatorStateMachine Machine => _animator.StateMachine!;
    public string Shown => Machine.Transition is { } transition ? $"{transition.From} to {transition.To}: {transition.Progress:P0}" : Machine.State;

    public override void Start()
    {
        _animator = App.GetAnimator(Node)!;
        Node.Transform.Position = Circle + new Vector3(0, 0, Radius);
        Node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
    }

    public override void Update(Time time)
    {
        if (Pressed(Key.N)) _pace = (_pace + 1) % Paces.Length;
        if (Pressed(Key.M)) _animator.SetTrigger("jump");
        // The parameter settles, as a character that speeds up does.
        _animator.SetFloat("speed", float.Lerp(_animator.GetFloat("speed"), Paces[_pace], 1 - MathF.Exp(-time.Delta * 5)));

        if (Machine.IsIn("Air"))
        {
            // No clip of the air travels, so the script carries the speed of the run.
            var forward = Vector3.Transform(Vector3.UnitZ, Node.Transform.Rotation) * _animator.GetFloat("speed") * StrollerScript.Size;
            Node.Transform.Position += (forward + new Vector3(0, _climb, 0)) * time.Delta;
            _climb -= Gravity * time.Delta;
        }
        var height = Node.Transform.Position.Y - Circle.Y;
        if (height <= 0) Node.Transform.Position = Node.Transform.Position with { Y = Circle.Y };
        _animator.SetFloat("climb", _climb);
        _animator.SetBool("grounded", height <= 0 && _climb <= 0);
        StrollerScript.Steer(Node, Circle, Radius);
    }

    public override void OnAnimationState(AnimatorStateChange change)
    {
        if (change.Layer != "Base") return;
        if (change.Enters("Air"))
        {
            _climb = JumpSpeed;
            _animator.SetBool("grounded", false);
        }
        if (change.Exits("Air")) _animator.SetTrigger("cheer");
        if (change.From.Length > 0) Log.Info($"Animation demo: runner {change.From} to {change.To}, {Machine.History[^1].Reason}");
    }
}

/// <summary>The walking mannequin's clips with a jump, and the controller that plays them.</summary>
internal static class RunnerClips
{
    public static ImportedModel Create(ImportedModel model)
    {
        model = StrollerClips.Create(model);
        var bones = model.Nodes.Select((node, index) => (node.Name, index)).ToDictionary(entry => entry.Name, entry => entry.index);
        return model with
        {
            Animations =
            [
                .. model.Animations,
                // Angles of the thighs, knees, arms and trunk at the start and at the end.
                Pose("Rise", 0.35f, loop: false, new(-0.7f, 1.3f, 0.7f, 0.35f), new(-0.35f, 0.75f, -2.3f, 0)),
                Pose("Fall", 0.8f, loop: true, new(-0.35f, 0.75f, -2.3f, 0), new(-0.15f, 0.35f, -1.9f, 0.05f), back: true),
                Pose("Land", 0.4f, loop: false, new(-0.85f, 1.5f, -0.5f, 0.45f), default),
            ],
        };

        AnimationClip Pose(string name, float seconds, bool loop, Vector4 from, Vector4 to, bool back = false)
        {
            float[] times = back ? [0, seconds / 2, seconds] : [0, seconds];
            Vector4[] poses = back ? [from, to, from] : [from, to];
            return new(name,
            [
                .. new[] { "L", "R" }.SelectMany(side => new[]
                {
                    // One leg trails, so that the jump is not a hop on both feet.
                    Turn($"UpperLeg.{side}", poses.Select(pose => pose.X * (side == "L" ? 1.5f : 0.5f))),
                    Turn($"LowerLeg.{side}", poses.Select(pose => pose.Y)), Turn($"UpperArm.{side}", poses.Select(pose => pose.Z * 0.6f)), Turn($"LowerArm.{side}", poses.Select(_ => -0.5f)),
                }),
                Turn("Spine", poses.Select(pose => pose.W)),
            ]) { Loop = loop };

            RotationChannel Turn(string bone, IEnumerable<float> angles) => new(bones[bone], AnimationInterpolation.Linear, times,
                [.. angles.Select(angle => Quaternion.CreateFromAxisAngle(Vector3.UnitX, angle))]);
        }
    }

    /// <summary>What the Animator window of the editor writes to a file, here made in code.</summary>
    public static AnimatorController Controller { get; } = new()
    {
        Parameters =
        [
            new() { Name = "speed" }, new() { Name = "climb" }, new() { Name = "grounded", Kind = AnimatorParameterKind.Bool, Value = 1 },
            new() { Name = "jump", Kind = AnimatorParameterKind.Trigger }, new() { Name = "cheer", Kind = AnimatorParameterKind.Trigger },
        ],
        Base = new()
        {
            States =
            [
                new() { Name = "Idle", Clip = "Idle" }, new() { Name = "Walk", Clip = "Stroll", Position = new(220, 0) }, new() { Name = "Run", Clip = "Run", Position = new(440, 0) },
                new()
                {
                    Name = "Air", Position = new(220, 140),
                    Machine = new()
                    {
                        States = [new() { Name = "Rise", Clip = "Rise" }, new() { Name = "Fall", Clip = "Fall", Position = new(220, 0) }, new() { Name = "Land", Clip = "Land", Position = new(440, 0) }],
                        Transitions = [Go("Rise", "Fall", 0.25f, If("climb", AnimatorComparison.Less, 0)), Go(null, "Land", 0.05f, If("grounded"))],
                    },
                },
            ],
            Transitions =
            [
                Go("Idle", "Walk", 0.25f, If("speed", AnimatorComparison.Greater, 0.3f)), Go("Walk", "Idle", 0.3f, If("speed", AnimatorComparison.Less, 0.2f)),
                Go("Walk", "Run", 0.3f, If("speed", AnimatorComparison.Greater, 2)) with { Sync = true }, Go("Run", "Walk", 0.3f, If("speed", AnimatorComparison.Less, 1.8f)) with { Sync = true },
                Go(null, "Air", 0.1f, If("jump"), If("grounded")),
                Go("Air/Land", "Run", 0.2f, If("speed", AnimatorComparison.Greater, 2)) with { ExitTime = 0.4f },
                Go("Air/Land", "Idle", 0.25f) with { ExitTime = 0.7f },
            ],
        },
        Layers =
        [
            new()
            {
                Name = "Arms", Mask = ["UpperArm.R"],
                Machine = new()
                {
                    States = [new() { Name = "Empty" }, new() { Name = "Cheer", Clip = "Wave", Position = new(220, 0) }],
                    Transitions = [Go("Empty", "Cheer", 0.15f, If("cheer")), Go("Cheer", "Empty", 0.3f) with { ExitTime = 2 }],
                },
            },
        ],
    };

    // A jump cannot wait for the end of a blend, so what leaves the new state may cut in.
    private static AnimatorTransitionSettings Go(string? from, string to, float duration, params AnimatorCondition[] conditions) => new() { From = from, To = to, Duration = duration, Conditions = conditions, Interruption = AnimatorInterruption.Destination };

    private static AnimatorCondition If(string parameter, AnimatorComparison comparison = AnimatorComparison.On, float value = 0) => new() { Parameter = parameter, Is = comparison, Value = value };
}
