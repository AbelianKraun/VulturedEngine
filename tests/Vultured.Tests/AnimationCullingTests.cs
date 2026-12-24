using System.Numerics;
using Vultured.Animation;
using Vultured.Physics;

namespace Vultured.Tests;

/// <summary>Crowds in a running scene: who is posed, who is not, and that nobody can tell from the picture.</summary>
public sealed class AnimationCullingTests : IDisposable
{
    private const float Frame = 1 / 60f;
    /// <summary>In front of the camera and behind it.</summary>
    private static readonly Vector3 Ahead = new(0, 0, -6), Behind = new(0, 0, 30);
    private readonly List<IDisposable> _owned = [];
    private readonly DirectoryInfo _saves = Directory.CreateTempSubdirectory("vultured-culling-");

    public void Dispose()
    {
        foreach (var item in _owned) item.Dispose();
        _saves.Delete(true);
    }

    /// <summary>A mannequin whose Walk also travels, with a mark at each step.</summary>
    private static ImportedModel Walker()
    {
        var model = RagdollHumanoid.Create(Vector4.One);
        var walk = model.Animations.Single(clip => clip.Name == "Walk");
        var channels = walk.Channels.Where(channel => channel is not VectorChannel).Append(new VectorChannel(0, AnimationPath.Translation,
            AnimationInterpolation.Linear, [0, walk.Duration], [new(0, 1.04f, 0), new(0, 1.04f, 1.5f)])).ToArray();
        return model with { Animations = [model.Animations[0], new("Walk", channels) { Events = [new("left", 0.3f), new("right", 0.9f)] }] };
    }

    private sealed class Stage
    {
        private readonly Time _time = new();

        public Stage(AnimationCullingTests test, ImportedModel? model = null)
        {
            Model = model ?? RagdollHumanoid.Create(Vector4.One);
            Scene.Lighting = Scene.Lighting with { ShadowDistance = 0 };
            Eye = new("Eye") { Components = new() { Camera = new() { Main = true } } };
            Eye.Transform.Position = new(0, 1, 0);
            Scene.Root.Add(Eye);
            Runtime = new(null!, Scene, null, new() { ReadModel = _ => Model, Options = new(), Saves = new(new SaveGames(new FileSaveStorage(test._saves.FullName))) },
                isolatedWidgets: true, sharedScripts: null);
            test._owned.Add(Runtime);
        }

        public Scene Scene { get; } = new();
        public ImportedModel Model { get; }
        public Node Eye { get; }
        public SceneRuntime Runtime { get; }
        public AppServices App => Runtime.App;

        public Animator Add(Vector3 at, AnimatorSettings? settings = null)
        {
            var root = ModelHierarchy.CreateHierarchy(Model, "walker.glb");
            root.Transform.Position = at;
            Scene.Root.Add(root);
            var animator = (settings ?? new() { ClipIndex = 1 }).Create(ModelInstance.Bind(Model, root));
            App.SetAnimator(root, animator);
            return animator;
        }

        public void Run(int frames = 1, Action? each = null)
        {
            for (var index = 0; index < frames; index++)
            {
                _time.Advance(Frame);
                Runtime.Update(_time);
                each?.Invoke();
            }
        }

        public void LookAway(bool away = true) => Eye.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, away ? MathF.PI : 0);
    }

    private static Vector3 Hand(Animator animator) => Vector3.Transform(new(0, -0.3f, 0), animator.Model.Root.Find("LowerArm.L")!.WorldMatrix);
    private static Vector3 LocalHand(Animator animator) => Hand(animator) - animator.Model.Root.WorldMatrix.Translation;

    private static void Near(Vector3 expected, Vector3 actual, float tolerance = 1e-4f) =>
        Assert.True(Vector3.Distance(expected, actual) < tolerance, $"expected {expected}, got {actual}, {Vector3.Distance(expected, actual)} apart");

    private sealed class Ear : Behaviour
    {
        public List<(string Name, Vector3 Hand)> Heard { get; } = [];
        public override void OnAnimationEvent(AnimationEvent marker) => Heard.Add((marker.Name, LocalHand(App.GetAnimator(Node)!)));
    }

    [Fact]
    public void An_unseen_model_keeps_its_bones_while_time_and_root_motion_go_on_and_returns_in_the_right_pose()
    {
        var stage = new Stage(this, Walker());
        var settings = new AnimatorSettings { ClipIndex = 1, RootMotion = RootMotionMode.Node };
        var animator = stage.Add(Behind, settings);
        var twin = stage.Add(Behind + new Vector3(3, 0, 0), settings with { Culling = AnimatorCulling.Always });
        stage.Run(2);
        var hand = LocalHand(animator);

        stage.Run(40);
        Assert.Equal(AnimatorUpdate.Culled, animator.UpdateState);
        Assert.False(animator.Visible);
        Assert.False(animator.PoseIsCurrent);
        Near(hand, LocalHand(animator));
        Assert.True(Vector3.Distance(hand, LocalHand(twin)) > 0.02f);
        Assert.Equal(twin.Position, animator.Position);
        Near(twin.Model.Root.Transform.Position - new Vector3(3, 0, 0), animator.Model.Root.Transform.Position);
        Assert.True(animator.Model.Root.Transform.Position.Z > Behind.Z + 0.5f);
        Assert.Equal((2, 1, 1), (stage.Scene.Animation.Animators, stage.Scene.Animation.Posed, stage.Scene.Animation.Culled));

        stage.LookAway();
        stage.Run();
        Assert.True(animator.Visible);
        Near(LocalHand(twin), LocalHand(animator));
        stage.Run();
        Assert.Equal(AnimatorUpdate.Full, animator.UpdateState);
        Near(LocalHand(twin), LocalHand(animator));
    }

    [Fact]
    public void Events_of_an_unseen_model_are_heard_at_the_same_time_with_the_bones_in_place()
    {
        var stage = new Stage(this, Walker());
        var animator = stage.Add(Behind);
        var twin = stage.Add(Behind + new Vector3(3, 0, 0), new() { ClipIndex = 1, Culling = AnimatorCulling.Always });
        var (ear, reference) = (stage.App.AddBehaviour<Ear>(animator.Model.Root), stage.App.AddBehaviour<Ear>(twin.Model.Root));
        stage.Run(150);
        Assert.Equal(AnimatorUpdate.Culled, animator.UpdateState);
        Assert.Equal(["left", "right", "left", "right"], ear.Heard.Select(entry => entry.Name));
        Assert.Equal(reference.Heard.Count, ear.Heard.Count);
        foreach (var (heard, expected) in ear.Heard.Zip(reference.Heard)) Near(expected.Hand, heard.Hand);
    }

    [Fact]
    public void Completely_culled_stands_still_until_seen()
    {
        var stage = new Stage(this, Walker());
        var animator = stage.Add(Behind, new() { ClipIndex = 1, Culling = AnimatorCulling.Completely, RootMotion = RootMotionMode.Node });
        var ear = stage.App.AddBehaviour<Ear>(animator.Model.Root);
        stage.Run(2);
        var (time, place) = (animator.Position, animator.Model.Root.Transform.Position);
        stage.Run(120);
        Assert.Equal(AnimatorUpdate.Stopped, animator.UpdateState);
        Assert.Equal((time, place), (animator.Position, animator.Model.Root.Transform.Position));
        Assert.Empty(ear.Heard);

        stage.LookAway();
        stage.Run(3);
        Assert.Equal(AnimatorUpdate.Full, animator.UpdateState);
        Assert.InRange(animator.Position, time + 1.9f * Frame, time + 2.1f * Frame);
    }

    [Fact]
    public void Automatic_keeps_the_pose_for_a_lamp_in_the_hand_but_not_for_a_mesh()
    {
        var stage = new Stage(this);
        var animator = stage.Add(Behind);
        var held = new Node("Held");
        animator.Model.Root.Find("LowerArm.L")!.Add(held);
        stage.Run(3);
        Assert.Equal(AnimatorUpdate.Culled, animator.UpdateState);

        held.Components = new() { PointLight = new() };
        stage.Run(2);
        Assert.Equal(AnimatorUpdate.Full, animator.UpdateState);

        animator.Culling = AnimatorCulling.Pose;
        stage.Run(2);
        Assert.Equal(AnimatorUpdate.Culled, animator.UpdateState);

        (animator.Culling, held.Components) = (AnimatorCulling.Automatic, null);
        stage.Run(2);
        Assert.Equal(AnimatorUpdate.Culled, animator.UpdateState);
        var ear = stage.App.AddBehaviour<Ear>(held);
        stage.Run(2);
        Assert.Equal(AnimatorUpdate.Full, animator.UpdateState);

        stage.App.RemoveBehaviour(ear);
        stage.Run(2);
        Assert.Equal(AnimatorUpdate.Culled, animator.UpdateState);
        stage.Scene.Animation.Enabled = false;
        stage.Run(2);
        Assert.Equal(AnimatorUpdate.Full, animator.UpdateState);
    }

    [Fact]
    public void A_shadow_or_a_reflection_in_the_picture_counts_as_seen()
    {
        var stage = new Stage(this);
        // Behind the camera, with a low sun behind both: the shadow falls into the picture.
        var animator = stage.Add(new(0, 0, 4));
        var sun = new Node("Sun") { Components = new() { DirectionalLight = new() } };
        sun.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.2f);
        stage.Scene.Root.Add(sun);
        stage.Run(3);
        Assert.False(animator.Visible);
        stage.Scene.Lighting = stage.Scene.Lighting with { ShadowDistance = 60 };
        stage.Run(3);
        Assert.True(animator.Visible);
        // From the other side the shadow falls away from the picture.
        sun.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.2f);
        stage.Run(3);
        Assert.False(animator.Visible);

        var lamp = new Node("Lamp") { Components = new() { PointLight = new() { CastShadows = true, Range = 8 } } };
        lamp.Transform.Position = new(0, 3, 0);
        stage.Scene.Root.Add(lamp);
        stage.Run(3);
        Assert.True(animator.Visible);
        lamp.Components = new() { PointLight = new() { CastShadows = false, Range = 8 } };
        stage.Run(3);
        Assert.False(animator.Visible);

        var mirror = new Node("Mirror") { Mirror = new() };
        mirror.Transform.Position = new(0, 1, -5);
        mirror.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
        stage.Scene.Root.Add(mirror);
        stage.Run(3);
        Assert.True(animator.Visible);
        mirror.Visible = false;
        stage.Run(3);
        Assert.False(animator.Visible);
    }

    [Fact]
    public void A_far_model_takes_few_poses_and_moves_smoothly_between_them()
    {
        var stage = new Stage(this);
        var animator = stage.Add(new(0, 0, -25), new() { ClipIndex = 1, UpdateRates = [new(40, 4), new(20, 10)] });
        var twin = stage.Add(new(2, 0, -25));
        Assert.Equal([20f, 40f], animator.UpdateRates.Select(rate => rate.Distance));
        stage.Run(30);
        Assert.Equal(AnimatorUpdate.Reduced, animator.UpdateState);
        Assert.InRange(animator.ViewDistance, 24, 26);

        var (poses, fastest, full, last, lastTwin) = (0, 0f, 0f, LocalHand(animator), LocalHand(twin));
        stage.Run(72, () =>
        {
            poses += stage.Scene.Animation.Posed - 1;
            fastest = MathF.Max(fastest, Vector3.Distance(last, LocalHand(animator)));
            full = MathF.Max(full, Vector3.Distance(lastTwin, LocalHand(twin)));
            (last, lastTwin) = (LocalHand(animator), LocalHand(twin));
        });
        Assert.InRange(poses, 11, 13);
        Assert.True(fastest < full * 1.2f, $"{fastest} against {full}");

        // Coming near it speeds up a little until it has caught up, and never jumps.
        animator.Model.Root.Transform.Position = Ahead;
        stage.Run(60, () =>
        {
            Assert.True(Vector3.Distance(last, LocalHand(animator)) < full * 2, $"{Vector3.Distance(last, LocalHand(animator))} against {full}");
            last = LocalHand(animator);
        });
        Assert.Equal(AnimatorUpdate.Full, animator.UpdateState);
        Near(LocalHand(twin), LocalHand(animator));
    }

    [Fact]
    public void A_held_pose_stands_still_until_the_next()
    {
        var stage = new Stage(this);
        var animator = stage.Add(new(0, 0, -25), new() { ClipIndex = 1, UpdateRates = [new(20, 10)], HoldPose = true });
        stage.Run(30);
        var (moves, last) = (0, LocalHand(animator));
        stage.Run(60, () =>
        {
            if (last != LocalHand(animator)) moves++;
            last = LocalHand(animator);
        });
        Assert.InRange(moves, 9, 11);
    }

    [Fact]
    public void The_budget_shares_the_poses_out_and_near_models_wait_less()
    {
        var stage = new Stage(this);
        var crowd = Enumerable.Range(0, 40).Select(index => stage.Add(new(index % 5 - 2, 0, -5 - index / 5 * 6))).ToArray();
        stage.App.Quality.Set("Low");
        var low = stage.App.Quality.Active;
        Assert.True(low.AnimationPoses < 100);
        stage.App.Quality.Tiers = [low with { AnimationPoses = 10 }, .. stage.App.Quality.Tiers.Skip(1)];
        stage.Run(5);
        var changes = new int[crowd.Length];
        var last = crowd.Select(LocalHand).ToArray();
        stage.Run(60, () =>
        {
            Assert.Equal(10, stage.Scene.Animation.Posed);
            for (var index = 0; index < crowd.Length; index++)
            {
                if (last[index] != LocalHand(crowd[index])) changes[index]++;
                last[index] = LocalHand(crowd[index]);
            }
        });
        Assert.All(changes, count => Assert.True(count > 50, $"moved in {count} of 60 frames"));

        crowd[7].Culling = AnimatorCulling.Always;
        stage.App.Quality.Set("High");
        stage.Run(60);
        Assert.All(crowd, animator => Assert.Equal(AnimatorUpdate.Full, animator.UpdateState));
    }

    [Fact]
    public void Bounds_hold_every_vertex_of_the_pose_and_of_the_whole_clip()
    {
        var stage = new Stage(this, Walker());
        var animator = stage.Add(Ahead);
        animator.Model.Root.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.7f);
        animator.Model.Root.Transform.Scale = new(1.5f);
        stage.Run(75, () =>
        {
            var skin = Skin(animator).ToArray();
            var (box, ball) = (animator.Bounds, animator.MotionBounds);
            Assert.All(skin, vertex => Assert.True(Vector3.Distance(Vector3.Clamp(vertex, box.Min, box.Max), vertex) < 1e-3f));
            Assert.All(skin, vertex => Assert.True(Vector3.Distance(ball.Center, vertex) < ball.Radius));
            var tight = skin.Aggregate(Aabb.Empty, (so, vertex) => so.Encapsulate(vertex));
            Assert.True(box.Size.Length() < tight.Size.Length() * 1.35f, $"{box.Size} for {tight.Size}");
        });
    }

    /// <summary>The vertices of the model in the world, from the nodes of its bones.</summary>
    private static IEnumerable<Vector3> Skin(Animator animator)
    {
        var data = animator.Model.Data!;
        var nodes = ModelHierarchy.Match(data, animator.Model.Root).ToArray();
        var skin = data.Skins[0];
        var bones = skin.Joints.Select((joint, index) => skin.InverseBindMatrices[index] * nodes[joint]!.WorldMatrix).ToArray();
        foreach (var part in data.Meshes[0].Primitives)
            for (var index = 0; index < part.Data.Vertices.Count; index++)
            {
                var (at, weights) = (Vector3.Zero, part.Data.SkinWeights[index]);
                for (var slot = 0; slot < 4; slot++)
                    if (weights.Weights[slot] > 0) at += weights.Weights[slot] * Vector3.Transform(part.Data.Vertices[index].Position, bones[weights.Joint(slot)]);
                yield return at;
            }
    }

    [Fact]
    public void Constraints_follow_the_decision_and_are_right_when_the_model_returns()
    {
        var stage = new Stage(this);
        var target = new Node("Target");
        target.Transform.Position = new(0.5f, 1.4f, 30.4f);
        stage.Scene.Root.Add(target);
        var settings = new AnimatorSettings { ClipIndex = 1, Constraints = [new() { Kind = AnimatorConstraintKind.TwoBoneIk, Bone = "LowerArm.L", TargetNode = "Target" }] };
        var animator = stage.Add(Behind, settings);
        var twin = stage.Add(Behind, settings with { Culling = AnimatorCulling.Always });
        stage.Run(20);
        target.Transform.Position += new Vector3(0, -0.5f, 0);
        stage.Run(20);
        Assert.Equal(AnimatorUpdate.Culled, animator.UpdateState);
        Assert.True(Vector3.Distance(Hand(twin), Hand(animator)) > 0.05f);
        animator.RefreshPose();
        Assert.True(animator.PoseIsCurrent);
        Near(Hand(twin), Hand(animator));
        stage.Run(5);
        stage.LookAway();
        stage.Run();
        Near(Hand(twin), Hand(animator));
    }

    [Fact]
    public void Spring_bones_rest_out_of_sight_and_come_back_settled()
    {
        var stage = new Stage(this);
        var animator = stage.Add(Ahead, new() { ClipIndex = 0, Play = false });
        var root = animator.Model.Root;
        root.Components = new() { SpringBones = new() { Chains = [new() { Root = "LowerArm.L", Stiffness = 2.5f, Damping = 0.5f, Gravity = 9.81f }] } };
        stage.Run(240);
        var settled = LocalHand(animator);
        root.Transform.Position += new Vector3(1.5f, 0, 0);
        stage.Run(3);
        Assert.True(Vector3.Distance(settled, LocalHand(animator)) > 0.03f, "In sight the arm swings when the model jumps.");
        stage.Run(240);

        stage.LookAway();
        stage.Run(2);
        var left = LocalHand(animator);
        root.Transform.Position -= new Vector3(1.5f, 0, 0);
        stage.Run(30, () => Near(left, LocalHand(animator)));
        stage.LookAway(false);
        stage.Run(30, () => Near(settled, LocalHand(animator), 0.01f));
    }

    [Fact]
    public void Settings_travel_with_the_scene_and_a_bad_rate_is_refused()
    {
        var scene = new Scene();
        scene.Root.Add(new Node("Walker")
        {
            Components = new() { Animator = new() { Culling = AnimatorCulling.Completely, HoldPose = true, UpdateRates = [new(15, 20), new(40, 5)] } },
        });
        var read = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null).Root.Find("Walker")!.Components!.Animator!;
        Assert.Equal((AnimatorCulling.Completely, true), (read.Culling, read.HoldPose));
        Assert.Equal([new(15, 20), new(40, 5)], read.UpdateRates!);

        var animator = new Stage(this).Add(Ahead);
        Assert.Throws<ArgumentException>(() => animator.UpdateRates = [new(10, 0)]);
        Assert.Throws<ArgumentException>(() => animator.UpdateRates = [new(-1, 10)]);
        Assert.Throws<ArgumentOutOfRangeException>(() => animator.Culling = (AnimatorCulling)9);
    }
}
