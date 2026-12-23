using System.Numerics;
using Vultured.Physics;

namespace Vultured.Tests;

public class AnimationBlendingTests
{
    private const int Armature = 0, Hips = 1, Spine = 2, Arm = 3, Leg = 4;

    /// <summary>Armature > Hips > (Spine > Arm, Leg), with the last four as joints.</summary>
    private static ImportedModel Rig(Quaternion? armature, float scale, params AnimationClip[] clips)
    {
        ImportedNode node(string name, int parent, params int[] children) =>
            new(name, name == "Armature" ? Vector3.Zero : Vector3.UnitY, Quaternion.Identity, Vector3.One, parent, children, -1, -1);
        return new("Rig",
            [node("Armature", -1, Hips) with { Rotation = armature ?? Quaternion.Identity, Scale = new(scale) },
                node("Hips", Armature, Spine, Leg), node("Spine", Hips, Arm), node("Arm", Spine), node("Leg", Hips)],
            [Armature], [], [], [], [new("Skin", [Hips, Spine, Arm, Leg], [.. Enumerable.Repeat(Matrix4x4.Identity, 4)])], clips);
    }

    private static (Animator Animator, Node[] Nodes) Play(ImportedModel model, AnimatorSettings? settings = null)
    {
        var group = ModelHierarchy.CreateHierarchy(model, "rig.glb");
        var nodes = ModelHierarchy.Match(model, group).Select(node => node!).ToArray();
        return ((settings ?? new() { ClipIndex = 0 }).Create(ModelInstance.Bind(model, group)), nodes);
    }

    private static Animator Play(params AnimationClip[] clips) => Play(Rig(null, 1, clips)).Animator;

    private static VectorChannel Moves(int node, float seconds, Vector3 from, Vector3 to) =>
        new(node, AnimationPath.Translation, AnimationInterpolation.Linear, [0, seconds], [from, to]);

    private static RotationChannel Holds(int node, float seconds, Quaternion rotation) =>
        new(node, AnimationInterpolation.Linear, [0, seconds], [rotation, rotation]);

    /// <summary>A clip that holds the spine still, so only its name, length and markers matter.</summary>
    private static AnimationClip Marked(string name, float seconds, params (string Name, float Time)[] markers) =>
        new(name, [Holds(Spine, seconds, Quaternion.Identity)]) { Events = [.. markers.Select(marker => new AnimationMarker(marker.Name, marker.Time))] };

    private static Quaternion Tilt(float angle) => Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angle);

    private static void Near(Vector3 expected, Vector3 actual, float tolerance = 1e-4f) =>
        Assert.True(Vector3.Distance(expected, actual) < tolerance, $"expected {expected}, got {actual}");

    private static void Near(Quaternion expected, Quaternion actual) =>
        Assert.True(MathF.Abs(Quaternion.Dot(expected, actual)) > 1 - 1e-6f, $"expected {expected}, got {actual}");

    [Fact]
    public void Half_a_crossfade_between_clips_of_different_lengths_is_the_midpoint()
    {
        var (animator, nodes) = Play(Rig(null, 1,
            new("Low", [Holds(Spine, 1, Tilt(0.2f)), Moves(Hips, 1, Vector3.Zero, Vector3.Zero)]),
            new("High", [Holds(Spine, 3, Tilt(1.8f)), Moves(Hips, 3, new(4, 2, 0), new(4, 2, 0))])));
        animator.Play("High", fade: 0.4f);
        Near(Tilt(0.2f), nodes[Spine].Transform.Rotation);

        animator.Advance(0.2f);
        Near(Tilt(1), nodes[Spine].Transform.Rotation);
        Near(new(2, 1, 0), nodes[Hips].Transform.Position);
        Assert.True(animator.Base.Fading);

        animator.Advance(0.3f);
        Near(Tilt(1.8f), nodes[Spine].Transform.Rotation);
        Assert.False(animator.Base.Fading);
        Assert.Equal((1, 0.5f), (animator.ClipIndex, animator.Position));
    }

    [Fact]
    public void Fades_that_interrupt_each_other_keep_the_whole_weight()
    {
        // Every clip holds the same pose, so any weight that went missing would show as a lean towards rest.
        var clips = Enumerable.Range(0, 3).Select(i => new AnimationClip($"{i}", [Holds(Spine, 1 + i, Tilt(1)), Moves(Hips, 1 + i, new(5, 0, 0), new(5, 0, 0))]));
        var (animator, nodes) = Play(Rig(null, 1, [.. clips]));
        for (var step = 0; step < 60; step++)
        {
            if (step % 3 == 0) animator.Play(step / 3 % 3, fade: 0.5f);
            animator.Advance(0.02f);
            Near(Tilt(1), nodes[Spine].Transform.Rotation);
            Near(new(5, 0, 0), nodes[Hips].Transform.Position);
        }
    }

    [Fact]
    public void Synced_crossfades_keep_the_same_fraction_of_the_pass()
    {
        var animator = Play(Marked("Walk", 2), Marked("Run", 1));
        animator.Advance(0.5f);
        animator.Play("Run", fade: 1, sync: true);
        Assert.Equal(0.25f, animator.Position, 5);
        // Half way through the fade the pair moves at the average of both lengths, 1.5 s, from a quarter of the pass.
        animator.Advance(0.5f);
        Assert.Equal(0.25f + 0.5f / 1.5f, animator.Position, 5);
    }

    [Theory]
    [InlineData(-5f)]
    [InlineData(0f)]
    [InlineData(0.7f)]
    [InlineData(2f)]
    [InlineData(4.4f)]
    [InlineData(99f)]
    public void One_dimensional_weights_add_up_to_one_and_follow_the_parameter(float speed)
    {
        var animator = Play(Marked("Idle", 1), Marked("Walk", 1), Marked("Run", 1));
        var space = animator.AddBlendSpace(new() { Points = [new() { Clip = "Run", X = 6 }, new() { Clip = "Idle" }, new() { Clip = "Walk", X = 2 }] });
        animator.SetFloat("speed", speed);
        animator.Play("Locomotion");

        Assert.Equal(1, space.Weights.ToArray().Sum(), 5);
        // The parameter the weights stand for is the one set, held to the ends.
        float[] at = [0, 2, 6];
        Assert.Equal(Math.Clamp(speed, 0, 6), space.Weights.ToArray().Zip(at, (weight, x) => weight * x).Sum(), 4);
    }

    [Fact]
    public void Two_dimensional_weights_add_up_to_one_everywhere_and_each_point_plays_alone()
    {
        string[] names = ["Idle", "Forward", "Back", "Left", "Right"];
        Vector2[] at = [new(0, 0), new(0, 1), new(0, -1), new(-1, 0), new(1, 0)];
        var animator = Play([.. names.Select(name => Marked(name, 1))]);
        var space = animator.AddBlendSpace(new()
        {
            Name = "Strafe", ParameterX = "x", ParameterY = "z",
            Points = [.. names.Zip(at, (name, point) => new BlendPoint { Clip = name, X = point.X, Y = point.Y })],
        });
        animator.Play("Strafe");
        for (var x = -2f; x <= 2; x += 0.25f)
        for (var z = -2f; z <= 2; z += 0.25f)
        {
            animator.SetFloat("x", x);
            animator.SetFloat("z", z);
            animator.Evaluate();
            Assert.Equal(1, space.Weights.ToArray().Sum(), 5);
            Assert.All(space.Weights.ToArray(), weight => Assert.InRange(weight, 0, 1));
            if (Array.IndexOf(at, new(x, z)) is >= 0 and var alone) Assert.Equal(1, space.Weights[alone], 5);
        }
    }

    [Fact]
    public void A_masked_layer_moves_only_its_bones()
    {
        var walk = new AnimationClip("Walk", [Holds(Spine, 1, Tilt(0.1f)), Holds(Arm, 1, Tilt(0.2f)), Holds(Leg, 1, Tilt(0.3f))]);
        var wave = new AnimationClip("Wave", [Holds(Spine, 1, Tilt(1.1f)), Holds(Arm, 1, Tilt(1.2f)), Holds(Leg, 1, Tilt(1.3f))]);
        var (animator, nodes) = Play(Rig(null, 1, walk, wave));
        var layer = animator.AddLayer("Upper body");
        layer.Mask = animator.Model.CreateMask("Spine").Set("Arm", 0.5f);
        layer.Play("Wave");

        Near(Tilt(1.1f), nodes[Spine].Transform.Rotation);
        Near(Tilt(0.7f), nodes[Arm].Transform.Rotation);
        Near(Tilt(0.3f), nodes[Leg].Transform.Rotation);

        layer.Weight = 0.5f;
        animator.Advance(0.1f);
        Near(Tilt(0.6f), nodes[Spine].Transform.Rotation);
        Near(Tilt(0.3f), nodes[Leg].Transform.Rotation);

        layer.Weight = 1;
        layer.Stop(0.2f);
        animator.Advance(0.1f);
        Near(Tilt(0.6f), nodes[Spine].Transform.Rotation);
        animator.Advance(0.1f);
        Near(Tilt(0.1f), nodes[Spine].Transform.Rotation);
        Assert.Throws<ArgumentException>(() => animator.Model.CreateMask("Tail"));
    }

    [Fact]
    public void An_additive_layer_adds_its_change_from_the_first_frame()
    {
        var stand = new AnimationClip("Stand", [Holds(Spine, 1, Tilt(0.4f)), Moves(Hips, 1, new(0, 1, 0), new(0, 1, 0))]);
        var aim = new AnimationClip("Aim", [new RotationChannel(Spine, AnimationInterpolation.Linear, [0, 1], [Tilt(2), Tilt(2.6f)]),
            Moves(Hips, 1, new(7, 0, 0), new(8, 0, 0))]);
        var (animator, nodes) = Play(Rig(null, 1, stand, aim));
        var layer = animator.AddLayer("Aim", additive: true);
        layer.Play("Aim");
        Near(Tilt(0.4f), nodes[Spine].Transform.Rotation);

        layer.Seek(0.5f);
        Near(Tilt(0.7f), nodes[Spine].Transform.Rotation);
        Near(new(0.5f, 1, 0), nodes[Hips].Transform.Position);
        layer.Weight = 0.5f;
        animator.Evaluate();
        Near(Tilt(0.55f), nodes[Spine].Transform.Rotation);
    }

    [Fact]
    public void A_blended_pose_reaches_the_skin_and_the_nodes_alike()
    {
        var model = SkinnedGltfFixture.Import();
        var group = ModelHierarchy.CreateHierarchy(model, "ribbon.glb");
        var animator = new AnimatorSettings { ClipIndex = 0, StartTime = 1.5f, Speed = 0 }.Create(ModelInstance.Bind(model, group));
        animator.Base.Stop(1);
        animator.Advance(0.5f);

        var skinned = ModelHierarchy.Match(model, group)[Enumerable.Range(0, model.Nodes.Count).Single(id => model.Nodes[id].Skin >= 0)]!;
        var joints = model.Skins[0].Joints.Select(joint => ModelHierarchy.Match(model, group)[joint]!).ToArray();
        for (var joint = 0; joint < joints.Length; joint++)
        {
            var expected = model.Skins[0].InverseBindMatrices[joint] * joints[joint].WorldMatrix;
            var actual = skinned.MeshRenderer!.Skin!.JointMatrices[joint];
            Near(Vector3.Transform(Vector3.One, expected), Vector3.Transform(Vector3.One, actual));
        }
        // The tip is bent by 0.65 there, and half way to rest by half of it.
        Near(Tilt(0.325f), joints[1].Transform.Rotation);
    }

    public static TheoryData<float, float> Playback => new()
    {
        { 1 / 240f, 1 }, { 1 / 60f, 1 }, { 0.1f, 1 }, { 0.25f, 1 }, { 0.7f, 1 }, { 3.1f, 1 },
        { 1 / 240f, -1 }, { 1 / 60f, -1 }, { 0.25f, -1 }, { 0.7f, -1 }, { 3.1f, -1 }, { 1 / 60f, 2.5f },
    };

    [Theory]
    [MemberData(nameof(Playback))]
    public void Each_marker_fires_once_per_pass_at_any_frame_rate(float frame, float speed)
    {
        var animator = Play(Marked("Walk", 1, ("left", 0.25f), ("right", 0.75f), ("land", 0.5f)));
        animator.Speed = speed;
        animator.Seek(0.1f);
        var counts = new Dictionary<string, int>();
        var order = new List<string>();
        animator.EventRaised += marker =>
        {
            counts[marker.Name] = counts.GetValueOrDefault(marker.Name) + 1;
            order.Add(marker.Name);
        };
        var played = 0.0;
        while (played < 12)
        {
            animator.Advance(frame);
            played += frame * MathF.Abs(speed);
        }
        // Where playback stands now, counted on an endless line from 0.1: a marker is passed once per whole second between.
        foreach (var (name, time) in new[] { ("left", 0.25), ("land", 0.5), ("right", 0.75) })
        {
            var expected = speed > 0 ? Math.Floor(0.1 + played - time) + 1 : Math.Floor(time - (0.1 - played));
            Assert.Equal(expected, counts[name], 1.0 / 1000);
        }
        string[] cycle = speed > 0 ? ["left", "land", "right"] : ["right", "land", "left"];
        Assert.All(order.Select((name, index) => (name, index)), entry => Assert.Equal(cycle[entry.index % 3], entry.name));
    }

    [Fact]
    public void Markers_at_the_ends_of_a_clip_fire_once_per_pass()
    {
        var animator = Play(Marked("Walk", 1, ("start", 0), ("end", 1)));
        var names = new List<string>();
        void Run(int frames)
        {
            names.Clear();
            for (var i = 0; i < frames; i++)
            {
                animator.Advance(0.25f);
                names.AddRange(animator.RaisedEvents.Select(marker => marker.Name));
            }
        }

        Run(3);
        Assert.Equal(["start"], names);
        Run(4);
        Assert.Equal(["end", "start"], names);

        animator.Loop = false;
        animator.Play("Walk");
        Run(12);
        Assert.Equal(["start", "end"], names);
        Assert.True(animator.Base.Finished);

        // Turning round at the end does not repeat the marker it stopped on.
        animator.Speed = -1;
        Run(12);
        Assert.Equal(["start"], names);

        // One long frame over the whole clip and past it.
        animator.Speed = 1;
        animator.Play("Walk");
        animator.Advance(50);
        Assert.Equal(["start", "end"], animator.RaisedEvents.Select(marker => marker.Name));
    }

    [Fact]
    public void A_jump_in_time_raises_nothing_by_itself()
    {
        var animator = Play(Marked("Walk", 1, ("step", 0.5f)));
        animator.Advance(0.1f);
        animator.Seek(0.9f);
        animator.Advance(0.05f);
        Assert.Empty(animator.RaisedEvents);
        animator.Playing = false;
        animator.Advance(5);
        Assert.Empty(animator.RaisedEvents);
    }

    [Theory]
    [InlineData(1 / 120f)]
    [InlineData(0.31f)]
    public void Clips_that_play_in_step_do_not_repeat_each_others_markers(float frame)
    {
        var animator = Play(Marked("Walk", 2, ("step", 1)), Marked("Run", 1, ("step", 0.5f)));
        animator.AddBlendSpace(new() { Points = [new() { Clip = "Walk" }, new() { Clip = "Run", X = 1 }] });
        animator.SetFloat("speed", 0.5f);
        animator.Play("Locomotion");
        var (steps, played) = (0, 0.0);
        for (; played < 20; played += frame)
        {
            animator.Advance(frame);
            steps += animator.RaisedEvents.Count;
            Assert.All(animator.RaisedEvents, marker => Assert.Equal(1, marker.Weight, 5));
        }
        Assert.InRange(steps, Math.Floor(played / 1.5 - 0.51), Math.Ceiling(played / 1.5 + 0.51));
    }

    [Theory]
    [InlineData(0f, 1f)]
    [InlineData(1f, 0f)]
    public void A_change_of_pace_between_two_marks_of_one_step_sounds_it_once(float before, float after)
    {
        var animator = Play(Marked("Walk", 1, ("foot", 0.45f)), Marked("Run", 1, ("foot", 0.55f)));
        animator.AddBlendSpace(new() { Points = [new() { Clip = "Walk" }, new() { Clip = "Run", X = 1 }] });
        animator.Play("Locomotion");
        var passes = new int[3];
        for (var frame = 0; frame < 30; frame++)
        {
            animator.SetFloat("speed", frame % 10 < 5 ? before : after);
            animator.Advance(0.1f);
            passes[frame / 10] += animator.RaisedEvents.Count;
        }
        Assert.Equal([1, 1, 1], passes);
    }

    [Fact]
    public void Leaving_a_clip_without_markers_is_heard_at_once()
    {
        var animator = Play(Marked("Idle", 1), Marked("Walk", 1, ("foot", 0.5f)));
        animator.AddBlendSpace(new() { Points = [new() { Clip = "Idle" }, new() { Clip = "Walk", X = 1 }] });
        animator.Play("Locomotion");
        animator.Advance(0.2f);
        animator.SetFloat("speed", 1);
        animator.Advance(0.4f);
        Assert.Single(animator.RaisedEvents);
        animator.SetFloat("speed", 0);
        animator.Advance(1);
        Assert.Empty(animator.RaisedEvents);
    }

    [Fact]
    public void A_marker_at_the_start_of_a_clip_survives_a_pause_during_its_fade()
    {
        var animator = Play(Marked("Idle", 1), Marked("Jump", 1, ("takeoff", 0)));
        animator.Play("Jump", fade: 0.2f);
        animator.Advance(0);
        Assert.Empty(animator.RaisedEvents);
        animator.Advance(0.1f);
        Assert.Single(animator.RaisedEvents);
        animator.Advance(0);
        Assert.Empty(animator.RaisedEvents);
    }

    [Fact]
    public void Blending_starts_from_where_the_scene_put_a_node()
    {
        var model = Rig(null, 1, new("Rise", [Moves(Leg, 1, Vector3.Zero, Vector3.UnitY)]), Marked("Still", 1));
        var group = ModelHierarchy.CreateHierarchy(model, "rig.glb");
        var leg = ModelHierarchy.Match(model, group)[Leg]!;
        leg.Transform.Position = new(5, 0, 0);
        var instance = ModelInstance.Bind(model, group);
        var animator = new Animator(instance) { Playing = true };

        animator.AddLayer("Breath", additive: true).Play("Rise");
        animator.Advance(0.5f);
        Near(new(5, 0.5f, 0), leg.Transform.Position);

        animator.RemoveLayer(animator.Layers[1]);
        // Nothing plays any more, so removing the layer itself puts the model back.
        Near(new(5, 0, 0), leg.Transform.Position);

        animator.Play("Rise", fade: 1);
        animator.Advance(0.5f);
        Near(new(2.5f, 0.25f, 0), leg.Transform.Position);
    }

    [Fact]
    public void Both_clips_of_a_plain_crossfade_are_heard_even_when_one_frame_covers_it()
    {
        var animator = Play(Marked("Walk", 1, ("step", 0.5f)), Marked("Swing", 1, ("whoosh", 0)));
        animator.Advance(0.4f);
        animator.Play("Swing", fade: 0.1f);
        animator.Advance(0.2f);
        Assert.Equal(["step", "whoosh"], animator.RaisedEvents.Select(marker => marker.Name));
    }

    [Theory]
    [InlineData(1 / 60f, 1)]
    [InlineData(0.13f, 1)]
    [InlineData(2.7f, 1)]
    [InlineData(1 / 60f, -1)]
    [InlineData(2.7f, -1)]
    public void Root_motion_over_a_loop_is_the_displacement_of_the_root(float frame, float speed)
    {
        // As Blender exports: Z up and in centimetres, under an armature that turns it Y up and scales it to metres.
        var armature = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2);
        var walk = new AnimationClip("Walk", [new VectorChannel(Hips, AnimationPath.Translation, AnimationInterpolation.Linear,
            [0, 0.4f, 1], [new(10, 0, 90), new(10, -30, 95), new(10, -150, 90)])]);
        var (animator, nodes) = Play(Rig(armature, 0.01f, walk), new() { ClipIndex = 0, Speed = speed, RootMotion = RootMotionMode.Script });
        var start = nodes[Hips].WorldMatrix.Translation;
        var (moved, played) = (Vector3.Zero, 0f);
        for (var i = 0; played < 9; i++, played += frame)
        {
            animator.Advance(frame);
            moved += animator.RootMotion.Translation;
            // The bone keeps its place over the ground and its bob.
            Near(start with { Y = 0 }, nodes[Hips].WorldMatrix.Translation with { Y = 0 });
        }
        Assert.InRange(nodes[Hips].WorldMatrix.Translation.Y, 0.9f, 0.95f);
        var rest = animator.Position;
        var passes = MathF.Round(played * speed - rest);
        var partial = rest < 0.4f ? rest / 0.4f * 0.3f : 0.3f + (rest - 0.4f) / 0.6f * 1.2f;
        Near(new(0, 0, passes * 1.5f + partial), moved, 5e-3f);
    }

    [Fact]
    public void Root_motion_turns_the_node_along_the_path_of_the_clip()
    {
        // A quarter turn to the left while walking the arc of a 2 m circle.
        const int keys = 33;
        var angles = Enumerable.Range(0, keys).Select(i => MathF.PI / 2 * i / (keys - 1)).ToArray();
        var turn = new AnimationClip("Turn",
        [
            new VectorChannel(Hips, AnimationPath.Translation, AnimationInterpolation.Linear, [.. angles.Select(a => a / (MathF.PI / 2))],
                [.. angles.Select(a => new Vector3(2 - 2 * MathF.Cos(a), 1, 2 * MathF.Sin(a)))]),
            new RotationChannel(Hips, AnimationInterpolation.Linear, [.. angles.Select(a => a / (MathF.PI / 2))],
                [.. angles.Select(a => Quaternion.CreateFromAxisAngle(Vector3.UnitY, a))]),
        ]);
        var (animator, nodes) = Play(Rig(null, 1, turn), new() { ClipIndex = 0, RootMotion = RootMotionMode.Node });
        var root = animator.Model.Root;
        root.Transform.Position = new(3, 0, 1);
        for (var i = 0; i < 100; i++) animator.Advance(0.01f);
        Near(new(5, 0, 3), root.Transform.Position, 1e-2f);
        Near(Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2), root.Transform.Rotation);
        for (var i = 0; i < 300; i++) animator.Advance(0.01f);
        Near(new(3, 0, 1), root.Transform.Position, 2e-2f);
        Near(Quaternion.Identity, nodes[Hips].Transform.Rotation);
    }

    [Fact]
    public void Root_motion_blends_with_the_clips()
    {
        AnimationClip forward(string name, float distance) => new(name, [Moves(Hips, 1, Vector3.UnitY, new(0, 1, distance))]);
        var animator = Play(forward("Walk", 1), forward("Run", 5));
        animator.UseRootMotion(RootMotionMode.Script);
        animator.AddBlendSpace(new() { Points = [new() { Clip = "Walk" }, new() { Clip = "Run", X = 1 }] });
        animator.SetFloat("speed", 0.25f);
        animator.Play("Locomotion");
        animator.Advance(0.5f);
        Near(new(0, 0, 1), animator.RootMotion.Translation);
        animator.UseRootMotion(RootMotionMode.Off);
        animator.Advance(0.1f);
        Assert.Equal(RootMotionDelta.None, animator.RootMotion);
    }

    [Fact]
    public void Playing_a_blend_with_layers_events_and_root_motion_does_not_allocate()
    {
        var model = RagdollHumanoid.Create(Vector4.One);
        var group = ModelHierarchy.CreateHierarchy(model, "humanoid.glb");
        var animator = new AnimatorSettings
        {
            BlendSpace = "Locomotion", Parameters = [new("speed", 0.5f)], RootMotion = RootMotionMode.Node,
            BlendSpaces = [new() { Points = [new() { Clip = "Idle" }, new() { Clip = "Walk", X = 1 }] }],
            Layers = [new() { Motion = "Walk", Mask = ["Spine"] }, new() { Name = "Breath", Motion = "Idle", Additive = true }],
        }.Create(ModelInstance.Bind(model, group));
        animator.AddEvent("Walk", 0.3f, "step");
        void Run()
        {
            for (var i = 0; i < 200; i++)
            {
                if (i % 40 == 0) animator.Play(i % 80 == 0 ? "Walk" : "Locomotion", 0.3f, sync: true);
                animator.SetFloat("speed", i / 200f);
                animator.Advance(1 / 60f);
            }
        }
        Run();
        var before = GC.GetAllocatedBytesForCurrentThread();
        Run();
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void Settings_survive_the_scene_file_and_names_the_model_lost_are_left_out()
    {
        var settings = new AnimatorSettings
        {
            Asset = "rig.glb", BlendSpace = "Locomotion", Parameters = [new("speed", 2)], RootMotion = RootMotionMode.Character, RootBone = "Hips",
            BlendSpaces = [new() { Points = [new() { Clip = "Walk", X = 1 }, new() { Clip = "Gone", X = 3 }] }],
            Layers = [new() { Motion = "Wave", Mask = ["Spine"], Weight = 0.5f }, new() { Name = "Broken", Motion = "Gone" }],
        };
        var scene = new Scene();
        scene.Root.Add(new Node("Hero") { Components = new() { Animator = settings } });
        var loaded = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null).Root.Children[0].Components!.Animator!;
        Assert.Equivalent(settings, loaded, strict: true);

        var animator = Play(Rig(null, 1, Marked("Walk", 1), Marked("Wave", 1)), loaded).Animator;
        Assert.Equal("Locomotion", animator.BlendSpace!.Name);
        Assert.Equal(1, animator.BlendSpace.Count);
        Assert.Equal(2, animator.GetFloat("speed"));
        Assert.Equal(["Base", "Upper body"], animator.Layers.Select(layer => layer.Name));
        Assert.Equal((RootMotionMode.Character, 0.5f), (animator.RootMotionMode, animator.Layers[1].Weight));
    }

    [Fact]
    public void A_behaviour_builds_the_blend_hears_the_steps_and_takes_it_all_down()
    {
        var model = Rig(null, 1, Marked("Idle", 1), new("Walk", [Holds(Leg, 1, Tilt(1))]), new("Wave", [Holds(Arm, 1, Tilt(1))]));
        var scene = new Scene();
        var group = scene.Root.Add(ModelHierarchy.CreateHierarchy(model, "rig.glb"));
        var nodes = ModelHierarchy.Match(model, group);
        ScriptSession? session = null;
        var services = Services(scene, scripts: () => session!);
        services.SetAnimator(group, new AnimatorSettings { ClipIndex = 0 }.Create(ModelInstance.Bind(model, group)));
        using var scripts = session = new ScriptSession(scene, null!, services, null);
        var script = scripts.Add(group, new Walker());
        var elsewhere = scripts.Add(scene.Root, new Listener());

        services.AdvanceAnimators(0.6f, scripts);
        Near(Tilt(1), nodes[Arm]!.Transform.Rotation);
        Near(Tilt(1), nodes[Leg]!.Transform.Rotation);
        Assert.Equal(["foot"], script.Heard);
        Assert.Empty(elsewhere.Heard);

        // The handler of the second step removes the script; nothing after it reaches it.
        services.AdvanceAnimators(5, scripts);
        Assert.Equal(["foot", "foot"], script.Heard);
        var animator = services.GetAnimator(group)!;
        Assert.Single(animator.Layers);
        Assert.Empty(animator.BlendSpaces);
        Assert.Empty(animator.Events(1));
        services.AdvanceAnimators(0.1f, scripts);
        Near(Quaternion.Identity, nodes[Arm]!.Transform.Rotation);
        Near(Quaternion.Identity, nodes[Leg]!.Transform.Rotation);
    }

    [Fact]
    public void Root_motion_walks_the_character_controller()
    {
        using var world = new PhysicsWorld();
        world.CreateStatic(new ColliderShape.Box(new(20, 1, 20)), new(0, -0.5f, 0));
        world.CreateStatic(new ColliderShape.Box(new(4, 4, 1)), new(0, 2, 3.5f));
        var settings = new CharacterSettings { Keyboard = false };
        var character = world.CreateCharacter(CharacterOptions.From(settings), Vector3.Zero);
        var scene = new Scene();
        var hero = scene.Root.Add(new Node("Hero") { Components = new() { Character = settings } });
        var model = Rig(null, 1, new AnimationClip("Walk", [Moves(Hips, 1, Vector3.UnitY, new(0, 1, 1.5f))]));
        var group = hero.Add(ModelHierarchy.CreateHierarchy(model, "rig.glb"));
        var services = Services(scene, node => node == hero ? character : null);
        services.SetAnimator(group, new AnimatorSettings { ClipIndex = 0, RootMotion = RootMotionMode.Character }.Create(ModelInstance.Bind(model, group)));
        using var scripts = new ScriptSession(scene, null!, services, null);

        // Standing first: a character in the air takes up speed slowly.
        for (var i = 0; i < 10; i++) character.Move(Vector3.Zero, 1 / 60f);
        for (var i = 0; i < 60; i++) services.AdvanceAnimators(1 / 60f, scripts);
        Assert.Equal(1.5f, character.FootPosition.Z, 1e-2f);
        // The wall at 3 m stops it, though the clip walks on.
        for (var i = 0; i < 180; i++) services.AdvanceAnimators(1 / 60f, scripts);
        Assert.InRange(character.FootPosition.Z, 2, 3 - settings.Radius + 0.01f);
        Assert.Equal(Vector3.Zero, group.Transform.Position);
    }

    [Fact]
    public void A_climb_stays_in_the_pose_when_the_motion_walks_a_character()
    {
        var climb = new AnimationClip("Climb", [Moves(Hips, 1, Vector3.UnitY, new(0, 3, 1))]);
        var (animator, nodes) = Play(Rig(null, 1, climb), new() { ClipIndex = 0, RootMotion = RootMotionMode.Character, RootMotionVertical = true });
        animator.Advance(0.5f);
        Near(new(0, 0, 0.5f), animator.RootMotion.Translation);
        Near(new(0, 2, 0), nodes[Hips].Transform.Position);
    }

    [Fact]
    public void A_root_bone_under_a_flat_parent_is_left_out_like_a_missing_one()
    {
        var animator = Play(Rig(null, 0, Marked("Walk", 1)), new() { ClipIndex = 0, RootMotion = RootMotionMode.Node }).Animator;
        Assert.Equal(RootMotionMode.Off, animator.RootMotionMode);
    }

    private static AppServices Services(Scene scene, Func<Node, CharacterController?>? character = null, Func<ScriptSession>? scripts = null) =>
        new(null!, scene, null!, () => null!, _ => null, character ?? (_ => null), _ => null, _ => null, _ => null,
            _ => { }, key => key, scripts ?? (() => null!), null!, _ => null);

    private class Listener : Behaviour
    {
        public List<string> Heard { get; } = [];
        public override void OnAnimationEvent(AnimationEvent marker) => Heard.Add(marker.Name);
    }

    private sealed class Walker : Listener
    {
        public override void Start()
        {
            var animator = App.GetAnimator(Node)!;
            animator.AddEvent("Walk", 0.5f, "foot");
            animator.AddBlendSpace(new() { Points = [new() { Clip = "Idle" }, new() { Clip = "Walk", X = 2 }] });
            animator.SetFloat("speed", 2);
            animator.Play("Locomotion");
            var upper = animator.AddLayer("Upper body");
            upper.Mask = animator.Model.CreateMask("Spine");
            upper.Play("Wave");
        }

        public override void OnAnimationEvent(AnimationEvent marker)
        {
            base.OnAnimationEvent(marker);
            if (Heard.Count == 2) App.RemoveBehaviour(this);
        }

        public override void Stop()
        {
            var animator = App.GetAnimator(Node)!;
            animator.RemoveLayer(animator.FindLayer("Upper body")!);
            animator.RemoveBlendSpace(animator.FindBlendSpace("Locomotion")!);
            animator.RemoveEvents("Walk", "foot");
        }
    }
}
