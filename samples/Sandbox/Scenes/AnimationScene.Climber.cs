using System.Numerics;
using Vultured;
using Vultured.Physics;
using Silk.NET.Input;

internal sealed partial class AnimationScene
{
    private static readonly Vector3 Climbing = new(-7.7f, 0, 4.4f);
    private Node _climber = null!;
    private Node _lantern = null!;
    private ClimberScript _climberScript = null!;

    /// <summary>
    /// A mannequin that walks a ring of blocks with a clip made for a flat floor. Authored constraints plant its feet on the
    /// blocks and turn its head to a lantern that flies ahead; the script adds one that points an arm at it.
    /// </summary>
    private ImportedModel AddClimbingStation()
    {
        var data = StrollerClips.Create(ClimberRig.Create(new(0.62f, 0.8f, 0.95f, 1)));
        var model = Own(Model.Create(Device, Renderer, data));

        var stone = NoInk(Paint(new(0.55f, 0.5f, 0.62f, 1), roughness: 0.8f));
        float[] heights = [0.12f, 0.26f, 0.4f, 0.26f, 0.12f, 0, 0.3f, 0, 0.2f, 0];
        for (var index = 0; index < heights.Length; index++)
        {
            if (heights[index] == 0) continue;
            var angle = index * MathF.Tau / heights.Length;
            var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, angle);
            var block = Add("Step", Shared.Cube, stone, Climbing + Vector3.Transform(new(ClimberScript.Radius, heights[index] / 2, 0), turn),
                new(1.3f, heights[index], 1.05f));
            block.Transform.Rotation = turn;
            block.Components = block.Components! with { Body = new BodySettings { Motion = BodyMotion.Static, Shape = BodyShape.Box } };
        }
        // The ramp leads down from the block before it.
        var ramp = Add("Ramp", Shared.Cube, stone, default, new(1.3f, 0.2f, 1.3f));
        var side = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 7 * MathF.Tau / heights.Length);
        ramp.Transform.Rotation = side * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.25f);
        ramp.Transform.Position = Climbing + Vector3.Transform(new(ClimberScript.Radius, 0.06f, 0), side);
        ramp.Components = ramp.Components! with { Body = new BodySettings { Motion = BodyMotion.Static, Shape = BodyShape.Box } };

        var glow = NoInk(Paint(new(1, 0.72f, 0.2f, 1)));
        glow.EmissiveColor = new(2.4f, 1.3f, 0.3f);
        _lantern = Add("Lantern", Shared.Sphere, glow, Climbing + new Vector3(0, 2.5f, 0), new(0.4f));

        _climber = Scene.Root.Add(ModelHierarchy.CreateHierarchy(data, "climber"));
        _climber.Name = "Climber";
        _climber.Transform.Scale = new(StrollerScript.Size);
        _climber.Components = new()
        {
            Animator = new AnimatorSettings
            {
                Asset = "climber",
                ClipIndex = data.Animations.ToList().FindIndex(clip => clip.Name == "Stroll"),
                RootMotion = RootMotionMode.Node,
                Constraints =
                [
                    new() { Name = "Feet", Kind = AnimatorConstraintKind.FootPlacement, Feet = ["Foot.L", "Foot.R"], StepHeight = 0.6f },
                    new() { Name = "Gaze", Kind = AnimatorConstraintKind.LookAt, Bone = "Head", Bones = 2, TargetNode = _lantern.Id.ToString() },
                ],
            },
        };
        DressMannequin(_climber, model);

        // What a hand holds is a child of its bone, and goes wherever the constraints take it.
        var staff = _climber.Find("Hand.L")!.Add(new Node("Staff", Shared.Cube, stone));
        staff.Transform.Position = new(0, -0.04f, 0.1f);
        staff.Transform.Scale = new(0.03f, 0.03f, 0.7f);
        return data;
    }

    private void AddClimberScript() => _climberScript = _runtime!.App.AddBehaviour<ClimberScript>(_climber, script =>
    {
        script.Center = Climbing;
        script.Lantern = _lantern;
    });

    private void DrawClimbingLabels()
    {
        DrawWorldLabel($"IK: {_climberScript.FeetOnGround} feet on the ground, hips {_climberScript.Hips * 100:+0;-0;0} cm", Climbing + new Vector3(0, 4.3f, -1.6f));
    }
}

/// <summary>
/// Example of constraints from a script. The scene authors the feet and the gaze; F fades the feet in and out by weight, and
/// K adds an arm that points at <see cref="Lantern"/>, or eases it out and removes it.
/// </summary>
internal sealed class ClimberScript : KeyScript
{
    public const float Radius = 1.8f;

    private Animator _animator = null!;
    private FootPlacement _feet = null!;
    private TwoBoneIk? _reach;
    private Node _hand = null!;
    private Node _shoulder = null!;
    private Node _head = null!;
    private float _elapsed;
    private float _feetWeight = 1;
    private float _reachWeight;
    private float _report;

    public Vector3 Center;
    public Node Lantern = null!;

    public int FeetOnGround => _feet.FeetOnGround;
    public float Hips => _feet.PelvisOffset;

    public override void Start()
    {
        _animator = App.GetAnimator(Node)!;
        _feet = _animator.FindConstraint<FootPlacement>("Feet")!;
        (_hand, _shoulder, _head) = (Node.Find("Hand.R")!, Node.Find("UpperArm.R")!, Node.Find("Head")!);
        Node.Transform.Position = Center + new Vector3(Radius, 0, 0);
        Node.Transform.Rotation = Quaternion.Identity;
    }

    public override void Update(Time time)
    {
        if (Pressed(Key.P)) _animator.Playing = !_animator.Playing;
        if (Pressed(Key.F))
        {
            _feetWeight = 1 - _feetWeight;
            Log.Info($"Animation demo: Behaviour turned foot placement {(_feetWeight > 0 ? "on" : "off")}");
        }
        if (Pressed(Key.K))
        {
            _reachWeight = 1 - _reachWeight;
            _reach ??= _animator.AddConstraint(new TwoBoneIk("Reach", "Hand.R") { Target = Lantern, Weight = 0 });
            _report = 1;
        }
        _feet.Weight = Towards(_feet.Weight, _feetWeight);
        if (_reach is not null)
        {
            _reach.Weight = Towards(_reach.Weight, _reachWeight);
            if (_reach.Weight == 0 && _reachWeight == 0)
            {
                _animator.RemoveConstraint(_reach);
                _reach = null;
                Log.Info($"Animation demo: Behaviour removed the reach, {_animator.Constraints.Count} constraints left");
            }
        }

        StrollerScript.Steer(Node, Center, Radius);
        if (!_animator.Playing) return;
        _elapsed += time.Delta;
        // The lantern keeps ahead of the walk and sways, so the head and the arm have something to follow.
        var offset = Node.Transform.Position - Center;
        var ahead = MathF.Atan2(-offset.Z, offset.X) + 1;
        var reach = Radius + 0.9f * MathF.Sin(_elapsed * 1.7f);
        Lantern.Transform.Position = Center + new Vector3(MathF.Cos(ahead) * reach, 2.7f + 0.7f * MathF.Sin(_elapsed * 1.1f), -MathF.Sin(ahead) * reach);

        float Towards(float weight, float goal) => weight + Math.Clamp(goal - weight, -time.Delta * 3, time.Delta * 3);
    }

    /// <summary>The constraints have been applied by now, so this reads the pose that is drawn.</summary>
    public override void LateUpdate(Time time)
    {
        if (_reach is null || _reachWeight == 0 || _report <= 0 || (_report -= time.Delta) > 0) return;
        var arm = Angle(_hand.WorldMatrix.Translation - _shoulder.WorldMatrix.Translation, Lantern.Transform.Position - _shoulder.WorldMatrix.Translation);
        var gaze = Angle(Vector3.TransformNormal(Vector3.UnitZ, _head.WorldMatrix), Lantern.Transform.Position - _head.WorldMatrix.Translation);
        Log.Info(string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"Animation demo: arm {arm:0} and gaze {gaze:0} degrees off the lantern, {FeetOnGround} feet on the ground"));

        static float Angle(Vector3 a, Vector3 b) =>
            MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(a), Vector3.Normalize(b)), -1, 1)) * 180 / MathF.PI;
    }
}

/// <summary>The physics mannequin with ankles and wrists: its boots and gloves get bones of their own.</summary>
internal static class ClimberRig
{
    private static readonly (string Name, string Parent, float Y)[] Ends =
        [("Hand.L", "LowerArm.L", 1.0f), ("Hand.R", "LowerArm.R", 1.0f), ("Foot.L", "LowerLeg.L", 0.115f), ("Foot.R", "LowerLeg.R", 0.115f)];

    public static ImportedModel Create(Vector4 color)
    {
        var model = RagdollHumanoid.Create(color);
        var nodes = model.Nodes.ToList();
        var skin = model.Skins[0];
        var joints = skin.Joints.ToList();
        var binds = skin.InverseBindMatrices.ToList();
        foreach (var (name, parentName, y) in Ends)
        {
            var parent = nodes.FindIndex(node => node.Name == parentName);
            var parentJoint = joints.IndexOf(parent);
            Matrix4x4.Invert(binds[parentJoint], out var world);
            var at = world.Translation with { Y = y };
            nodes[parent] = nodes[parent] with { Children = [.. nodes[parent].Children, nodes.Count] };
            var joint = (ushort)joints.Count;
            joints.Add(nodes.Count);
            binds.Add(Matrix4x4.CreateTranslation(-at));
            nodes.Add(new(name, at - world.Translation, Quaternion.Identity, Vector3.One, parent, [], -1, -1));
            foreach (var part in model.Meshes[0].Primitives)
                for (var vertex = 0; vertex < part.Data.Vertices.Count; vertex++)
                    if (part.Data.SkinWeights[vertex] is { Weights.X: 1 } weights && weights.J0 == parentJoint && part.Data.Vertices[vertex].Position.Y < y)
                        part.Data.SkinWeights[vertex] = weights with { J0 = joint };
        }
        return model with { Nodes = nodes, Skins = [skin with { Joints = [.. joints], InverseBindMatrices = [.. binds] }] };
    }
}
