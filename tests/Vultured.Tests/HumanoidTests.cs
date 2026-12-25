using System.Numerics;
using Vultured.Physics;

namespace Vultured.Tests;

/// <summary>Avatars, and clips of one character on another.</summary>
public sealed class HumanoidTests
{
    private readonly ImportedModel _mannequin = Travelling(RagdollHumanoid.Create(Vector4.One));
    private readonly ImportedModel _stout = HumanoidFigure.Stout.Create();
    private readonly ImportedModel _lanky = HumanoidFigure.Lanky.Create();

    /// <summary>The mannequin's walk with a pelvis that goes ahead, turns a little and has markers, and a wave of one arm.</summary>
    private static ImportedModel Travelling(ImportedModel model)
    {
        var walk = model.Animations.First(clip => clip.Name == "Walk");
        var times = Enumerable.Range(0, 13).Select(key => key * walk.Duration / 12).ToArray();
        var pelvis = Array.FindIndex([.. model.Nodes], node => node.Name == "Pelvis");
        var arm = Array.FindIndex([.. model.Nodes], node => node.Name == "UpperArm.L");
        return model with
        {
            Animations =
            [
                .. model.Animations,
                new("Travel",
                [
                    .. walk.Channels.Where(channel => channel.TargetNode != pelvis),
                    new VectorChannel(pelvis, AnimationPath.Translation, AnimationInterpolation.Linear, times, [.. times.Select(time => model.Nodes[pelvis].Translation + new Vector3(0, -0.02f * time, 1.1f * time))]),
                    new RotationChannel(pelvis, AnimationInterpolation.Linear, times, [.. times.Select(time => Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.2f * time))]),
                ]) { Events = [new("step", 0.5f)] },
                new("Wave", [new RotationChannel(arm, AnimationInterpolation.Linear, [0, 0.5f, 1], [Turn(0), Turn(-2.4f), Turn(0)])]) { Loop = false },
            ],
        };

        static Quaternion Turn(float angle) => Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angle);
    }

    /// <summary>A character in a scene with the clips that <paramref name="add"/> gives it.</summary>
    private static (Animator Animator, Node Node) Character(ImportedModel model, params (string Name, HumanoidClip Clip)[] add)
    {
        var node = ModelHierarchy.CreateHierarchy(model, "it.glb");
        var animator = new Animator(ModelInstance.Bind(model, node)) { Playing = true };
        foreach (var (name, clip) in add) animator.AddClip(name, clip);
        return (animator, node);
    }

    private static Vector3 Place(Node root, string bone) => (root.Name == bone ? root : root.Find(bone)!).WorldMatrix.Translation;

    /// <summary>Which way a limb points.</summary>
    private static Vector3 Way(Node root, string from, string to) => Vector3.Normalize(Place(root, to) - Place(root, from));

    private static float Degrees(Vector3 a, Vector3 b) => float.RadiansToDegrees(MathF.Acos(Math.Clamp(Vector3.Dot(a, b), -1, 1)));

    [Fact]
    public void The_bones_of_a_person_are_found_with_spine_shoulders_and_toes()
    {
        var avatar = HumanoidAvatar.Create(_lanky);
        Assert.Empty(avatar.Missing);
        Assert.Empty(avatar.Problems(_lanky));
        Assert.Equal(("pelvis", "spine_01", "spine_02"), (avatar.Find(HumanoidBone.Hips), avatar.Find(HumanoidBone.Spine), avatar.Find(HumanoidBone.Chest)));
        Assert.Equal(("neck_01", "head", "clavicle_l", "hand_r", "ball_l"), (avatar.Find(HumanoidBone.Neck), avatar.Find(HumanoidBone.Head),
            avatar.Find(HumanoidBone.LeftShoulder), avatar.Find(HumanoidBone.RightHand), avatar.Find(HumanoidBone.LeftToes)));
        Assert.Null(avatar.Find(HumanoidBone.UpperChest));
        Assert.True(Vector3.Distance(Vector3.UnitZ, avatar.Forward) < 1e-3f);
    }

    [Fact]
    public void Fingers_are_found_by_name_and_depth()
    {
        string[] names = ["Hips", "Spine", "Spine1", "Spine2", "Neck", "Head", "LeftArm", "LeftForeArm", "LeftHand", "LeftHandThumb1", "LeftHandThumb2", "LeftHandIndex1", "LeftHandIndex2", "LeftHandIndex3", "LeftHandIndex4",
            "LeftHandPinky1", "RightArm", "RightForeArm", "RightHand", "LeftUpLeg", "LeftLeg", "LeftFoot", "LeftToeBase", "RightUpLeg", "RightLeg", "RightFoot"];
        int[] parents = [-1, 0, 1, 2, 3, 4, 3, 6, 7, 8, 9, 8, 11, 12, 13, 8, 3, 16, 17, 0, 19, 20, 21, 0, 23, 24];
        var nodes = names.Select((name, id) => new ImportedNode(name, new(name.StartsWith("Left") ? 0.1f : name.StartsWith("Right") ? -0.1f : 0, 0.1f, 0), Quaternion.Identity, Vector3.One, parents[id],
            [.. Enumerable.Range(0, names.Length).Where(child => parents[child] == id)], -1, -1)).ToArray();
        var avatar = HumanoidAvatar.Create(new("Fingers", nodes, [0], [], [], [], [], []));
        Assert.Equal(("Spine", "Spine1", "Spine2"), (avatar.Find(HumanoidBone.Spine), avatar.Find(HumanoidBone.Chest), avatar.Find(HumanoidBone.UpperChest)));
        Assert.Equal(("LeftHandThumb2", "LeftHandIndex3", "LeftHandPinky1", null), (avatar.Find(HumanoidBone.LeftThumb2), avatar.Find(HumanoidBone.LeftIndex3), avatar.Find(HumanoidBone.LeftLittle1), avatar.Find(HumanoidBone.LeftLittle2)));
    }

    [Fact]
    public void Sides_that_the_names_swap_are_put_right()
    {
        // The mannequin looks along +Z, so its left is at +X, where its ".R" bones are.
        var avatar = HumanoidAvatar.Create(_mannequin);
        Assert.Equal(("UpperArm.R", "LowerLeg.L"), (avatar.Find(HumanoidBone.LeftUpperArm), avatar.Find(HumanoidBone.RightLowerLeg)));
        Assert.Empty(avatar.Problems(_mannequin));
        Assert.Contains(avatar with { Forward = -Vector3.UnitZ } is var turned ? turned.Problems(_mannequin) : [], problem => problem.Contains("left side"));
    }

    [Fact]
    public void The_reference_pose_is_a_T_pose_that_the_check_measures()
    {
        var made = HumanoidAvatar.Create(_lanky);
        Assert.All(made.CheckPose(_lanky), limb => Assert.InRange(limb.Value, 0, 0.5f));
        var rest = made.WithRestPose();
        Assert.InRange(rest.CheckPose(_lanky)[HumanoidBone.LeftUpperArm], 48, 50);
        Assert.Contains(rest.Problems(_lanky), problem => problem.Contains("no T-pose"));
        Assert.Equal(made.ToJson(), rest.WithTPose(_lanky).ToJson());
        // What was modelled in a T-pose needs no turn of its own.
        Assert.All(HumanoidAvatar.Create(_stout).Bones.Where(bone => bone.Part is HumanoidBone.LeftUpperArm or HumanoidBone.RightLowerArm), bone => Assert.Null(bone.Rotation));
    }

    [Fact]
    public void An_avatar_reads_back_as_it_was_written_and_says_what_is_wrong()
    {
        var avatar = HumanoidAvatar.Create(_stout) with { Model = "stout.glb", PlantFeet = false };
        Assert.Equal(avatar.ToJson(), HumanoidAvatar.Parse(avatar.ToJson()).ToJson());
        Assert.True(HumanoidAvatar.Parse("{}").PlantFeet);
        Assert.Throws<InvalidDataException>(() => HumanoidAvatar.Parse("""{ "bones": [{ "part": "Hips", "bone": "a" }, { "part": "Head", "bone": "a" }] }"""));
        Assert.Contains("left lower leg", Assert.Single(avatar.With(HumanoidBone.LeftLowerLeg, null).Problems(_stout)));
        Assert.Contains(avatar.With(HumanoidBone.Head, "Skull").Problems(_stout), problem => problem.Contains("'Skull'"));
        Assert.Throws<ArgumentException>(() => HumanoidAvatar.Create(_stout, new Dictionary<HumanoidBone, string?> { [HumanoidBone.Head] = "Skull" }));
        Assert.Equal("mixamorig:Neck", HumanoidAvatar.Create(_stout, new Dictionary<HumanoidBone, string?> { [HumanoidBone.Head] = "mixamorig:Neck" }).Find(HumanoidBone.Head));
    }

    [Theory, InlineData("Walk"), InlineData("Travel")]
    public void The_limbs_of_another_character_point_the_same_way(string name)
    {
        foreach (var target in new[] { _stout, _lanky })
        {
            var avatar = HumanoidAvatar.Create(target) with { PlantFeet = false };
            var (animator, node) = Character(target);
            animator.Avatar = avatar;
            animator.AddClip("it", new(_mannequin, name));
            var (own, source) = Character(_mannequin);
            for (var time = 0f; time < 1.2f; time += 0.17f)
            {
                own.Play(name);
                own.Seek(time);
                animator.Play("it");
                animator.Seek(time);
                foreach (var (from, to, first, second) in new[]
                {
                    ("UpperArm.R", "LowerArm.R", HumanoidBone.LeftUpperArm, HumanoidBone.LeftLowerArm), ("UpperLeg.L", "LowerLeg.L", HumanoidBone.RightUpperLeg, HumanoidBone.RightLowerLeg),
                })
                    // The mannequin's arms lean out a little from its shoulders at rest, which its own T-pose accounts for.
                    Assert.InRange(Degrees(Way(source, from, to), Way(node, avatar.Find(first)!, avatar.Find(second)!)), 0, 1.5f);
            }
        }
    }

    [Fact]
    public void Feet_and_hips_travel_by_the_length_of_the_legs()
    {
        foreach (var target in new[] { _stout, _lanky })
        {
            var avatar = HumanoidAvatar.Create(target);
            var (animator, node) = Character(target, ("it", new(_mannequin, "Travel")));
            var (own, source) = Character(_mannequin);
            var ratio = (0.08f + (target == _stout ? 0.48f : 1.18f)) / 0.972f;
            var foot = avatar.Find(HumanoidBone.LeftFoot)!;
            Vector3? start = null, sourceStart = null;
            for (var time = 0f; time < 1.2f; time += 0.1f)
            {
                own.Play("Travel");
                own.Seek(time);
                animator.Play("it");
                animator.Seek(time);
                var (hips, theirs) = (Place(node, avatar.Find(HumanoidBone.Hips)!), Place(source, "Pelvis"));
                Assert.Equal(1.1f * time * ratio, hips.Z, 0.03f);
                // The sole of the mannequin is a point of its shin.
                var (sole, sourceSole) = (Place(node, foot), Vector3.Transform(new(0, -0.492f, 0), source.Find("LowerLeg.R")!.WorldMatrix));
                start ??= sole;
                sourceStart ??= sourceSole;
                Assert.True(Vector3.Distance((sole - start.Value) with { Y = 0 }, (sourceSole - sourceStart.Value) with { Y = 0 } * ratio) < 0.12f, $"{target.Name} {time}: {sole - start.Value} {(sourceSole - sourceStart.Value) * ratio}");
                _ = theirs;
            }
        }
    }

    [Fact]
    public void Root_motion_is_scaled_and_leaves_the_same_pose()
    {
        foreach (var (target, root) in new[] { (_lanky, "root"), (_stout, "mixamorig:Hips") })
        {
            var (animator, node) = Character(target, ("it", new(_mannequin, "Travel")));
            animator.UseRootMotion(RootMotionMode.Node);
            animator.Play("it");
            for (var frame = 0; frame < 60; frame++) animator.Advance(1 / 60f);
            var ratio = (0.08f + (target == _stout ? 0.48f : 1.18f)) / 0.972f;
            Assert.Equal(1.1f * ratio, node.Transform.Position.Length(), 0.04f);
            Assert.InRange(2 * MathF.Atan2(node.Transform.Rotation.Y, node.Transform.Rotation.W), 0.17f, 0.23f);
            Assert.InRange((node.Find(root)!.Transform.Position with { Y = 0 }).Length(), 0, 0.05f);
        }
    }

    [Fact]
    public void Foot_planting_brings_the_ankles_where_the_legs_alone_do_not()
    {
        // The thigh of this one is much longer than its shin, unlike that of the walker.
        var target = (HumanoidFigure.Lanky with { Thigh = 0.75f, Shin = 0.4f }).Create();
        var source = _lanky with { Animations = [new HumanoidClip(_mannequin, "Travel").For(_lanky)] };
        float Slip(bool plant)
        {
            var avatar = HumanoidAvatar.Create(target) with { PlantFeet = plant };
            var (animator, node) = Character(target);
            animator.Avatar = avatar;
            animator.AddClip("it", new(source, "Travel"));
            var (own, first) = Character(source);
            var ratio = 1.15f / 1.18f;
            var worst = 0f;
            for (var time = 0f; time < 1.2f; time += 0.05f)
            {
                own.Play("Travel");
                own.Seek(time);
                animator.Play("it");
                animator.Seek(time);
                worst = MathF.Max(worst, Vector3.Distance(Place(node, "foot_l") - new Vector3(0.1f, 0.08f, 0), (Place(first, "foot_l") - new Vector3(0.1f, 0.08f, 0)) * ratio));
            }
            return worst;
        }
        Assert.InRange(Slip(true), 0, 0.004f);
        Assert.True(Slip(false) > 0.03f, $"{Slip(false)}");
    }

    [Fact]
    public void A_clip_of_an_arm_leaves_the_rest_of_the_body_alone()
    {
        var clip = new HumanoidClip(_mannequin, "Wave").For(_lanky);
        Assert.Equal(["upperarm_r"], clip.Channels.Select(channel => _lanky.Nodes[channel.TargetNode].Name).Distinct());
        Assert.Equal((1f, false, "Wave"), (clip.Duration, clip.Loop, clip.Name));
    }

    [Fact]
    public void The_same_skeleton_takes_the_clip_as_it_is()
    {
        var walker = _stout with { Animations = [new HumanoidClip(_mannequin, "Walk").For(_stout)] };
        // As an export without the mesh node, and with the bones in another place.
        var bare = new ImportedModel("Bare", [.. _stout.Nodes.Prepend(new("Holder", default, Quaternion.Identity, Vector3.One, -1, [], -1, -1)).Take(_stout.Nodes.Count)
            .Select(node => node with { Mesh = -1, Skin = -1, Parent = node.Parent < 0 ? -1 : node.Parent + 1, Children = [.. node.Children.Select(child => child + 1)] })], [0, 1], [], [], [], [], []);
        var taken = new HumanoidClip(walker, "Walk").For(bare);
        Assert.Equal(walker.Animations[0].Channels.Count, taken.Channels.Count);
        Assert.All(taken.Channels.Zip(walker.Animations[0].Channels), pair =>
        {
            Assert.Same(pair.Second.Times, pair.First.Times);
            Assert.Equal(pair.Second.TargetNode + 1, pair.First.TargetNode);
        });
    }

    [Fact]
    public void A_foreign_rig_in_centimetres_gives_the_clip_back()
    {
        var foreign = RagdollFitTests.Foreign(_mannequin, RagdollFitTests.Mixamo);
        var back = new HumanoidClip(foreign with { Animations = [new HumanoidClip(_mannequin, "Travel").For(foreign)] }, "Travel").For(_mannequin, name: "Back");
        var (own, first) = Character(_mannequin with { Animations = [.. _mannequin.Animations, back] });
        var bones = _mannequin.Skins[0].Joints.Select(joint => _mannequin.Nodes[joint].Name).ToArray();
        for (var time = 0f; time < 1.2f; time += 0.13f)
        {
            own.Play("Travel");
            own.Seek(time);
            var there = bones.Select(bone => Place(first, bone)).ToArray();
            own.Play("Back");
            own.Seek(time);
            Assert.All(bones.Zip(there), pair => Assert.True(Vector3.Distance(pair.Second, Place(first, pair.First)) < 0.004f, $"{pair.First} at {time}"));
        }
    }

    [Fact]
    public void Shared_clips_keep_their_markers_and_length_and_play_in_layers_and_blend_spaces()
    {
        var (animator, node) = Character(_lanky, ("walk", new(_mannequin, "Walk")), ("travel", new(_mannequin, "Travel")), ("wave", new(_mannequin, "Wave")));
        animator.AddBlendSpace(new() { Name = "Move", Points = [new() { Clip = "walk" }, new() { Clip = "travel", X = 1 }] });
        var steps = 0;
        animator.EventRaised += marker => steps += marker.Name == "step" ? 1 : 0;
        animator.SetFloat("speed", 1);
        animator.Play("Move");
        animator.Advance(0.6f);
        Assert.Equal(1, steps);
        var before = Way(node, "upperarm_r", "lowerarm_r");
        var leg = Way(node, "thigh_r", "calf_r");
        animator.AddLayer("Arms").Play("wave");
        animator.Layers[1].Seek(0.5f);
        Assert.True(Degrees(before, Way(node, "upperarm_r", "lowerarm_r")) > 90);
        Assert.InRange(Degrees(leg, Way(node, "thigh_r", "calf_r")), 0, 0.1f);
    }

    [Fact]
    public void A_removed_clip_stops_and_only_a_clip_of_its_name_takes_its_place()
    {
        var (animator, node) = Character(_lanky, ("walk", new(_mannequin, "Walk")), ("wave", new(_mannequin, "Wave")));
        animator.AddEvent("walk", 0.1f, "mark");
        animator.Play("walk");
        animator.Seek(0.4f);
        Assert.True(animator.RemoveClip("walk"));
        Assert.Equal((-1, 1), (animator.FindClip("walk"), animator.FindClip("wave")));
        Assert.InRange(Vector3.Distance(Place(node, "foot_l"), new(0.1f, 0.08f, 0)), 0, 1e-3f);
        animator.Advance(0.1f);
        Assert.False(animator.RemoveClip("walk"));
        Assert.Equal(2, animator.AddClip("travel", new(_mannequin, "Travel")));
        Assert.Equal("step", Assert.Single(animator.Events(2)).Name);
        Assert.Throws<ArgumentException>(() => animator.AddClip("wave", new(_mannequin, "Wave")));
        // The marker went with the clip it was added to.
        Assert.Equal(0, animator.AddClip("walk", new(_mannequin, "Wave")));
        Assert.Empty(animator.Events(0));
    }

    [Fact]
    public void A_blend_space_and_a_controller_do_not_take_another_clip_in_the_place_of_a_removed_one()
    {
        var (animator, node) = Character(_lanky, ("walk", new(_mannequin, "Walk")), ("travel", new(_mannequin, "Travel")));
        animator.AddBlendSpace(new() { Name = "Move", Points = [new() { Clip = "walk" }, new() { Clip = "travel", X = 1 }] });
        animator.SetController(new AnimatorController { Base = new() { States = [new() { Name = "Go", Clip = "walk" }] } });
        animator.RemoveClip("walk");
        animator.AddClip("wave", new(_mannequin, "Wave"));
        var rest = Way(node, "upperarm_r", "lowerarm_r");
        Assert.NotEqual("wave", animator.Model.Clips[animator.FindBlendSpace("Move")!.ClipAt(0)].Name);
        animator.Advance(0.5f);
        Assert.InRange(Degrees(rest, Way(node, "upperarm_r", "lowerarm_r")), 0, 0.1f);
        animator.AddClip("walk", new(_mannequin, "Walk"));
        Assert.Equal("walk", animator.Model.Clips[animator.FindBlendSpace("Move")!.ClipAt(0)].Name);
    }

    [Fact]
    public void A_clip_that_a_component_names_plays_once_a_script_registers_its_model()
    {
        using var scene = new TestScene(this);
        var node = scene.Add(_lanky, new() { Asset = "lanky", Clip = "Moves#Walk" });
        var animator = scene.App.GetAnimator(node)!;
        Assert.Contains("There is no model 'Moves'", Assert.Throws<ArgumentException>(() => animator.Play("Moves#Walk")).Message);
        scene.App.AnimationLibrary.Register("Moves", _mannequin);
        animator.Play("Moves#Walk");
        Assert.Equal("Moves#Walk", animator.Model.Clips[animator.ClipIndex].Name);
        Assert.Contains("Nope", Assert.Throws<ArgumentException>(() => animator.Play("Moves#Nope")).Message);
    }

    [Fact]
    public void A_corrected_avatar_makes_the_shared_clips_again()
    {
        var (animator, node) = Character(_lanky, ("wave", new(_mannequin, "Wave")));
        animator.Play("wave");
        animator.Seek(0.5f);
        var right = Way(node, "upperarm_r", "lowerarm_r");
        var avatar = HumanoidAvatar.Create(_lanky);
        animator.Avatar = avatar.With(HumanoidBone.RightUpperArm, null).With(HumanoidBone.RightLowerArm, null);
        Assert.True(Degrees(right, Way(node, "upperarm_r", "lowerarm_r")) > 60);
        animator.Avatar = null;
        Assert.InRange(Degrees(right, Way(node, "upperarm_r", "lowerarm_r")), 0, 0.1f);
        Assert.Throws<ArgumentException>(() => animator.Avatar = HumanoidAvatar.Create(_stout));
        Assert.Null(animator.Avatar);
    }

    [Fact]
    public void Playing_a_shared_clip_allocates_nothing()
    {
        var (animator, _) = Character(_lanky, ("walk", new(_mannequin, "Walk")), ("travel", new(_mannequin, "Travel")));
        animator.UseRootMotion(RootMotionMode.Node);
        animator.Play("walk");
        animator.Advance(0.1f);
        animator.Play("travel", 0.5f);
        for (var frame = 0; frame < 130; frame++) animator.Advance(0.01f);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var frame = 0; frame < 100; frame++) animator.Advance(0.01f);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void A_scene_names_clips_of_other_models_everywhere_and_scripts_add_models()
    {
        using var scene = new TestScene(this);
        var node = scene.Add(_lanky, new()
        {
            Asset = "lanky", Clip = "mannequin#Walk", BlendSpaces = [new() { Name = "Move", Points = [new() { Clip = "mannequin#Walk" }, new() { Clip = "mannequin#Travel", X = 1 }] }],
            Layers = [new() { Name = "Arms", Motion = "mannequin#Wave" }],
        });
        var animator = scene.App.GetAnimator(node)!;
        Assert.Equal("mannequin#Walk", animator.Model.Clips[animator.ClipIndex].Name);
        Assert.Equal((2, "mannequin#Wave"), (animator.BlendSpaces[0].Count, animator.Model.Clips[animator.Layers[1].ClipIndex].Name));
        Assert.True(animator.IsShared(animator.ClipIndex));

        var library = scene.App.AnimationLibrary;
        Assert.Contains("mannequin#Travel", library.Clips("mannequin"));
        library.Register("Moves", _mannequin);
        animator.Play("Moves#Travel");
        Assert.Equal("Moves#Travel", animator.Model.Clips[animator.ClipIndex].Name);
        Assert.True(library.Unregister("Moves"));
        Assert.False(library.Unregister("Moves"));
        Assert.Throws<ArgumentException>(() => library.Get("Moves#Walk"));
        // The ones it has stay; a new name finds nothing.
        animator.Play("Moves#Travel");
        Assert.Throws<ArgumentException>(() => animator.Play("Moves#Wave"));
        Assert.Throws<ArgumentException>(() => library.Register("a#b", _mannequin));
    }

    [Fact]
    public void A_step_of_a_cutscene_plays_a_clip_of_another_character()
    {
        using var scene = new TestScene(this);
        var node = scene.Add(_stout, new() { Asset = "stout" });
        var animator = scene.App.GetAnimator(node)!;
        scene.App.Cutscenes.Play(new CutsceneSettings { Steps = [new() { Action = CutsceneAction.Animate, Clip = "mannequin#Wave" }] }, node);
        scene.Step();
        Assert.Equal("mannequin#Wave", animator.Model.Clips[animator.ClipIndex].Name);
    }

    [Fact]
    public void A_state_machine_plays_clips_of_another_character()
    {
        using var scene = new TestScene(this);
        var node = scene.Add(_stout, new() { Asset = "stout", Controller = "any.animator" });
        var animator = scene.App.GetAnimator(node)!;
        Assert.Equal(("Walk", "mannequin#Walk"), (animator.StateMachine!.State, animator.Model.Clips[animator.ClipIndex].Name));
        animator.SetTrigger("go");
        animator.Advance(0.1f);
        Assert.Equal("Travel", animator.StateMachine.State);
    }

    [Fact]
    public void A_bake_is_a_file_that_holds_the_clip_for_the_target_alone()
    {
        var baked = new HumanoidClip(_mannequin, "Travel").Bake(_lanky, name: "Lanky travel");
        var file = Path.Combine(Path.GetTempPath(), $"bake-{Guid.NewGuid():N}.glb");
        try
        {
            GltfWriter.Write(baked).Save(file);
            var read = GltfImporter.Import(file);
            Assert.Empty(read.Meshes);
            var clip = Assert.Single(read.Animations);
            Assert.Equal("Lanky travel", clip.Name);
            // The file names its own nodes, so the clip finds the bones of the model again.
            var taken = new HumanoidClip(read, clip.Name).For(_lanky);
            var (animator, node) = Character(_lanky with { Animations = [taken, new HumanoidClip(_mannequin, "Travel").For(_lanky)] });
            foreach (var bone in new[] { "foot_l", "hand_r", "head", "pelvis" })
            {
                animator.Select(0, 0.7f);
                var there = Place(node, bone);
                animator.Select(1, 0.7f);
                Assert.True(Vector3.Distance(there, Place(node, bone)) < 1e-3f, bone);
            }
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void What_is_no_person_is_refused_with_the_reason()
    {
        var snake = new ImportedModel("Snake", [new("Head", default, Quaternion.Identity, Vector3.One, -1, [1], -1, -1), new("Tail", Vector3.UnitX, Quaternion.Identity, Vector3.One, 0, [], -1, -1)], [0], [], [], [], [], []);
        Assert.Contains("hips", Assert.Throws<ArgumentException>(() => new HumanoidClip(_mannequin, "Walk").For(snake)).Message);
        Assert.Throws<ArgumentException>(() => new HumanoidClip(_mannequin, "Nothing"));
    }

    /// <summary>A running scene that knows the three characters by name.</summary>
    private sealed class TestScene(HumanoidTests test) : IDisposable
    {
        private readonly Scene _scene = new();
        private readonly DirectoryInfo _saves = Directory.CreateTempSubdirectory("vultured-humanoid-");
        private SceneRuntime? _runtime;

        public AppServices App => _runtime!.App;

        public void Step()
        {
            App.Time.Advance(1 / 60f);
            _runtime!.Update(App.Time);
        }

        public Node Add(ImportedModel model, AnimatorSettings settings)
        {
            var node = _scene.Root.Add(ModelHierarchy.CreateHierarchy(model, settings.Asset!));
            node.Components = new() { Animator = settings };
            _runtime = new(null!, _scene, null, new()
            {
                ReadModel = key => key switch { "mannequin" => test._mannequin, "lanky" => test._lanky, "stout" => test._stout, _ => throw new FileNotFoundException(key) },
                OpenAsset = key => new MemoryStream(System.Text.Encoding.UTF8.GetBytes(new AnimatorController
                {
                    Parameters = [new() { Name = "go", Kind = AnimatorParameterKind.Trigger }],
                    Base = new()
                    {
                        States = [new() { Name = "Walk", Clip = "mannequin#Walk" }, new() { Name = "Travel", Clip = "mannequin#Travel" }],
                        Transitions = [new() { From = "Walk", To = "Travel", Conditions = [new() { Parameter = "go", Is = AnimatorComparison.On }] }],
                    },
                }.ToJson())),
                Saves = new(new SaveGames(new FileSaveStorage(_saves.FullName))),
            }, isolatedWidgets: true, sharedScripts: null);
            return node;
        }

        public void Dispose()
        {
            _runtime?.Dispose();
            _saves.Delete(recursive: true);
        }
    }
}
