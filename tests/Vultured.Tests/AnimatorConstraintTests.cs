using System.Numerics;
using Vultured.Physics;

namespace Vultured.Tests;

/// <summary>Constraints over the animated pose, checked where the bones end up: on the scene nodes and in the skin.</summary>
[Collection("Physics")]
public sealed class AnimatorConstraintTests
{
    private const float Close = 2e-3f;

    /// <summary>
    /// A figure 1.7 m tall that faces +Z: hips at 1 m with two straight legs of 0.45 m and ankles at 0.1 m, a spine, neck
    /// and head, and straight arms of 0.3 m hanging from the shoulders. Bones have axes of their own, as exported rigs do.
    /// </summary>
    private static ImportedModel Figure(params AnimationClip[] clips)
    {
        (string Name, string? Parent, Vector3 At, Quaternion Turn)[] bones =
        [
            ("Hips", null, new(0, 1, 0), Quaternion.Identity),
            ("Spine", "Hips", new(0, 1.2f, 0), About(Vector3.UnitY, 0.7f)),
            ("Neck", "Spine", new(0, 1.5f, 0), About(Vector3.UnitZ, 1.1f)),
            ("Head", "Neck", new(0, 1.6f, 0), About(Vector3.UnitX, -0.9f)),
            ("UpperArm.L", "Spine", new(0.2f, 1.45f, 0), About(Vector3.UnitZ, -1.5f)),
            ("LowerArm.L", "UpperArm.L", new(0.2f, 1.15f, 0), About(Vector3.UnitX, 0.4f)),
            ("Hand.L", "LowerArm.L", new(0.2f, 0.85f, 0), About(Vector3.UnitY, 2)),
            ("UpperLeg.L", "Hips", new(0.1f, 1, 0), About(Vector3.UnitZ, 3)),
            ("LowerLeg.L", "UpperLeg.L", new(0.1f, 0.55f, 0), Quaternion.Identity),
            ("Foot.L", "LowerLeg.L", new(0.1f, 0.1f, 0), About(Vector3.UnitX, 1.2f)),
            ("UpperLeg.R", "Hips", new(-0.1f, 1, 0), Quaternion.Identity),
            ("LowerLeg.R", "UpperLeg.R", new(-0.1f, 0.55f, 0), About(Vector3.UnitY, -1)),
            ("Foot.R", "LowerLeg.R", new(-0.1f, 0.1f, 0), Quaternion.Identity),
        ];
        var index = bones.Select((bone, at) => (bone.Name, at)).ToDictionary(pair => pair.Name, pair => pair.at);
        var nodes = bones.Select((bone, at) =>
        {
            var parent = bone.Parent is null ? -1 : index[bone.Parent];
            var back = parent < 0 ? Quaternion.Identity : Quaternion.Inverse(bones[parent].Turn);
            return new ImportedNode(bone.Name, Vector3.Transform(bone.At - (parent < 0 ? default : bones[parent].At), back),
                Quaternion.Normalize(back * bone.Turn), Vector3.One, parent,
                [.. Enumerable.Range(0, bones.Length).Where(child => bones[child].Parent == bone.Name)], -1, -1);
        }).ToList();
        nodes.Add(new("Body", Vector3.Zero, Quaternion.Identity, Vector3.One, -1, [], 0, 0));
        var mesh = MeshData.Cube();
        mesh.SkinWeights.AddRange(mesh.Vertices.Select(_ => new SkinWeights(0, 0, 0, 0, new(1, 0, 0, 0))));
        return new("Figure", nodes, [0, bones.Length], [new("Body", [new(mesh, -1)])], [], [],
            [new("Skin", [.. Enumerable.Range(0, bones.Length)], [.. bones.Select(bone =>
            {
                Matrix4x4.Invert(Matrix4x4.CreateFromQuaternion(bone.Turn) * Matrix4x4.CreateTranslation(bone.At), out var inverse);
                return inverse;
            })])], clips);
    }

    private static Quaternion About(Vector3 axis, float angle) => Quaternion.CreateFromAxisAngle(axis, angle);

    private sealed class Stage
    {
        public Scene Scene { get; } = new();
        public ImportedModel Model { get; }
        public Node Root { get; }
        public Animator Animator { get; }

        public Stage(ImportedModel? model = null, AnimatorSettings? settings = null, Action<Stage>? before = null)
        {
            Model = model ?? Figure();
            Root = Scene.Root.Add(ModelHierarchy.CreateHierarchy(Model, "figure.glb"));
            before?.Invoke(this);
            Animator = (settings ?? new()).Create(ModelInstance.Bind(Model, Root));
        }

        public Node Add(string name, Vector3 position)
        {
            var node = Scene.Root.Add(new Node(name));
            node.Transform.Position = position;
            return node;
        }

        public Vector3 At(string bone) => Root.Find(bone)!.WorldMatrix.Translation;

        public Quaternion Turn(string bone)
        {
            Matrix4x4.Decompose(Root.Find(bone)!.WorldMatrix, out _, out var rotation, out _);
            return rotation;
        }

        /// <summary>Where a bone faces, given that it faces +Z with the model at rest.</summary>
        public Vector3 Facing(string bone) => Vector3.Transform(Vector3.UnitZ,
            Turn(bone) * Quaternion.Inverse(Animator.Model.Rig.RestRotation(Animator.Model.Rig.Find(bone))));

        /// <summary>The skin has the bones where the nodes are.</summary>
        public void SkinFollows()
        {
            var skin = Root.Find("Body")!.MeshRenderer!.Skin!;
            for (var joint = 0; joint < skin.JointMatrices.Length; joint++)
            {
                Matrix4x4.Invert(Model.Skins[0].InverseBindMatrices[joint], out var bind);
                Near(Root.Find(skin.Skeleton.JointNames[joint])!.WorldMatrix.Translation,
                    Vector3.Transform(Vector3.Zero, bind * skin.JointMatrices[joint] * Root.WorldMatrix));
            }
        }
    }

    private static void Near(Vector3 expected, Vector3 actual, float tolerance = Close) =>
        Assert.True(Vector3.Distance(expected, actual) < tolerance, $"expected {expected}, got {actual}");

    private static float Degrees(Vector3 a, Vector3 b) =>
        MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(a), Vector3.Normalize(b)), -1, 1)) * 180 / MathF.PI;

    [Theory]
    [InlineData(0.5f, 1.4f, 0.2f)]
    [InlineData(0.2f, 1.7f, 0.3f)]
    [InlineData(-0.1f, 1.2f, 0.25f)]
    [InlineData(0.2f, 1.3f, -0.4f)]
    [InlineData(0.2f, 0.95f, 0)]
    public void A_hand_reaches_its_target_under_a_moved_turned_and_scaled_model(float x, float y, float z)
    {
        var stage = new Stage();
        stage.Root.Transform.Position = new(3, 0.5f, -2);
        stage.Root.Transform.Rotation = About(Vector3.UnitY, 2.2f);
        stage.Root.Transform.Scale = new(1.6f);
        var target = stage.Add("Cup", Vector3.Transform(new Vector3(x, y, z), stage.Root.WorldMatrix));
        stage.Animator.AddConstraint(new TwoBoneIk("Hand", "Hand.L") { Target = target });
        stage.Animator.SolveConstraints();

        Near(target.Transform.Position, stage.At("Hand.L"));
        Assert.Equal(0.3f * 1.6f, Vector3.Distance(stage.At("UpperArm.L"), stage.At("LowerArm.L")), 4);
        Assert.Equal(0.3f * 1.6f, Vector3.Distance(stage.At("LowerArm.L"), stage.At("Hand.L")), 4);
        stage.SkinFollows();

        // Solving again starts from the animated pose, so nothing adds up.
        for (var i = 0; i < 5; i++) stage.Animator.SolveConstraints();
        Near(target.Transform.Position, stage.At("Hand.L"));
    }

    [Fact]
    public void A_target_out_of_reach_straightens_the_arm_towards_it()
    {
        var stage = new Stage();
        var target = stage.Add("Far", new(5, 1.45f, 0));
        stage.Animator.AddConstraint(new TwoBoneIk("Hand", "Hand.L") { Target = target });
        stage.Animator.SolveConstraints();
        Near(new(0.8f, 1.45f, 0), stage.At("Hand.L"));
        target.Transform.Position = stage.At("UpperArm.L");
        stage.Animator.SolveConstraints();
        Assert.True(float.IsFinite(stage.At("Hand.L").X));
    }

    [Fact]
    public void The_elbow_points_at_the_pole_or_bends_the_way_it_is_told()
    {
        var stage = new Stage();
        var target = stage.Add("Target", new(0.2f, 1.45f - 0.4f, 0));
        var ik = stage.Animator.AddConstraint(new TwoBoneIk("Hand", "Hand.L") { Target = target, Bend = -Vector3.UnitZ });
        stage.Animator.SolveConstraints();
        Assert.True(stage.At("LowerArm.L").Z < -0.1f, "the elbow of a straight arm goes to Bend");

        foreach (var side in new[] { new Vector3(3, 1.25f, 0), new(0.2f, 1.25f, 3), new(-3, 1.25f, -3) })
        {
            ik.Pole ??= stage.Add("Pole", default);
            ik.Pole.Transform.Position = side;
            stage.Animator.SolveConstraints();
            Near(target.Transform.Position, stage.At("Hand.L"));
            var elbow = stage.At("LowerArm.L") - stage.At("UpperArm.L");
            Assert.True(Degrees(elbow with { Y = 0 }, (side - stage.At("UpperArm.L")) with { Y = 0 }) < 0.5f);
        }
    }

    [Fact]
    public void Weight_moves_the_hand_part_of_the_way_and_matching_takes_the_targets_rotation()
    {
        var stage = new Stage();
        var rest = stage.At("Hand.L");
        var restTurn = stage.Turn("Hand.L");
        var target = stage.Add("Target", new(0.4f, 1.3f, 0.2f));
        target.Transform.Rotation = About(Vector3.UnitX, 0.8f);
        var ik = stage.Animator.AddConstraint(new TwoBoneIk("Hand", "Hand.L") { Target = target, Weight = 0.5f });
        stage.Animator.SolveConstraints();
        Near((rest + target.Transform.Position) / 2, stage.At("Hand.L"));

        (ik.Weight, ik.MatchRotation) = (1, 1);
        stage.Animator.SolveConstraints();
        Assert.True(MathF.Abs(Quaternion.Dot(target.Transform.Rotation * restTurn, stage.Turn("Hand.L"))) > 1 - 1e-5f);

        ik.Weight = 0;
        stage.Animator.SolveConstraints();
        Near(rest, stage.At("Hand.L"));
        Assert.Throws<ArgumentOutOfRangeException>(() => ik.Weight = 1.5f);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void The_head_faces_its_target_and_stops_at_the_limits(int bones)
    {
        var stage = new Stage();
        stage.Root.Transform.Rotation = About(Vector3.UnitY, -1);
        var target = stage.Add("Bird", Vector3.Transform(new(0.8f, 2.1f, 1.2f), stage.Root.WorldMatrix));
        var look = stage.Animator.AddConstraint(new LookAtConstraint("Look", "Head", bones) { Target = target, Smoothing = 0 });
        stage.Animator.SolveConstraints(0.1f);
        Assert.True(Degrees(stage.Facing("Head"), target.Transform.Position - stage.At("Head")) < 0.2f);
        // The bones above take their share, and with one bone they stay.
        Assert.Equal(bones == 3, Degrees(stage.Facing("Spine"), stage.Facing("Hips")) > 5);
        stage.SkinFollows();

        look.MaxYaw = 30;
        target.Transform.Position = Vector3.Transform(new(5, 1.6f, -1), stage.Root.WorldMatrix);
        stage.Animator.SolveConstraints(0.1f);
        Assert.Equal(30, Degrees(stage.Facing("Head"), stage.Facing("Hips")), 1f);

        (look.MaxYaw, look.Weight) = (80, 0.5f);
        target.Transform.Position = Vector3.Transform(new(5, 1.6f, 5), stage.Root.WorldMatrix);
        stage.Animator.SolveConstraints(0.1f);
        Assert.InRange(Degrees(stage.Facing("Head"), stage.Facing("Hips")), 20, 25);
    }

    [Fact]
    public void A_gaze_eases_to_a_new_place_and_back_when_the_target_leaves_the_scene()
    {
        var stage = new Stage();
        var target = stage.Add("Bird", new(0, 1.6f, 5));
        stage.Animator.AddConstraint(new LookAtConstraint("Look", "Head") { Target = target, Smoothing = 0.2f });
        stage.Animator.SolveConstraints(1 / 60f);
        target.Transform.Position = new(5, 1.6f, 5);
        stage.Animator.SolveConstraints(0.2f);
        Assert.Equal(45 * (1 - MathF.Exp(-1)), Degrees(stage.Facing("Head"), Vector3.UnitZ), 0.5f);
        // No time passed, as in a pause: the gaze stays.
        var paused = stage.Facing("Head");
        stage.Animator.SolveConstraints(0);
        Near(paused, stage.Facing("Head"), 1e-4f);

        for (var i = 0; i < 120; i++) stage.Animator.SolveConstraints(1 / 60f);
        Assert.Equal(45, Degrees(stage.Facing("Head"), Vector3.UnitZ), 0.1f);
        stage.Scene.Root.Remove(target);
        stage.Animator.SolveConstraints(0.05f);
        Assert.InRange(Degrees(stage.Facing("Head"), Vector3.UnitZ), 20, 44);
        for (var i = 0; i < 180; i++) stage.Animator.SolveConstraints(1 / 60f);
        Assert.Equal(0, Degrees(stage.Facing("Head"), Vector3.UnitZ), 0.1f);
    }

    [Fact]
    public void A_head_free_to_turn_all_the_way_follows_a_target_behind_it_the_short_way()
    {
        var stage = new Stage();
        var target = stage.Add("Target", new(0.2f, 1.6f, -3));
        stage.Animator.AddConstraint(new LookAtConstraint("Look", "Head") { Target = target, MaxYaw = 180, Smoothing = 0.15f });
        stage.Animator.SolveConstraints(1 / 60f);
        target.Transform.Position = new(-0.2f, 1.6f, -3);
        for (var frame = 0; frame < 60; frame++)
        {
            stage.Animator.SolveConstraints(1 / 60f);
            Assert.True(stage.Facing("Head").Z < -0.9f, $"{stage.Facing("Head")} in frame {frame}");
        }
        Assert.True(Degrees(stage.Facing("Head"), target.Transform.Position - stage.At("Head")) < 1);
    }

    [Fact]
    public void A_hand_follows_a_grip_on_what_the_other_bones_carry()
    {
        // The grip hangs from the head, which the constraint before turns in the same frame.
        var stage = new Stage();
        var bird = stage.Add("Bird", new(4, 1.6f, 4));
        var grip = stage.Root.Find("Head")!.Add(new Node("Grip"));
        Matrix4x4.Invert(stage.Root.Find("Head")!.WorldMatrix, out var inverse);
        grip.Transform.Position = Vector3.Transform(new(0.2f, 1.6f, 0.25f), inverse);
        var before = grip.WorldMatrix.Translation;
        stage.Animator.AddConstraint(new LookAtConstraint("Look", "Head") { Target = bird, Smoothing = 0 });
        stage.Animator.AddConstraint(new TwoBoneIk("Hand", "Hand.L") { Target = grip });
        stage.Animator.SolveConstraints(0.1f);
        Assert.True(Vector3.Distance(before, grip.WorldMatrix.Translation) > 0.05f);
        Near(grip.WorldMatrix.Translation, stage.At("Hand.L"));
    }

    [Fact]
    public void Constraints_refuse_bones_and_names_that_do_not_work_and_leave_the_pose_when_removed()
    {
        var stage = new Stage();
        var rest = stage.At("Hand.L");
        var ik = stage.Animator.AddConstraint(new TwoBoneIk("Hand", "Hand.L") { Target = stage.Add("Target", new(0.4f, 1.3f, 0.2f)) });
        Assert.Throws<ArgumentException>(() => stage.Animator.AddConstraint(new TwoBoneIk("Hand", "Hand.L")));
        Assert.Throws<ArgumentException>(() => stage.Animator.AddConstraint(new TwoBoneIk("Tail", "Tail")));
        Assert.Throws<ArgumentException>(() => stage.Animator.AddConstraint(new TwoBoneIk("Short", "Spine")));
        Assert.Throws<ArgumentException>(() => stage.Animator.AddConstraint(new LookAtConstraint("Long", "Head", 9)));
        Assert.Throws<ArgumentException>(() => stage.Animator.AddConstraint(new FootPlacement("Feet", ["Foot.X"])));
        Assert.Throws<ArgumentException>(() => new Stage().Animator.AddConstraint(ik));
        Assert.Same(ik, Assert.Single(stage.Animator.Constraints));
        Assert.Same(ik, stage.Animator.FindConstraint<TwoBoneIk>("Hand"));
        Assert.Null(stage.Animator.FindConstraint<LookAtConstraint>("Hand"));

        stage.Animator.SolveConstraints();
        Assert.True(Vector3.Distance(rest, stage.At("Hand.L")) > 0.1f);
        Assert.True(stage.Animator.RemoveConstraint(ik));
        Near(rest, stage.At("Hand.L"));
        stage.SkinFollows();
        Assert.False(stage.Animator.RemoveConstraint(ik));
    }

    /// <summary>The scene as the desktop player runs it, without a window: physics, scripts, then the constraints.</summary>
    private sealed class Run : IDisposable
    {
        private const double Frame = 1 / 60.0;
        private readonly Time _time = new();

        public Run(Stage stage)
        {
            Runtime = new(null!, stage.Scene, null, new()
            {
                ReadModel = _ => stage.Model,
                Saves = new(new SaveGames(new FileSaveStorage(Path.Combine(Path.GetTempPath(), "vultured-constraint-tests")))),
            }, isolatedWidgets: true, sharedScripts: null);
        }

        public SceneRuntime Runtime { get; }

        public void Advance(int frames)
        {
            for (var frame = 0; frame < frames; frame++)
            {
                _time.Advance(Frame);
                Runtime.Update(_time);
            }
        }

        public void Dispose() => Runtime.Dispose();
    }

    private static Node Block(Stage stage, Vector3 center, Vector3 size, Quaternion? rotation = null)
    {
        var node = stage.Add("Block", center);
        node.Transform.Rotation = rotation ?? Quaternion.Identity;
        node.Components = new() { Body = new() { Motion = BodyMotion.Static, Shape = BodyShape.Box, BoxSize = size } };
        return node;
    }

    private static AnimatorSettings Feet(float smoothing = 0) => new()
    {
        Asset = "figure.glb",
        Constraints = [new() { Name = "Feet", Kind = AnimatorConstraintKind.FootPlacement, Feet = ["Foot.L", "Foot.R"], Smoothing = smoothing }],
    };

    /// <summary>A figure whose feet stand on what the test puts under it.</summary>
    private static Stage Standing(AnimatorSettings settings, params ReadOnlySpan<(Vector3 Center, Vector3 Size)> blocks)
    {
        var stage = new Stage(settings: settings with { Constraints = null });
        foreach (var (center, size) in blocks) Block(stage, center, size);
        stage.Root.Components = new() { Animator = settings };
        return stage;
    }

    [PhysXFact]
    public void Feet_stand_on_two_steps_with_the_hips_down_to_the_lower_one()
    {
        // The left foot is over a step 0.2 m up and the right one over a hole 0.15 m deep.
        var stage = Standing(Feet(), (new(1.05f, 0.1f, 0), new(2, 0.2f, 2)), (new(-1.05f, -0.65f, 0), new(2, 1, 2)));
        using var run = new Run(stage);
        run.Advance(2);
        Near(new(0.1f, 0.3f, 0), stage.At("Foot.L"));
        Near(new(-0.1f, -0.05f, 0), stage.At("Foot.R"));
        Near(new(0, 0.85f, 0), stage.At("Hips"));
        Assert.True(stage.At("LowerLeg.L").Z > 0.1f, "the knee bends forward");
        var feet = run.Runtime.App.GetAnimator(stage.Root)!.FindConstraint<FootPlacement>("Feet")!;
        Assert.Equal((2, -0.15f), (feet.FeetOnGround, MathF.Round(feet.PelvisOffset, 3)));

        feet.Weight = 0;
        run.Advance(1);
        Near(new(0.1f, 0.1f, 0), stage.At("Foot.L"));
        Near(new(0, 1, 0), stage.At("Hips"));
    }

    [PhysXFact]
    public void A_foot_that_swings_into_a_wall_stays_on_the_floor()
    {
        (Vector3, Vector3)[] blocks = [(new(0, -0.5f, 0), new(4, 1, 4)), (new(1.05f, 1, 0), new(2, 2, 2))];
        var stage = Standing(Feet(), blocks);
        using var run = new Run(stage);
        run.Advance(2);
        Near(new(0.1f, 0.1f, 0), stage.At("Foot.L"));
        Assert.Equal(2, run.Runtime.App.GetAnimator(stage.Root)!.FindConstraint<FootPlacement>("Feet")!.FeetOnGround);

        var browser = Standing(Feet(), blocks);
        var animator = Feet().Create(browser.Animator.Model);
        animator.Ground = new WebPhysics(() => [browser.Scene]).ProbeGround;
        animator.SolveConstraints(0.1f);
        Near(new(0.1f, 0.1f, 0), browser.At("Foot.L"));
        Near(browser.Facing("Foot.R"), browser.Facing("Foot.L"));
    }

    [PhysXFact]
    public void The_feet_of_a_character_print_where_they_come_down()
    {
        var stage = Standing(Feet(), (new(0, -0.5f, 0), new(4, 1, 4)));
        var floor = stage.Scene.Root.Find("Block")!;
        floor.Components = floor.Components! with { MeshRenderer = new() { GroundMarks = true }, Body = floor.Components.Body! with { Surface = "Mud" } };
        stage.Root.Components = stage.Root.Components! with { Character = new() { Keyboard = false } };
        using var run = new Run(stage);
        run.Runtime.App.Surfaces.Types.Register("Mud", new() { Marks = SurfaceMarks.Mud });
        stage.Scene.GroundMarks.Settings = new() { Enabled = true };
        void Stand(int frames)
        {
            for (var frame = 0; frame < frames; frame++)
            {
                run.Runtime.App.GetCharacter(stage.Root)!.Move(Vector3.Zero, 1f / 60);
                run.Advance(1);
            }
        }
        Stand(20);
        var marks = stage.Scene.GroundMarks;
        Assert.True(marks.DepthAt(stage.At("Foot.L")) > 0.02f);
        Assert.True(marks.DepthAt(stage.At("Foot.R")) > 0.02f);
        Assert.True(marks.DepthAt(new(0, 0, 0)) <= 0);
        // One print for each foot, however long they stand.
        var samples = marks.Stats.Samples;
        Stand(30);
        Assert.Equal(samples, marks.Stats.Samples);
    }

    [PhysXFact]
    public void Soles_follow_a_slope_up_to_the_limit()
    {
        var stage = Standing(Feet());
        var slope = About(Vector3.UnitX, -0.35f);
        Block(stage, Vector3.Transform(new(0, -0.5f, 0), slope), new(4, 1, 4), slope);
        using var run = new Run(stage);
        run.Advance(2);
        var normal = Vector3.Transform(Vector3.UnitY, slope);
        var rig = stage.Animator.Model.Rig;
        foreach (var foot in new[] { "Foot.L", "Foot.R" })
        {
            var up = Vector3.Transform(Vector3.UnitY, stage.Turn(foot) * Quaternion.Inverse(rig.RestRotation(rig.Find(foot))));
            Assert.True(Degrees(normal, up) < 0.2f);
            // The ankle is its height over the slope, measured along the normal.
            Assert.Equal(0.1f, Vector3.Dot(stage.At(foot), normal), 1e-2f);
        }

        var feet = run.Runtime.App.GetAnimator(stage.Root)!.FindConstraint<FootPlacement>("Feet")!;
        feet.MaxTilt = 0;
        run.Advance(1);
        Near(new(-0.1f, 0.1f, 0), stage.At("Foot.R"));
    }

    [PhysXFact]
    public void Feet_ignore_what_the_character_carries_other_layers_and_ground_out_of_reach()
    {
        var stage = Standing(Feet(), (new(0, -0.6f, 0), new(4, 1, 4)));
        var skates = Block(stage, default, new(1, 0.05f, 1));
        stage.Scene.Root.Remove(skates);
        stage.Root.Add(skates);
        skates.Transform.Position = new(0, 0.2f, 0);
        var puddle = Block(stage, new(0, 0.05f, 0), new(4, 0.1f, 4));
        puddle.Components = puddle.Components! with { Body = puddle.Components.Body! with { Layer = 5 } };
        using var run = new Run(stage);
        var feet = run.Runtime.App.GetAnimator(stage.Root)!.FindConstraint<FootPlacement>("Feet")!;
        feet.LayerMask = ~(1u << 5);
        run.Advance(2);
        Near(new(0.1f, 0, 0), stage.At("Foot.L"));

        feet.StepHeight = 0.05f;
        run.Advance(1);
        Assert.Equal(0, feet.FeetOnGround);
        Near(new(0.1f, 0.1f, 0), stage.At("Foot.L"));
    }

    [PhysXFact]
    public void A_step_up_of_the_node_does_not_jerk_the_feet_or_hips()
    {
        var stage = Standing(Feet(smoothing: 0.1f), (new(0, -0.5f, 0), new(4, 1, 4)));
        using var run = new Run(stage);
        run.Advance(5);
        // The controller lifts the node onto a step at once, while both feet are still over the floor.
        stage.Root.Transform.Position = new(0, 0.25f, 0);
        run.Advance(1);
        Near(new(0.1f, 0.1f, 0), stage.At("Foot.L"));
        Near(new(0, 1, 0), stage.At("Hips"));
    }

    [PhysXFact]
    public void Feet_of_a_character_in_the_air_follow_the_animation()
    {
        var stage = Standing(Feet(), (new(0, -0.5f, 0), new(4, 1, 4)));
        stage.Root.Components = stage.Root.Components! with { Character = new() { Keyboard = false } };
        using var run = new Run(stage);
        var character = run.Runtime.App.GetCharacter(stage.Root)!;
        var feet = run.Runtime.App.GetAnimator(stage.Root)!.FindConstraint<FootPlacement>("Feet")!;
        void Move(int frames)
        {
            for (var i = 0; i < frames; i++)
            {
                character.Move(Vector3.Zero, 1 / 60f);
                run.Advance(1);
            }
        }
        Move(20);
        Assert.Equal((true, 2), (character.IsGrounded, feet.FeetOnGround));
        character.Jump();
        Move(3);
        Assert.Equal((false, 0), (character.IsGrounded, feet.FeetOnGround));
        Assert.Equal(1, stage.At("Hips").Y - stage.Root.Transform.Position.Y, Close);
    }

    [Fact]
    public void The_browser_finds_the_same_ground()
    {
        var stage = Standing(Feet(), (new(1.05f, 0.1f, 0), new(2, 0.2f, 2)), (new(-1.05f, -0.65f, 0), new(2, 1, 2)));
        var physics = new WebPhysics(() => [stage.Scene]);
        var animator = Feet().Create(stage.Animator.Model);
        animator.Ground = physics.ProbeGround;
        animator.SolveConstraints(0.1f);
        Near(new(0.1f, 0.3f, 0), stage.At("Foot.L"));
        Near(new(-0.1f, -0.05f, 0), stage.At("Foot.R"));
    }

    /// <summary>The example of docs/ANIMATION.md: made, changed and taken down at runtime.</summary>
    private sealed class Reacher : Behaviour
    {
        public Node Cup = null!;
        private Animator _animator = null!;
        public TwoBoneIk Hand { get; private set; } = null!;

        public override void Start()
        {
            _animator = App.GetAnimator(Node)!;
            Hand = _animator.AddConstraint(new TwoBoneIk("Reach", "Hand.L") { Target = Cup, Weight = 0 });
        }

        public override void Update(Time time) => Hand.Weight = MathF.Min(1, Hand.Weight + time.Delta * 4);
        public override void Stop() => _animator.RemoveConstraint(Hand);
    }

    private sealed class Late : Behaviour
    {
        public Vector3 Hand { get; private set; }
        public override void LateUpdate(Time time) => Hand = Node.Find("Hand.L")!.WorldMatrix.Translation;
    }

    [Fact]
    public void A_behaviour_makes_eases_and_removes_a_constraint_and_LateUpdate_reads_the_final_pose()
    {
        var stage = Standing(new() { Asset = "figure.glb" });
        var cup = stage.Add("Cup", new(0.4f, 1.3f, 0.2f));
        using var run = new Run(stage);
        var app = run.Runtime.App;
        var rest = stage.At("Hand.L");
        var reacher = app.AddBehaviour<Reacher>(stage.Root, script => script.Cup = cup);
        var late = app.AddBehaviour<Late>(stage.Root);
        run.Advance(6);
        Assert.InRange(Vector3.Distance(rest, stage.At("Hand.L")), 0.05f, Vector3.Distance(rest, cup.Transform.Position) - 0.05f);
        run.Advance(20);
        Near(cup.Transform.Position, stage.At("Hand.L"));
        cup.Transform.Position = new(0.3f, 1.5f, 0.3f);
        run.Advance(1);
        Near(cup.Transform.Position, late.Hand);

        app.RemoveBehaviour(reacher);
        run.Advance(1);
        Near(rest, stage.At("Hand.L"));
        Assert.Empty(app.GetAnimator(stage.Root)!.Constraints);
    }

    [Fact]
    public void Authored_constraints_survive_the_scene_file()
    {
        var stage = new Stage();
        var cup = stage.Root.Add(new Node("Cup"));
        cup.Transform.Position = new(0.4f, 1.3f, 0.2f);
        var settings = new AnimatorSettings
        {
            Asset = "figure.glb",
            Constraints =
            [
                new() { Name = "Hand", Bone = "Hand.L", TargetNode = cup.Id.ToString(), Weight = 0.5f, Bend = -Vector3.UnitZ },
                new() { Name = "Look", Kind = AnimatorConstraintKind.LookAt, Bone = "Head", Bones = 2, TargetNode = Guid.NewGuid().ToString() },
                new() { Name = "Broken", Bone = "Tail" },
                new() { Name = "Feet", Kind = AnimatorConstraintKind.FootPlacement, Feet = ["Foot.L"], LayerMask = 3 },
            ],
        };
        stage.Root.Components = new() { Animator = settings };
        var loaded = SceneSerializer.Load(SceneSerializer.Save(stage.Scene), _ => null, _ => null).Root.Children[0];
        Assert.Equivalent(settings, loaded.Components!.Animator, strict: true);

        // What the model lacks is left out, and a target that is gone waits for a script to set another.
        var animator = loaded.Components.Animator!.Create(ModelInstance.Bind(stage.Model, loaded));
        Assert.Equal(["Hand", "Look", "Feet"], animator.Constraints.Select(constraint => constraint.Name));
        Assert.Same(loaded.Find("Cup"), animator.FindConstraint<TwoBoneIk>("Hand")!.Target);
        Assert.Null(animator.FindConstraint<LookAtConstraint>("Look")!.Target);
    }

    [Fact]
    public void Solving_does_not_allocate()
    {
        var stage = new Stage();
        var target = stage.Add("Target", new(0.4f, 1.3f, 0.5f));
        var animator = stage.Animator;
        animator.AddConstraint(new LookAtConstraint("Look", "Head", 3) { Target = target });
        animator.AddConstraint(new TwoBoneIk("Hand", "Hand.L") { Target = target, Pole = stage.Scene.Root, MatchRotation = 1 });
        animator.AddConstraint(new FootPlacement("Feet", ["Foot.L", "Foot.R"]));
        void Solve()
        {
            for (var i = 0; i < 100; i++) animator.SolveConstraints(1 / 60f);
        }
        Solve();
        var before = Garbage.Mark();
        Solve();
        Assert.Equal(0, Garbage.Since(before));
    }
}
