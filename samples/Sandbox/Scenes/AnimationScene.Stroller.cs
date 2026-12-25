using System.Numerics;
using Vultured;
using Vultured.Physics;
using Silk.NET.Input;

internal sealed partial class AnimationScene
{
    private static readonly Vector3 Walking = new(7.6f, 0.02f, 4.4f);
    private SceneRuntime? _runtime;
    private StrollerScript _stroller = null!;

    /// <summary>
    /// A mannequin on a circle. The blend space mixes idle, walk and run by the "speed" parameter, root motion carries it
    /// forward, an upper-body layer waves, an additive one breathes, and the footstep events leave prints.
    /// </summary>
    private void AddWalkingStation()
    {
        var data = StrollerClips.Create(RagdollHumanoid.Create(new(0.92f, 0.9f, 0.86f, 1)));
        var climber = AddClimbingStation();
        var hero = AddSpringStation();
        var recruit = AddParade();
        var face = AddFaceStation();
        var runner = AddControllerStation();
        var troupe = AddHumanoidStation(data);
        var model = Own(Model.Create(Device, Renderer, data));
        var walker = Scene.Root.Add(ModelHierarchy.CreateHierarchy(data, "stroller"));
        walker.Name = "Stroller";
        // Root motion is in the node's space, so a larger mannequin takes longer strides.
        walker.Transform.Scale = new(StrollerScript.Size);
        walker.Components = new()
        {
            Animator = new AnimatorSettings
            {
                Asset = "stroller",
                BlendSpace = "Locomotion",
                BlendSpaces =
                [
                    new()
                    {
                        Name = "Locomotion",
                        ParameterX = "speed",
                        Points = [new() { Clip = "Idle" }, new() { Clip = "Stroll", X = StrollerClips.WalkSpeed }, new() { Clip = "Run", X = StrollerClips.RunSpeed }],
                    },
                ],
                Layers =
                [
                    new() { Name = "Breath", Motion = "Breath", Additive = true },
                    new() { Name = "Upper body", Mask = ["Spine"] },
                ],
                RootMotion = RootMotionMode.Node,
            },
        };
        DressMannequin(walker, model);

        var track = Scene.Root.Add(new Node("Stroller circle"));
        track.Transform.Position = Walking;
        _runtime = new SceneRuntime(App, Scene, assets: new SceneRuntimeResources
        {
            ReadModel = key => key == "stroller" ? data : key == "climber" ? climber : key == "hero" ? hero : key == "recruit" ? recruit : key == "face" ? face : key == runner.Key ? runner.Model
                : troupe.FirstOrDefault(person => person.Key == key).Model ?? throw new FileNotFoundException(key),
            OpenAsset = key => key == "Runner.animator" ? runner.Controller : throw new FileNotFoundException(key),
        });
        AddClimberScript();
        AddHeroScript();
        AddParadeScripts();
        AddFaceScript();
        AddRunnerScript();
        AddTroupeScript();
        _stroller = _runtime.App.AddBehaviour<StrollerScript>(walker, script =>
        {
            script.Circle = track;
            script.Print = Shared.Cube;
            script.LeftPaint = NoInk(Paint(new(0.08f, 0.42f, 0.95f, 1)));
            script.RightPaint = NoInk(Paint(new(0.98f, 0.38f, 0.08f, 1)));
        });

    }

    /// <summary>Hull outlines would cover something this small.</summary>
    private static Material NoInk(Material material)
    {
        material.OutlineWidth = 0;
        return material;
    }

    internal static void DressMannequin(Node node, Model model)
    {
        if (node.Components?.MeshRenderer?.Mesh is { } key && model.FindPart(key[(key.IndexOf('#') + 1)..])?.MeshRenderer is { } part)
            (node.MeshRenderer!.Mesh, node.MeshRenderer.Material) = (part.Mesh, NoInk(part.Material!));
        foreach (var child in node.Children) DressMannequin(child, model);
    }

    private void DrawWalkingLabels()
    {
        DrawWorldLabel($"Blend by speed: {_stroller.Speed:0.0} m/s", Walking + new Vector3(0, 4.3f, -1.6f));
        DrawWorldLabel($"{_stroller.Steps} steps", Walking + new Vector3(0, 0.1f, 0));
    }

    protected override void OnUnload()
    {
        _runtime?.Dispose();
        _runtime = null;
    }
}

/// <summary>
/// Drives the walking mannequin: T changes the speed the blend space reads, G waves with the upper body only, P pauses.
/// The clips move the node by root motion and the script only steers it around <see cref="Circle"/>. Each footstep event
/// leaves a print under the foot that landed.
/// </summary>
internal sealed class StrollerScript : KeyScript
{
    public const float Size = 1.7f;
    private const int MaxPrints = 24;
    private static readonly (string Name, float Speed)[] Paces =
        [("walk", StrollerClips.WalkSpeed), ("run", StrollerClips.RunSpeed), ("idle", 0), ("slow walk", StrollerClips.WalkSpeed / 2)];

    private readonly Queue<Node> _prints = [];
    private Animator _animator = null!;
    private AnimatorLayer _upperBody = null!;
    private Node _leftFoot = null!;
    private Node _rightFoot = null!;
    private int _pace;

    /// <summary>Radius of the walk in metres.</summary>
    public float Radius = 1.8f;
    /// <summary>Seconds the speed takes to settle after a change.</summary>
    [Range(0.05f, 2)] public float Response = 0.3f;

    public Node Circle = null!;
    public Mesh Print = null!;
    public Material LeftPaint = null!;
    public Material RightPaint = null!;

    public float Speed => _animator.GetFloat("speed");
    public int Steps { get; private set; }

    public override void Start()
    {
        _animator = App.GetAnimator(Node)!;
        _upperBody = _animator.FindLayer("Upper body")!;
        _leftFoot = Node.Find("LowerLeg.L")!;
        _rightFoot = Node.Find("LowerLeg.R")!;
        _animator.SetFloat("speed", Paces[_pace].Speed);
        Node.Transform.Position = Circle.Transform.Position + new Vector3(Radius, 0, 0);
        Node.Transform.Rotation = Quaternion.Identity;
    }

    public override void Update(Time time)
    {
        if (Pressed(Key.P)) _animator.Playing = !_animator.Playing;
        if (Pressed(Key.T))
        {
            _pace = (_pace + 1) % Paces.Length;
            Log.Info($"Animation demo: Behaviour set the pace to {Paces[_pace].Name} after {Steps} steps");
        }
        if (Pressed(Key.G))
        {
            if (_upperBody.ClipIndex < 0) _upperBody.Play("Wave", fade: 0.25f);
            else _upperBody.Stop(fade: 0.25f);
            Log.Info($"Animation demo: upper body {(_upperBody.ClipIndex < 0 ? "follows the walk" : "waves")}");
        }
        _animator.SetFloat("speed", float.Lerp(Speed, Paces[_pace].Speed, 1 - MathF.Exp(-time.Delta / Response)));
        Steer(Node, Circle.Transform.Position, Radius);
    }

    /// <summary>Faces along the circle, turning back towards it: the distance covered is the clips' own.</summary>
    public static void Steer(Node walker, Vector3 center, float radius)
    {
        var offset = walker.Transform.Position - center;
        var around = MathF.Atan2(-offset.Z, offset.X);
        var correction = Math.Clamp((new Vector2(offset.X, offset.Z).Length() - radius) * 0.8f, -0.5f, 0.5f);
        walker.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, around + MathF.PI + correction);
    }

    public override void OnAnimationEvent(AnimationEvent marker)
    {
        if (marker.Name is not ("left foot" or "right foot") || Speed < 0.2f) return;
        Steps++;
        var left = marker.Name == "left foot";
        var foot = Vector3.Transform(new(0, -0.46f, 0.05f), (left ? _leftFoot : _rightFoot).WorldMatrix);
        var print = _prints.Count < MaxPrints ? Scene.Root.Add(new Node("Footprint", Print, LeftPaint)) : _prints.Dequeue();
        _prints.Enqueue(print);
        print.MeshRenderer!.Material = left ? LeftPaint : RightPaint;
        print.Transform.Position = foot with { Y = Circle.Transform.Position.Y };
        print.Transform.Rotation = Node.Transform.Rotation;
        print.Transform.Scale = new Vector3(0.15f, 0.01f, 0.30f) * Size;
    }

    public override void Stop()
    {
        foreach (var print in _prints) print.Parent?.Remove(print);
        _prints.Clear();
    }
}

/// <summary>The physics mannequin with clips that travel: the pelvis moves at the pace of the planted foot, so no foot slides.</summary>
internal static class StrollerClips
{
    public const float WalkSpeed = 1.3f;
    public const float RunSpeed = 3.2f;
    private const float Leg = 0.97f;

    public static ImportedModel Create(ImportedModel model)
    {
        var bones = model.Nodes.Select((node, index) => (node.Name, index)).ToDictionary(entry => entry.Name, entry => entry.index);
        var rest = model.Nodes[bones["Pelvis"]].Translation;
        return model with
        {
            Animations =
            [
                model.Animations.First(clip => clip.Name == "Idle"),
                Gait("Stroll", WalkSpeed, reach: 0.40f, lift: 0.75f, arms: 0.45f, elbow: 0.25f, lean: 0.03f),
                Gait("Run", RunSpeed, reach: 0.66f, lift: 1.5f, arms: 0.85f, elbow: 1.4f, lean: 0.2f),
                Clip("Wave", 0.8f, times =>
                [
                    Turn("UpperArm.R", times, Vector3.UnitZ, _ => 2.35f),
                    Turn("LowerArm.R", times, Vector3.UnitZ, phase => 0.35f + 0.45f * MathF.Sin(phase * MathF.Tau)),
                    Turn("Head", times, Vector3.UnitY, _ => 0.35f),
                ]),
                Clip("Breath", 3, times =>
                [
                    Turn("Chest", times, Vector3.UnitX, phase => -0.05f * (1 - MathF.Cos(phase * MathF.Tau))),
                    Turn("Head", times, Vector3.UnitX, phase => 0.05f * (1 - MathF.Cos(phase * MathF.Tau))),
                ]),
            ],
        };

        AnimationClip Gait(string name, float speed, float reach, float lift, float arms, float elbow, float lean)
        {
            var seconds = 4 * Leg * MathF.Sin(reach) / speed;
            var clip = Clip(name, seconds, times =>
            [
                new VectorChannel(bones["Pelvis"], AnimationPath.Translation, AnimationInterpolation.Linear, times,
                    [.. times.Select(time => rest + new Vector3(0, Leg * (MathF.Cos(Thigh(time / seconds * 2 % 1 / 2, reach)) - 1), speed * time))]),
                Turn("Spine", times, Vector3.UnitX, _ => lean),
                Turn("Chest", times, Vector3.UnitY, phase => -0.12f * MathF.Cos(phase * MathF.Tau)),
                .. Limbs("L", 0), .. Limbs("R", 0.5f),
            ]);
            // Each foot lands a moment after the start of its half of the pass.
            return new(clip.Name, clip.Channels) { Events = [new("left foot", 0.03f * seconds), new("right foot", 0.53f * seconds)] };

            AnimationChannel[] Limbs(string side, float offset)
            {
                var times = Times(seconds);
                return
                [
                    Turn($"UpperLeg.{side}", times, Vector3.UnitX, phase => Thigh((phase + offset) % 1, reach)),
                    Turn($"LowerLeg.{side}", times, Vector3.UnitX, phase => lift * MathF.Max(0, -MathF.Sin((phase + offset) * MathF.Tau))),
                    Turn($"UpperArm.{side}", times, Vector3.UnitX, phase => arms * MathF.Cos((phase + offset) * MathF.Tau)),
                    Turn($"LowerArm.{side}", times, Vector3.UnitX, _ => -elbow),
                ];
            }
        }

        // Forward is negative. The first half of the pass is the stance, where the foot goes back at an even speed.
        static float Thigh(float phase, float reach)
        {
            var back = phase < 0.5f ? phase * 2 : 1 - Smooth(phase * 2 - 1);
            return MathF.Asin(MathF.Sin(reach) * (2 * back - 1));
        }

        static float Smooth(float x) => x * x * (3 - 2 * x);

        static float[] Times(float seconds) => [.. Enumerable.Range(0, 33).Select(key => seconds * key / 32)];

        AnimationClip Clip(string name, float seconds, Func<float[], AnimationChannel[]> channels) => new(name, channels(Times(seconds)));

        RotationChannel Turn(string bone, float[] times, Vector3 axis, Func<float, float> angle) => new(bones[bone], AnimationInterpolation.Linear, times,
            [.. times.Select(time => Quaternion.CreateFromAxisAngle(axis, angle(time / times[^1])))]);
    }
}
