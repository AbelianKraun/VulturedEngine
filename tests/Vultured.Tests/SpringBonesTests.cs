using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vultured.Animation;
using Vultured.Editor;
using Vultured.Player;
using Xunit.Abstractions;

namespace Vultured.Tests;

/// <summary>Spring bones in a running scene, checked where the bones end up: on the nodes and in the skin.</summary>
public sealed class SpringBonesTests(ITestOutputHelper output) : IDisposable
{
    private const float Close = 2e-3f;
    private readonly List<IDisposable> _owned = [];
    private readonly DirectoryInfo _saves = Directory.CreateTempSubdirectory("vultured-springs-");

    public void Dispose()
    {
        foreach (var item in _owned) item.Dispose();
        _saves.Delete(true);
    }

    private static Quaternion About(Vector3 axis, float angle) => Quaternion.CreateFromAxisAngle(axis, angle);

    /// <summary>
    /// A head on hips with two strands of four bones each, 0.1 m long, that hang 0.15 m behind the head. Bones have axes of
    /// their own, as exported rigs do. The clip nods the head and turns the hips.
    /// </summary>
    private static ImportedModel Figure(int strands = 2, int bones = 4)
    {
        var names = new List<(string Name, int Parent, Vector3 At, Quaternion Turn)>
        {
            ("Hips", -1, new(0, 1, 0), Quaternion.Identity),
            ("Spine", 0, new(0, 1.2f, 0), About(Vector3.UnitY, 0.7f)),
            ("Head", 1, new(0, 1.6f, 0), About(Vector3.UnitX, -0.9f)),
        };
        for (var strand = 0; strand < strands; strand++)
            for (var bone = 0; bone < bones; bone++)
                names.Add(($"Hair.{(char)('A' + strand)}.{bone}", bone == 0 ? 2 : names.Count - 1,
                    new(0.1f * strand, 1.6f - 0.1f * bone, -0.15f), About(Vector3.Normalize(new(1, strand, 0.3f)), 0.8f * bone)));
        var nodes = names.Select((bone, index) =>
        {
            var parent = bone.Parent < 0 ? (At: Vector3.Zero, Turn: Quaternion.Identity) : (names[bone.Parent].At, names[bone.Parent].Turn);
            var back = Quaternion.Inverse(parent.Turn);
            return new ImportedNode(bone.Name, Vector3.Transform(bone.At - parent.At, back), Quaternion.Normalize(back * bone.Turn), Vector3.One,
                bone.Parent, [.. Enumerable.Range(0, names.Count).Where(child => names[child].Parent == index)], -1, -1);
        }).ToList();
        nodes.Add(new("Body", Vector3.Zero, Quaternion.Identity, Vector3.One, -1, [], 0, 0));
        var mesh = MeshData.Cube();
        mesh.SkinWeights.AddRange(mesh.Vertices.Select(_ => new SkinWeights(0, 0, 0, 0, new(1, 0, 0, 0))));
        var sway = new AnimationClip("Sway", [new RotationChannel(0, AnimationInterpolation.Linear, [0, 0.5f, 1],
            [Quaternion.Identity, About(Vector3.UnitY, 1), Quaternion.Identity])]);
        return new("Figure", nodes, [0, names.Count], [new("Body", [new(mesh, -1)])], [], [],
            [new("Skin", [.. Enumerable.Range(0, names.Count)], [.. names.Select(bone =>
            {
                Matrix4x4.Invert(Matrix4x4.CreateFromQuaternion(bone.Turn) * Matrix4x4.CreateTranslation(bone.At), out var inverse);
                return inverse;
            })])], [sway]);
    }

    private sealed class Stage
    {
        private readonly Time _time = new();

        public Stage(SpringBonesTests test, Scene? scene = null, ImportedModel? model = null)
        {
            Scene = scene ?? new Scene();
            Model = model ?? Figure();
            Runtime = new(null!, Scene, null, new() { ReadModel = _ => Model, Saves = new(new SaveGames(new FileSaveStorage(test._saves.FullName))) },
                isolatedWidgets: true, sharedScripts: null);
            test._owned.Add(Runtime);
        }

        public Scene Scene { get; }
        public ImportedModel Model { get; }
        public SceneRuntime Runtime { get; }
        public AppServices App => Runtime.App;
        public Time Time => _time;

        public Node Add(SpringBonesSettings springs, AnimatorSettings? animator = null)
        {
            var root = ModelHierarchy.CreateHierarchy(Model, "figure.glb");
            root.Components = new() { SpringBones = springs };
            Scene.Root.Add(root);
            App.SetAnimator(root, (animator ?? new()).Create(ModelInstance.Bind(Model, root)));
            return root;
        }

        public void Run(float seconds, float frame = 1 / 60f, Action<float>? each = null)
        {
            var frames = (int)MathF.Round(seconds / frame);
            for (var index = 0; index < frames; index++)
            {
                each?.Invoke((index + 1) * frame);
                _time.Advance(frame);
                Scene.Wind.Advance(_time.Delta);
                Runtime.Update(_time);
            }
        }
    }

    private static Vector3 At(Node root, string bone) => root.Find(bone)!.WorldMatrix.Translation;

    /// <summary>The end of the last bone, which hangs 0.1 m along the direction the bone before it has at rest.</summary>
    private static Vector3 Tip(Node root) => At(root, "Hair.A.3");

    private static void Near(Vector3 expected, Vector3 actual, float tolerance = Close) =>
        Assert.True(Vector3.Distance(expected, actual) < tolerance, $"expected {expected}, got {actual}, {Vector3.Distance(expected, actual)} apart");

    private static SpringBonesSettings Hair(SpringChainSettings? chain = null, params SpringColliderSettings[] colliders) =>
        new() { Chains = [(chain ?? new()) with { Root = "Hair*" }], Colliders = colliders };

    private static SpringChainSettings Loose => new() { Stiffness = 0, Gravity = 9.81f, Drag = 2, Radius = 0 };

    [Fact]
    public void A_chain_without_gravity_stays_in_the_animated_pose()
    {
        var stage = new Stage(this);
        var root = stage.Add(Hair(new() { Gravity = 0 }));
        root.Transform.Position = new(3, 0.5f, -2);
        root.Transform.Rotation = About(Vector3.UnitY, 2.2f);
        root.Transform.Scale = new(1.6f);
        var rest = Vector3.Transform(new(0, 1.3f, -0.15f), root.WorldMatrix);
        stage.Run(1);
        Near(rest, Tip(root));
        Assert.Equal(["Hair.A.0", "Hair.B.0", "Hair.A.1", "Hair.B.1", "Hair.A.2", "Hair.B.2", "Hair.A.3", "Hair.B.3"], stage.App.GetSpringBones(root)!.Bones);
    }

    [Fact]
    public void A_pushed_chain_swings_and_settles_where_gravity_hangs_it()
    {
        var stage = new Stage(this);
        // Sideways gravity: a loose chain ends up level.
        var root = stage.Add(Hair(Loose with { GravityDirection = new(2, 0, 0) }));
        stage.Run(0.25f);
        var early = Tip(root);
        stage.Run(12);
        var settled = Tip(root);
        Near(new(0.3f, 1.6f, -0.15f), settled, 0.01f);
        Assert.True(Vector3.Distance(early, settled) > 0.1f);
        stage.Run(1);
        Near(settled, Tip(root), 1e-3f);
        SkinFollows(stage, root);
    }

    [Fact]
    public void Hair_lags_behind_a_character_that_starts_to_walk_and_comes_back_when_it_stops()
    {
        var stage = new Stage(this);
        var root = stage.Add(Hair(new() { Gravity = 0 }));
        stage.Run(0.1f);
        var lag = 0f;
        stage.Run(1, each: time =>
        {
            root.Transform.Position = new(0, 0, 2 * time);
            lag = MathF.Min(lag, Tip(root).Z - At(root, "Hair.A.0").Z);
            for (var bone = 1; bone < 4; bone++)
                Assert.Equal(0.1f, Vector3.Distance(At(root, $"Hair.A.{bone - 1}"), At(root, $"Hair.A.{bone}")), 4);
        });
        Assert.True(lag < -0.08f, $"the tip lagged {lag}");
        Near(new(0, 1.6f, 1.85f), At(root, "Hair.A.0"));
        stage.Run(4);
        Near(new(0, 1.3f, 1.85f), Tip(root));
        SkinFollows(stage, root);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    public void Inertia_says_how_much_of_the_movement_and_the_turning_the_chain_feels(float inertia, float least)
    {
        var stage = new Stage(this);
        var root = stage.Add(Hair(new() { Gravity = 0, Drag = 0, MoveInertia = inertia, TurnInertia = inertia }));
        stage.Run(0.1f);
        var off = 0f;
        stage.Run(0.5f, each: time =>
        {
            off = MathF.Max(off, Vector3.Distance(Vector3.Transform(new(0, 1.3f, -0.15f), root.WorldMatrix), Tip(root)));
            root.Transform.Position = new(4 * time * time, 0, 0);
            root.Transform.Rotation = About(Vector3.UnitY, 3 * time);
        });
        Assert.True(least > 0 ? off > 0.05f : off < 0.005f, $"{off} m off the pose");
    }

    [Fact]
    public void Colliders_on_other_bones_keep_the_hair_out_while_the_character_turns()
    {
        SpringColliderSettings[] colliders =
        [
            new() { Bone = "Spine", EndBone = "Head", Shape = SpringColliderShape.Capsule, Radius = 0.08f },
            new() { Bone = "Hips", Offset = new(0, 0.35f, -0.1f), Radius = 0.09f },
        ];
        var stage = new Stage(this);
        // Gravity pulls the hair forward, into the back.
        var root = stage.Add(Hair(Loose with { GravityDirection = new(0, -1, 1.5f), Radius = 0.01f }, colliders));
        var free = new Stage(this);
        var other = free.Add(Hair(Loose with { GravityDirection = new(0, -1, 1.5f) }));
        var (closest, open) = (float.MaxValue, float.MaxValue);
        void Move(Node node, float time)
        {
            node.Transform.Rotation = About(Vector3.UnitY, MathF.Sin(time * 5));
            node.Transform.Position = new(MathF.Sin(time * 3) * 0.5f, 0, 0);
        }
        stage.Run(4, each: time =>
        {
            // The figure is modelled with its hair in its back, and takes a moment to get it out.
            if (time > 0.2f) closest = MathF.Min(closest, Gap(root));
            Move(root, time);
        });
        free.Run(4, each: time =>
        {
            open = MathF.Min(open, Gap(other));
            Move(other, time);
        });
        Assert.True(closest > -0.006f, $"{-closest * 1000} mm inside the body");
        Assert.True(open < -0.05f, "without the colliders the hair goes through");

        static float Gap(Node root)
        {
            var gap = float.MaxValue;
            var (a, b) = (At(root, "Spine"), At(root, "Head"));
            var ball = Vector3.Transform(new(0, 1.35f, -0.1f), root.WorldMatrix);
            for (var bone = 1; bone < 4; bone++)
            {
                var at = At(root, $"Hair.A.{bone}");
                var along = Math.Clamp(Vector3.Dot(at - a, b - a) / (b - a).LengthSquared(), 0, 1);
                gap = MathF.Min(gap, MathF.Min(Vector3.Distance(at, Vector3.Lerp(a, b, along)) - 0.09f, Vector3.Distance(at, ball) - 0.1f));
            }
            return gap;
        }
    }

    [Fact]
    public void The_ground_option_holds_the_chain_above_the_nodes_floor()
    {
        var stage = new Stage(this);
        var root = stage.Add(Hair(Loose with { Radius = 0.02f }) with { Ground = true, GroundHeight = 1.45f });
        root.Transform.Position = new(0, 2, 0);
        stage.Run(3);
        for (var bone = 2; bone < 4; bone++) Assert.InRange(At(root, $"Hair.A.{bone}").Y, 3.465f, 3.6f);
        stage.App.GetSpringBones(root)!.Settings = stage.App.GetSpringBones(root)!.Settings with { Ground = false };
        stage.Run(3);
        Near(new(0, 3.3f, -0.15f), Tip(root), 0.01f);
    }

    [Fact]
    public void Angle_limits_and_stretch_bound_what_a_bone_can_do()
    {
        var stage = new Stage(this);
        var root = stage.Add(Hair(Loose with { GravityDirection = Vector3.UnitX, MaxAngle = 10 }));
        var elastic = stage.Add(Hair(Loose with { Stiffness = 1, Gravity = 40, Stretch = 0.3f }));
        stage.Run(5);
        var before = -Vector3.UnitY;
        for (var bone = 1; bone < 4; bone++)
        {
            var way = Vector3.Normalize(At(root, $"Hair.A.{bone}") - At(root, $"Hair.A.{bone - 1}"));
            Assert.Equal(10, MathF.Acos(Vector3.Dot(before, way)) * 180 / MathF.PI, 0.3f);
            before = way;
            Assert.Equal(0.13f, Vector3.Distance(At(elastic, $"Hair.A.{bone - 1}"), At(elastic, $"Hair.A.{bone}")), 3);
        }
        SkinFollows(stage, elastic);
    }

    [Fact]
    public void A_teleport_and_a_reset_put_the_chain_back_at_rest()
    {
        var stage = new Stage(this);
        var root = stage.Add(Hair(new() { Gravity = 0, Damping = 0 }));
        stage.Run(0.1f);
        // Two metres in a frame count as movement, and four as another place.
        root.Transform.Position = new(2, 0, 0);
        stage.Run(1 / 60f);
        Assert.True(Vector3.Distance(new(2, 1.3f, -0.15f), Tip(root)) > 0.05f);
        root.Transform.Position = new(6, 0, 0);
        stage.Run(1 / 60f);
        Near(new(6, 1.3f, -0.15f), Tip(root));
        stage.Run(0.5f);
        Near(new(6, 1.3f, -0.15f), Tip(root));

        root.Transform.Position = new(7, 0, 0);
        stage.App.GetSpringBones(root)!.Reset();
        stage.Run(0.5f);
        Near(new(7, 1.3f, -0.15f), Tip(root));
    }

    [Fact]
    public void The_same_movement_swings_alike_at_any_frame_rate()
    {
        var expected = Swing(1 / 120f);
        foreach (var frame in new[] { 1 / 30f, 1 / 60f, 1 / 240f, 1 / 24f }) Near(expected, Swing(frame), 0.012f);
        Assert.Equal(Swing(1 / 60f), Swing(1 / 60f));

        Vector3 Swing(float frame)
        {
            var stage = new Stage(this);
            var root = stage.Add(Hair());
            stage.Run(1.5f, frame, time => root.Transform.Position = new(MathF.Sin(time * 4) * 0.4f, 0, 0));
            return Tip(root);
        }
    }

    [Fact]
    public void Uneven_frames_and_long_stalls_do_not_blow_up()
    {
        var stage = new Stage(this);
        var root = stage.Add(Hair(new() { Stiffness = 30, Damping = 10, Drag = 1000, Gravity = 200 }) with { Wind = new(60, 0, 0) });
        var random = new Random(7);
        for (var index = 0; index < 400; index++)
        {
            root.Transform.Position += new Vector3(random.NextSingle() - 0.5f, 0, random.NextSingle() - 0.5f) * 2;
            root.Transform.Rotation = About(Vector3.UnitY, random.NextSingle() * 6);
            stage.Run(1, 1);
            stage.Run(0.003f, 0.001f * (1 + random.Next(3)));
            Assert.InRange(Vector3.Distance(Tip(root), At(root, "Hair.A.0")), 0, 0.301f);
        }
    }

    [Fact]
    public void Pause_holds_the_swing_and_slow_motion_slows_it()
    {
        var stage = new Stage(this);
        var root = stage.Add(Hair(Loose with { GravityDirection = Vector3.UnitX, Drag = 0 }));
        // The first frame finds the pose, and the swing starts from there.
        stage.Run(1 / 60f);
        stage.Run(0.2f);
        var held = Tip(root);
        stage.Time.Scale = 0;
        stage.Run(1);
        Near(held, Tip(root), 1e-5f);
        // A chain goes along with a character that something moves during the pause.
        root.Transform.Position = new(0, 0, 1);
        stage.Run(0.1f);
        Near(held + Vector3.UnitZ, Tip(root), 1e-4f);
        root.Transform.Position = default;

        var slow = new Stage(this);
        var other = slow.Add(Hair(Loose with { GravityDirection = Vector3.UnitX, Drag = 0 }));
        slow.Run(1 / 60f);
        slow.Time.Scale = 0.5f;
        slow.Run(0.4f);
        Near(held, Tip(other), 1e-3f);
    }

    [Fact]
    public void Wind_reaches_the_chain_through_its_drag()
    {
        var stage = new Stage(this);
        var root = stage.Add(Hair(new() { Gravity = 0, Drag = 2 }) with { Wind = new(0, 0, -20) });
        var springs = stage.App.GetSpringBones(root)!;
        stage.Run(3);
        Assert.True(Tip(root).Z < -0.2f, $"{Tip(root)}");
        Assert.Equal(new(0, 0, -20), springs.Wind);

        // The scene's wind is an option, and a Wind zone always blows.
        stage.Scene.Wind.Velocity = new(6, 0);
        stage.Run(0.1f);
        Assert.Equal(new(0, 0, -20), springs.Wind);
        springs.Settings = springs.Settings with { Wind = default, GlobalWind = true, WindInfluence = 2 };
        stage.Run(3);
        Near(new(12, 0, 0), springs.Wind, 0.01f);
        Assert.True(Tip(root).X > 0.05f, $"{Tip(root)}");

        springs.Settings = springs.Settings with { GlobalWind = false, WindInfluence = 1 };
        var fan = stage.Scene.CreateWindZone("Fan", default, new() { Direction = -Vector3.UnitX, Strength = 10, Falloff = 0, Gustiness = 0, Turbulence = 0 });
        stage.Run(3);
        Near(new(-10, 0, 0), springs.Wind, 0.01f);
        Assert.True(Tip(root).X < -0.05f, $"{Tip(root)}");
        fan.Visible = false;
        stage.Run(4);
        Near(new(0, 1.3f, -0.15f), Tip(root));
    }

    [Fact]
    public void Curves_change_a_setting_along_the_chain_and_an_inner_root_starts_settings_of_its_own()
    {
        var stage = new Stage(this);
        var push = Loose with { Stiffness = 2, GravityDirection = Vector3.UnitX, Gravity = 10 };
        // Stiff at the root and loose at the end.
        var curved = stage.Add(Hair(push with { StiffnessCurve = [new(0, 4), new(0.5f, 0.3f), new(1, 0.2f)] }));
        var even = stage.Add(Hair(push));
        var mixed = stage.Add(new()
        {
            Chains = [push with { Root = "Hair.A.0", Gravity = 0 }, push with { Root = "Hair.A.2", Stiffness = 0 }, push with { Root = "Hair.B.0", Exclude = ["Hair.B.2"] }],
        });
        stage.Run(8);
        Assert.True(Bend(curved, 1) < Bend(even, 1) / 3);
        Assert.True(Bend(curved, 3) > Bend(even, 3));
        Assert.Equal((0f, 0f), (Bend(mixed, 1), Bend(mixed, 2)));
        Assert.Equal(90, Bend(mixed, 3), 2f);
        Assert.Equal(["Hair.A.0", "Hair.B.0", "Hair.A.1", "Hair.B.1", "Hair.A.2", "Hair.A.3"], stage.App.GetSpringBones(mixed)!.Bones);

        // A curve ends where the chain hands over to the inner one, however long that is.
        var longer = new Stage(this, model: Figure(1, 7));
        var growing = push with { Root = "Hair.A.0", GravityCurve = [new(0, 0), new(1, 1)] };
        var handed = longer.Add(new() { Chains = [growing, push with { Root = "Hair.A.2", Gravity = 0 }] });
        var ended = longer.Add(new() { Chains = [growing with { Exclude = ["Hair.A.2"] }] });
        longer.Run(8);
        Assert.True(Bend(ended, 2) > 5);
        Assert.Equal(Bend(ended, 2), Bend(handed, 2), 0.1f);

        static float Bend(Node root, int bone)
        {
            var way = Vector3.Normalize(At(root, $"Hair.A.{bone}") - At(root, $"Hair.A.{bone - 1}"));
            var angle = MathF.Acos(Math.Clamp(Vector3.Dot(way, -Vector3.UnitY), -1, 1)) * 180 / MathF.PI;
            return angle < 0.1f ? 0 : angle;
        }
    }

    /// <summary>Everything a game does with the component: add, read, change and remove it while it runs.</summary>
    private sealed class Wig : Behaviour
    {
        public SpringBones Springs => App.GetSpringBones(Node)!;
        public Vector3 Late;
        public void Wear() => Node.Components = Node.Components! with { SpringBones = Hair(Loose with { GravityDirection = Vector3.UnitX }) };
        public void TakeOff() => Node.Components = Node.Components! with { SpringBones = null };
        public override void LateUpdate(Time time) => Late = Node.Find("Hair.A.3")!.WorldMatrix.Translation;
    }

    [Fact]
    public void A_script_adds_fades_and_removes_the_springs()
    {
        var stage = new Stage(this);
        var root = stage.Add(new(), new() { Play = false });
        var wig = stage.App.AddBehaviour<Wig>(root);
        wig.TakeOff();
        stage.Run(0.1f);
        Assert.Null(stage.App.GetSpringBones(root));

        wig.Wear();
        stage.Run(6);
        Near(new(0.3f, 1.6f, -0.15f), Tip(root), 0.02f);
        // LateUpdate reads the swung pose of the same frame.
        Near(Tip(root), wig.Late, 1e-5f);
        SkinFollows(stage, root);

        wig.Springs.Weight = 0.5f;
        stage.Run(1 / 60f);
        Assert.InRange(Tip(root).X, 0.02f, 0.28f);
        wig.Springs.Weight = 0;
        stage.Run(1 / 60f);
        Near(new(0, 1.3f, -0.15f), Tip(root));
        Assert.Throws<ArgumentException>(() => wig.Springs.Weight = 2);
        Assert.Equal(0, wig.Springs.Weight);
        wig.Springs.Weight = 1;
        stage.Run(1);
        Assert.True(Tip(root).X > 0.1f);

        // The Animator is stopped, and still the pose comes back.
        wig.TakeOff();
        stage.Run(1 / 60f);
        Near(new(0, 1.3f, -0.15f), Tip(root));
        SkinFollows(stage, root);
    }

    [Fact]
    public void Springs_swing_over_the_pose_that_the_clips_and_constraints_leave()
    {
        var stage = new Stage(this);
        var target = stage.Scene.Root.Add(new Node("Bird"));
        target.Transform.Position = new(5, 1.6f, 0);
        var root = stage.Add(Hair(new() { Gravity = 0 }), new()
        {
            ClipIndex = 0, Play = false,
            Constraints = [new() { Name = "Gaze", Kind = AnimatorConstraintKind.LookAt, Bone = "Head", TargetNode = target.Id.ToString(), MaxYaw = 90, Smoothing = 0 }],
        });
        stage.Run(3);
        // The head faces +X, so the hair behind it hangs at -X.
        Near(new(-0.15f, 1.3f, 0), Tip(root), 0.01f);
        // Solving again in LateUpdate, as the constraints allow, changes nothing.
        var held = Tip(root);
        stage.App.GetAnimator(root)!.SolveConstraints();
        Near(held, Tip(root), 1e-5f);

        // Without the gaze the clip turns the head, and the hair is late.
        var animator = stage.App.GetAnimator(root)!;
        animator.RemoveConstraint(animator.FindConstraint<LookAtConstraint>("Gaze")!);
        animator.Playing = true;
        stage.Run(0.5f);
        var pose = Vector3.Transform(new Vector3(0, 1.3f, -0.15f), About(Vector3.UnitY, 1));
        Assert.InRange(Vector3.Distance(pose, Tip(root)), 0.01f, 0.45f);
    }

    [Fact]
    public void A_tail_of_plain_nodes_swings_without_an_animator_and_goes_back_when_hidden()
    {
        var stage = new Stage(this);
        var dog = stage.Scene.Root.Add(new Node("Dog"));
        var tail = new Node[4];
        for (var index = 0; index < tail.Length; index++)
        {
            tail[index] = (index == 0 ? dog : tail[index - 1]).Add(new Node($"Tail{index}"));
            tail[index].Transform.Position = new(0, 0, -0.2f);
        }
        dog.Components = new() { SpringBones = new() { Chains = [Loose with { Root = "Tail0" }] } };
        stage.Run(8);
        Near(new(0, -0.6f, -0.2f), tail[3].WorldMatrix.Translation, 0.01f);

        // A script turns a bone: that is its new pose, and not something to add to the swing.
        stage.App.GetSpringBones(dog)!.Settings = new() { Chains = [new() { Root = "Tail*", Gravity = 0 }] };
        stage.Run(1 / 60f);
        tail[0].Transform.Rotation = About(Vector3.UnitY, MathF.PI / 2);
        stage.Run(6);
        Near(new(-0.6f, 0, -0.2f), tail[3].WorldMatrix.Translation, 0.01f);

        dog.Transform.Position = new(1, 0, 0);
        stage.Run(0.1f);
        dog.Visible = false;
        stage.Run(1 / 60f);
        Near(new(0.4f, 0, -0.2f), tail[3].WorldMatrix.Translation, 1e-4f);

        // A longer tail is found at once.
        dog.Visible = true;
        tail[3].Add(new Node("Tail4")).Transform.Position = new(0, 0, -0.2f);
        stage.Run(0.1f);
        Assert.Equal(5, stage.App.GetSpringBones(dog)!.Bones.Count);
    }

    /// <summary>Turns its node back and forth from where it is, which must not add up with the swing.</summary>
    private sealed class Wag : Behaviour
    {
        private bool _left;

        public override void Update(Time time) =>
            Node.Transform.Rotation = Quaternion.Normalize(Node.Transform.Rotation * About(Vector3.UnitY, (_left = !_left) ? 0.1f : -0.1f));
    }

    private static (Node Dog, Node[] Tail) Tail(Stage stage, int bones = 4)
    {
        var dog = stage.Scene.Root.Add(new Node("Dog"));
        var tail = new Node[bones];
        for (var index = 0; index < bones; index++)
        {
            tail[index] = (index == 0 ? dog : tail[index - 1]).Add(new Node($"Tail{index}"));
            tail[index].Transform.Position = new(0, 0, -0.2f);
        }
        dog.Components = new() { SpringBones = new() { Chains = [new() { Root = "Tail0", Gravity = 2 }] } };
        return (dog, tail);
    }

    [Fact]
    public void What_a_script_adds_to_a_swinging_node_does_not_take_the_swing_with_it()
    {
        var stage = new Stage(this);
        var (_, tail) = Tail(stage);
        stage.Run(3);
        var still = tail[3].WorldMatrix.Translation;
        stage.App.AddBehaviour<Wag>(tail[0]);
        stage.Run(4);
        Near(still, tail[3].WorldMatrix.Translation, 0.06f);
    }

    [Fact]
    public void A_copy_of_a_swinging_node_has_the_pose_it_was_given()
    {
        var stage = new Stage(this);
        var (dog, tail) = Tail(stage);
        stage.Run(3);
        Assert.NotEqual(Quaternion.Identity, tail[0].Transform.Rotation);
        Assert.Equal(Quaternion.Identity, new NodeCopy(dog).Root.Find("Tail0")!.Transform.Rotation);
        Assert.Equal(Quaternion.Identity, tail[0].OwnPose.Rotation);
    }

    [Fact]
    public void Nodes_that_join_beside_a_chain_do_not_start_it_over()
    {
        var stage = new Stage(this);
        var (dog, tail) = Tail(stage);
        stage.Run(3);
        var hanging = tail[3].WorldMatrix.Translation;
        for (var frame = 0; frame < 20; frame++)
        {
            dog.Insert(0, new Node("Bullet"));
            stage.Run(1 / 60f);
            Near(hanging, tail[3].WorldMatrix.Translation, 0.01f);
        }
    }

    [Fact]
    public void Springs_moved_to_another_character_swing_that_one()
    {
        var stage = new Stage(this);
        var (first, second) = (stage.Add(Hair(null)), stage.Add(Hair(null)));
        (first.Components, second.Components) = (null, null);
        var wig = first.Add(new Node("Wig") { Components = new() { SpringBones = Hair(null) } });
        stage.Run(0.1f);
        var host = stage.App.GetSpringBones(wig)!.Host;
        first.Remove(wig);
        second.Add(wig);
        stage.Run(0.1f);
        Assert.Same(stage.App.GetAnimator(first), host);
        Assert.Same(stage.App.GetAnimator(second), stage.App.GetSpringBones(wig)!.Host);
    }

    [Fact]
    public void The_component_is_saved_with_the_scene_and_copied_with_the_node()
    {
        var springs = Hair(new() { StiffnessCurve = [new(0, 1), new(1, 0.5f)], Exclude = ["Pin*"], Stretch = 0.2f }, new SpringColliderSettings { Bone = "Head", Radius = 0.2f });
        var scene = new Scene();
        scene.Root.Add(new Node("Figure")).Components = new() { SpringBones = springs };
        var loaded = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);
        Assert.Equal(JsonSerializer.Serialize(springs), JsonSerializer.Serialize(loaded.Root.Children[0].Components!.SpringBones));
        Assert.Same(springs, new NodeCopy(scene.Root.Children[0]).Root.Components!.SpringBones);
    }

    [Fact]
    public void The_editor_writes_the_component_and_refuses_what_would_not_run()
    {
        var type = ComponentEditing.Find("springBones");
        var node = new Node("Figure");
        var assets = new ProjectAssets(".");
        ComponentEditing.AddDefault(node, type, assets);
        Assert.Equal(new SpringBonesSettings(), node.Components!.SpringBones);
        Set("""{ "chains": [{ "root": "Hair*", "stiffness": 3, "gravityCurve": [{ "time": 0, "value": 1 }] }], "colliders": [{ "bone": "Head", "shape": "Capsule", "endBone": "Spine" }] }""");
        var chain = Assert.Single(node.Components.SpringBones!.Chains!);
        Assert.Equal(("Hair*", 3f, new SpringChainSettings().Damping), (chain.Root, chain.Stiffness, chain.Damping));
        foreach (var patch in new[]
        {
            """{ "weight": 2 }""", """{ "teleportDistance": -1 }""", """{ "chains": [{ "root": "" }] }""", """{ "chains": [{ "root": "A", "stiffness": 90 }] }""",
            """{ "chains": [{ "root": "A", "maxAngle": 200 }] }""", """{ "chains": [{ "root": "A", "dragCurve": [{ "time": 3, "value": 1 }] }] }""",
            """{ "colliders": [{ "bone": "Head", "radius": 0 }] }""",
        }) Assert.Throws<ArgumentException>(() => Set(patch));
        Assert.Same(chain, node.Components.SpringBones.Chains![0]);

        string[] bones = ["Hips", "Spine", "Neck", "Head", "UpperArm.L", "LowerArm.L", "Hair.A.0", "Hair.A.1"];
        Assert.Equal("Hair*", SpringBonesEditing.Suggest(bones, []).Root);
        Assert.Equal(["Head", "Hips", "UpperArm.L"], SpringBonesEditing.Body(bones).Select(collider => collider.Bone));
        Assert.Equal("LeftForeArm", SpringBonesEditing.Body(["LeftArm", "LeftForeArm", "RightArm"])[0].EndBone);

        void Set(string patch) => type.Set(node, JsonNode.Parse(patch)!.AsObject(), assets);
    }

    [Fact]
    public void Fifty_characters_with_ten_chains_each_take_little_of_a_frame()
    {
        var stage = new Stage(this, model: Figure(10, 4));
        for (var index = 0; index < 50; index++)
            stage.Add(Hair(null, SpringBonesEditing.Body(["Hips", "Spine", "Head"]))).Transform.Position = new(index, 0, 0);
        stage.Run(0.5f);
        var app = stage.App;
        var watch = new List<double>();
        for (var frame = 0; frame < 300; frame++)
        {
            foreach (var node in stage.Scene.Root.Children) node.Transform.Position += new Vector3(0, 0, 0.02f);
            var start = Stopwatch.GetTimestamp();
            app.SolveConstraints(1 / 60f);
            watch.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        watch.Sort();
        output.WriteLine($"50 characters x 10 chains x 4 bones: fastest {watch[0]:0.00} ms, median {watch[150]:0.00} ms, 95% {watch[285]:0.00} ms");
        // This catches work that grows with the square of something, which slows every frame. Other tests on the machine only
        // slow some, so the fastest frame counts, and it may take less than the median could.
        Assert.True(watch[0] < 30, $"The fastest frame took {watch[0]:0.00} ms.");
    }

    /// <summary>The skin has the bones where the nodes are.</summary>
    private static void SkinFollows(Stage stage, Node root)
    {
        var skin = root.Find("Body")!.MeshRenderer!.Skin!;
        for (var joint = 0; joint < skin.JointMatrices.Length; joint++)
        {
            Matrix4x4.Invert(stage.Model.Skins[0].InverseBindMatrices[joint], out var bind);
            Near(root.Find(skin.Skeleton.JointNames[joint])!.WorldMatrix.Translation, Vector3.Transform(Vector3.Zero, bind * skin.JointMatrices[joint] * root.WorldMatrix));
        }
    }
}
