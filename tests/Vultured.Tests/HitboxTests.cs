using System.Numerics;
using System.Text.Json;
using Vultured.Editor;
using Vultured.Animation;
using Vultured.Physics;

namespace Vultured.Tests;

/// <summary>Shots at the bones of animated characters in a running scene.</summary>
public sealed class HitboxTests : IDisposable
{
    private readonly List<IDisposable> _owned = [];
    private readonly DirectoryInfo _saves = Directory.CreateTempSubdirectory("vultured-hitboxes-");
    private readonly Scene _scene = new();
    private readonly SceneRuntime _runtime;
    private readonly Time _time = new();
    private readonly ImportedModel _model = RagdollHumanoid.Create(Vector4.One);

    public HitboxTests()
    {
        _runtime = new(null!, _scene, null, new() { ReadModel = _ => _model, Options = new(), Saves = new(new SaveGames(new FileSaveStorage(_saves.FullName))) },
            isolatedWidgets: true, sharedScripts: null);
        _owned.Add(_runtime);
    }

    public void Dispose()
    {
        foreach (var item in _owned) item.Dispose();
        _saves.Delete(true);
    }

    private AppServices App => _runtime.App;
    private SceneHitboxes Hitboxes => App.Hitboxes;

    private Node Character(Vector3 at = default, bool playing = false, float scale = 1)
    {
        var root = ModelHierarchy.CreateHierarchy(_model, "mannequin.glb");
        root.Name = "Mannequin";
        root.Transform.Position = at;
        root.Transform.Scale = new(scale);
        _scene.Root.Add(root);
        App.SetAnimator(root, new AnimatorSettings { ClipIndex = playing ? 1 : -1 }.Create(ModelInstance.Bind(_model, root)));
        Hitboxes.Fit(root);
        return root;
    }

    private void Run(int frames = 1)
    {
        for (var index = 0; index < frames; index++)
        {
            _time.Advance(1 / 60f);
            _runtime.Update(_time);
        }
    }

    private Node Camera(Vector3 at, float yaw)
    {
        var eye = new Node("Eye") { Components = new() { Camera = new() { Main = true } } };
        eye.Transform.Position = at;
        eye.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
        _scene.Lighting = _scene.Lighting with { ShadowDistance = 0 };
        _scene.Root.Add(eye);
        return eye;
    }

    private static void Near(Vector3 expected, Vector3 actual, float tolerance = 1e-3f) =>
        Assert.True(Vector3.Distance(expected, actual) < tolerance, $"expected {expected}, got {actual}");

    [Fact]
    public void Fit_gives_every_large_bone_a_shape_that_its_skin_fills()
    {
        var node = Character();
        var shapes = node.Components!.Hitboxes!.Shapes!;
        Assert.Equal(["Pelvis", "Spine", "Chest", "Head", "UpperArm.L", "LowerArm.L", "UpperArm.R", "LowerArm.R", "UpperLeg.L", "LowerLeg.L", "UpperLeg.R", "LowerLeg.R"],
            shapes.Select(shape => shape.Bone));
        Assert.Equal([HitboxGroups.Body, HitboxGroups.Body, HitboxGroups.Body, HitboxGroups.Head], shapes.Take(4).Select(shape => shape.Group));
        Assert.All(shapes[4..8], shape => Assert.Equal((HitboxGroups.Arms, HitboxShape.Capsule), (shape.Group, shape.Shape)));
        Assert.All(shapes[8..], shape => Assert.Equal((HitboxGroups.Legs, HitboxShape.Capsule), (shape.Group, shape.Shape)));
        Assert.Equal((HitboxShape.Sphere, HitboxShape.Box), (shapes[3].Shape, shapes[2].Shape));
        Assert.InRange(shapes[3].Radius, 0.12f, 0.2f);
        Assert.InRange(shapes[4].Radius, 0.07f, 0.11f);
        Assert.InRange(shapes[4].Height, 0.3f, 0.5f);
        node.Components.Hitboxes.Validate();
    }

    [Fact]
    public void Rays_name_the_bone_and_the_group_on_a_turned_and_scaled_character()
    {
        var node = Character(new(3, 0, -4), scale: 2);
        node.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        // The model's +Z is the world's +X now; the head is at 2 * 1.83 m.
        Assert.True(Hitboxes.Raycast(new Vector3(13, 3.66f, -4), new(-5, 0, 0), 50, out var hit));
        Assert.Equal(("Head", "Head", HitboxGroups.Head, node), (hit.Bone, hit.Name, hit.Group, hit.Node));
        Assert.Equal("Head", hit.BoneNode.Name);
        Assert.InRange(hit.Distance, 9.6f, 9.8f);
        Near(new(13 - hit.Distance, 3.66f, -4), hit.Point);
        Assert.True(hit.Normal.X > 0.95f);

        // The model's right leg points at -Z: a ray from there passes both shins, the near one first.
        var all = new List<HitboxHit>();
        Assert.Equal(2, Hitboxes.RaycastAll(new(3, 0.6f, -14), Vector3.UnitZ, 50, all));
        Assert.Equal(["LowerLeg.R", "LowerLeg.L"], all.Select(entry => entry.Name));
        Assert.False(Hitboxes.Raycast(new Vector3(13, 3.66f, -4), -Vector3.UnitX, 9, out _));
        Assert.False(Hitboxes.Raycast(new Vector3(13, 4.6f, -4), -Vector3.UnitX, 50, out _));
    }

    [Fact]
    public void Hitboxes_follow_the_animated_pose()
    {
        var node = Character(playing: true);
        var (first, moved) = (default(float?), 0f);
        for (var step = 0; step < 36; step++)
        {
            Run();
            var foot = Vector3.Transform(new(0, -0.35f, 0), node.Find("LowerLeg.L")!.WorldMatrix);
            Assert.True(Hitboxes.Raycast(foot + new Vector3(-5, 0, 0), Vector3.UnitX, 10, out var hit));
            Assert.Equal("LowerLeg.L", hit.Name);
            first ??= foot.Z;
            moved = MathF.Max(moved, MathF.Abs(foot.Z - first.Value));
        }
        Assert.True(moved > 0.1f, $"{moved}");
    }

    [Fact]
    public void A_character_nobody_sees_is_posed_before_it_is_tested()
    {
        var node = Character(playing: true);
        Camera(new(0, 1, 10), MathF.PI);
        Run(18);
        var animator = App.GetAnimator(node)!;
        Assert.Equal(AnimatorUpdate.Culled, animator.UpdateState);
        var stale = node.Find("LowerLeg.L")!.WorldMatrix.Translation;

        var foot = new Vector3(-0.158f, 0.15f, stale.Z);
        var results = new List<HitboxHit>();
        Hitboxes.OverlapSphere(foot, 0.6f, results, new() { RefreshCulled = false });
        Assert.False(animator.PoseIsCurrent);
        Hitboxes.OverlapSphere(foot + new Vector3(50, 0, 0), 0.6f, results);
        Assert.False(animator.PoseIsCurrent);

        Hitboxes.OverlapSphere(foot, 0.6f, results);
        Assert.True(animator.PoseIsCurrent);
        var now = node.Find("LowerLeg.L")!.WorldMatrix.Translation;
        Assert.True(Vector3.Distance(stale, now) > 0.05f);
        Run();
        Assert.False(animator.PoseIsCurrent);
        Hitboxes.Refresh(node.Find("Head")!);
        Assert.True(animator.PoseIsCurrent);
    }

    [Fact]
    public void Moving_shapes_and_overlaps_touch_what_a_ray_misses()
    {
        var node = Character();
        // 0.1 m over the head's sphere.
        var head = Hitboxes.Get(node, "Head")!;
        var top = node.Find("Head")!.WorldMatrix.Translation.Y + head.Offset.Y + head.Radius;
        var from = new Vector3(0, top + 0.1f, 5);
        Assert.False(Hitboxes.Raycast(from, -Vector3.UnitZ, 10, out _));
        Assert.True(Hitboxes.SphereCast(from, 0.15f, -Vector3.UnitZ, 10, out var ball));
        Assert.Equal("Head", ball.Name);
        // The centres are as far apart as the two radii when they touch.
        var center = new Vector3(0, top - head.Radius, head.Offset.Z);
        Assert.Equal(head.Radius + 0.15f, Vector3.Distance(from - Vector3.UnitZ * ball.Distance, center), 0.002f);
        Assert.Equal(head.Radius, Vector3.Distance(ball.Point, center), 0.002f);
        Assert.False(Hitboxes.SphereCast(from, 0.09f, -Vector3.UnitZ, 10, out _));

        Assert.True(Hitboxes.BoxCast(from, new(0.05f, 0.15f, 0.05f), Quaternion.Identity, -Vector3.UnitZ, 10, out var box));
        Assert.Equal("Head", box.Name);
        Assert.False(Hitboxes.BoxCast(from, new(0.15f, 0.05f, 0.05f), Quaternion.Identity, -Vector3.UnitZ, 10, out _));
        Assert.True(Hitboxes.BoxCast(from, new(0.15f, 0.05f, 0.05f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2), -Vector3.UnitZ, 10, out _));

        // A blade swung level at the shins.
        var cut = new List<HitboxHit>();
        Hitboxes.CapsuleCastAll(new(-1, 0.3f, 2), new(1, 0.3f, 2), 0.02f, -Vector3.UnitZ, 4, cut);
        Assert.Equal(["LowerLeg.L", "LowerLeg.R"], cut.Select(hit => hit.Name).Order());

        var touched = new List<HitboxHit>();
        Assert.Equal(2, Hitboxes.OverlapCapsule(new(-1, 0.3f, 0), new(1, 0.3f, 0), 0.02f, touched));
        Hitboxes.OverlapSphere(new(0, 1.83f, 0), 0.05f, touched);
        Assert.Equal("Head", touched[0].Name);
        Assert.True(Hitboxes.OverlapBox(new(0, 1, 0), new(3, 3, 3), Quaternion.Identity, touched) == 12);
        Assert.Equal(0, Hitboxes.OverlapBox(new(0, 5, 0), new(1), Quaternion.Identity, touched));
    }

    [Fact]
    public void Filters_pick_by_layer_group_and_owner()
    {
        var near = Character(new(0, 0, 0));
        var far = Character(new(0, 0, -3));
        far.Components = far.Components! with { Hitboxes = far.Components.Hitboxes! with { Layer = 4 } };
        var (from, way) = (new Vector3(0, 1.83f, 5), -Vector3.UnitZ);
        HitboxHit? Shoot(HitboxFilter? filter = null) => Hitboxes.Raycast(from, way, 20, out var hit, filter) ? hit : null;
        Assert.Equal(near, Shoot()!.Value.Node);
        Assert.Equal(far, Shoot(new() { Ignore = near })!.Value.Node);
        Assert.Equal(far, Shoot(new() { LayerMask = PhysicsLayers.Bit(4) })!.Value.Node);
        Assert.Null(Shoot(new() { Group = HitboxGroups.Legs }));
        near.Components = near.Components! with { Hitboxes = near.Components.Hitboxes! with { Enabled = false } };
        Assert.Equal(far, Shoot()!.Value.Node);
        App.Destroy(far);
        Assert.Null(Shoot());
    }

    [Fact]
    public void A_script_edits_hitboxes_while_the_scene_runs()
    {
        var node = Character();
        var shield = new HitboxSettings { Name = "Shield", Bone = "LowerArm.L", Group = "Armour", Shape = HitboxShape.Box, BoxSize = new(1, 1, 0.05f), Offset = new(0, 0, 0.6f) };
        var (from, way) = (new Vector3(0, 1.3f, 5), -Vector3.UnitZ);
        string? Shoot() => Hitboxes.Raycast(from, way, 20, out var hit) ? hit.Group : null;
        Assert.Equal(HitboxGroups.Body, Shoot());
        Hitboxes.Set(node, shield);
        Assert.Equal("Armour", Shoot());
        Hitboxes.Set(node, shield with { Enabled = false });
        Assert.Equal(HitboxGroups.Body, Shoot());
        Assert.True(Hitboxes.Remove(node, "Shield"));
        Assert.False(Hitboxes.Remove(node, "Shield"));
        Assert.Equal(12, node.Components!.Hitboxes!.Shapes!.Length);
        Assert.Throws<ArgumentException>(() => Hitboxes.Set(node, shield with { BoxSize = new(-1) }));
        Assert.Throws<ArgumentException>(() => Hitboxes.Fit(new Node("Empty")));
        Assert.Throws<ArgumentException>(() => Hitboxes.Raycast(Vector3.Zero, Vector3.Zero, 1, out _));
    }

    [Fact]
    public void Nodes_without_an_animator_carry_hitboxes_too()
    {
        var turret = new Node("Turret");
        var barrel = new Node("Barrel");
        barrel.Transform.Position = new(0, 2, 0);
        turret.Add(barrel);
        _scene.Root.Add(turret);
        Hitboxes.Set(turret, new() { Name = "Barrel", Bone = "Barrel", Shape = HitboxShape.Capsule, Radius = 0.1f, Height = 2 });
        Assert.True(Hitboxes.Raycast(new Vector3(0, 2.8f, 5), -Vector3.UnitZ, 10, out var hit));
        Assert.Equal(4.9f, hit.Distance, 1e-3f);
        barrel.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
        Assert.False(Hitboxes.Raycast(new Vector3(0, 2.8f, 5), -Vector3.UnitZ, 10, out _));
        Assert.True(Hitboxes.Raycast(new Vector3(0.8f, 2, 5), -Vector3.UnitZ, 10, out _));
    }

    [Fact]
    public void Hitboxes_travel_with_the_scene()
    {
        var node = Character();
        var read = SceneSerializer.Load(SceneSerializer.Save(_scene), _ => null, _ => null).Root.Find("Mannequin")!.Components!.Hitboxes!;
        Assert.Equal(node.Components!.Hitboxes!.Shapes!, read.Shapes!);
    }

    [Fact]
    public void A_pick_meets_the_skin_where_the_pose_holds_it()
    {
        var node = Character(new(2, 0, 0), playing: true);
        Run(18);
        var instance = App.GetAnimator(node)!.Model;
        var data = _model.Meshes[0].Primitives[0].Data;
        var part = node.Find("Mannequin")!;
        var pose = new SkinPose(new Skeleton(_model, 0));
        pose.Sample(instance.Clips[1], 18 / 60f);
        var bounds = new SkinBounds(SkinSourceVertex.Pack(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(data.Vertices), System.Runtime.InteropServices.CollectionsMarshal.AsSpan(data.SkinWeights)));
        var posed = new PosedMesh(data, pose, bounds.Box(pose.JointMatrices, Matrix4x4.Identity), node.WorldMatrix);
        var shin = Vector3.Transform(new(0, -0.3f, 0), node.Find("LowerLeg.L")!.WorldMatrix);
        Assert.True(MathF.Abs(shin.Z) > 0.1f);

        var ray = new Ray(shin + new Vector3(-5, 0, 0), Vector3.UnitX);
        Assert.True(SceneQueries.RaycastWith(node, each => each == part ? new(posed) : null, ray, out var hit, 20, RaycastPrecision.Triangles, false));
        Assert.True(Hitboxes.Raycast(ray, 20, out var box));
        Assert.Equal(box.Distance, hit.Distance, 0.04f);
        Assert.True(hit.Normal.X < -0.8f);
        // Where the leg was modelled there is nothing now.
        Assert.False(SceneQueries.RaycastWith(node, each => each == part ? new(posed) : null, new(new(-5, shin.Y, 0), Vector3.UnitX), out _, 6.8f, RaycastPrecision.Triangles, false));
    }

    [Fact]
    public async Task The_editor_makes_hitboxes_from_the_model_and_sizes_one_again()
    {
        var path = Directory.CreateTempSubdirectory("vultured-hitbox-project-").FullName;
        try
        {
            var project = new Workspace(path);
            project.Initialize("Shooter", demo: false);
            File.WriteAllBytes(Path.Combine(project.Assets, "Man.glb"), SkinnedGltfFixture.Glb());
            var tools = new EditorTools(project);
            async Task<JsonElement> Call(string operation, object arguments) => JsonSerializer.SerializeToElement(
                await tools.Execute(operation, JsonSerializer.SerializeToElement(arguments, Workspace.Json), CancellationToken.None), Workspace.Json);

            var id = Guid.Empty;
            project.Edit("Main", null, scene => id = new Player.ProjectAssets(project.Assets).Instantiate(scene, "Man.glb").Id);
            await Call("hitbox_fit", new { scene = "Main", nodeId = id });
            var node = SceneEditing.Find(project.Load("Main").Scene, id);
            var made = node.Components!.Hitboxes!.Shapes!;
            Assert.NotEmpty(made);
            Assert.All(made, shape => Assert.NotNull(node.Find(shape.Bone)));

            await Call("component_set", new { scene = "Main", nodeId = id, component = "hitboxes", settings = new { shapes = new[] { made[0] with { Radius = 9, Height = 20, BoxSize = new(9), Group = "Core" } } } });
            await Call("hitbox_fit", new { scene = "Main", nodeId = id, name = made[0].Name });
            var again = Assert.Single(SceneEditing.Find(project.Load("Main").Scene, id).Components!.Hitboxes!.Shapes!);
            Assert.Equal("Core", again.Group);
            Assert.Equal((made[0].Radius, made[0].Height, made[0].BoxSize), (again.Radius, again.Height, again.BoxSize));
            await Assert.ThrowsAsync<ArgumentException>(() => Call("hitbox_fit", new { scene = "Main", nodeId = id, name = "Nose" }));
        }
        finally { Directory.Delete(path, recursive: true); }
    }

    [Fact]
    public void Distances_agree_with_points_sampled_on_the_shapes()
    {
        var random = new Random(5);
        Vector3 Any(float size) => new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f) * size;
        RoundedBox Shape(Vector3 at) => new(at, Quaternion.Normalize(new(Any(2), random.NextSingle())), random.Next(3) switch
        {
            0 => Vector3.Abs(Any(1)) + new Vector3(0.05f), 1 => new(0, random.NextSingle(), 0), _ => default,
        }, random.Next(2) * 0.3f);
        for (var pair = 0; pair < 200; pair++)
        {
            var (a, b) = (Shape(Any(4)), Shape(Any(4)));
            var distance = a.Distance(b, out var point, out var normal);
            Assert.Equal(distance, b.Distance(a, out _, out _), 1e-3f);
            // Walks from one to the other by turns, which ends at the two nearest points of convex shapes.
            var (p, q) = (a.Center, b.Center);
            for (var step = 0; step < 3000; step++) (p, q) = (Core(a, q), Core(b, p));
            var expected = MathF.Max(0, Vector3.Distance(p, q) - a.Radius - b.Radius);
            Assert.True(MathF.Abs(expected - distance) < 5e-3f, $"pair {pair}: {distance}, sampled {expected}");
            if (distance > 0.01f) Assert.Equal(distance, Vector3.Distance(point, Core(b, point)) - b.Radius, 5e-3f);
        }

        static Vector3 Core(in RoundedBox shape, Vector3 at) => shape.Center + Vector3.Transform(
            Vector3.Clamp(Vector3.Transform(at - shape.Center, Quaternion.Conjugate(shape.Rotation)), -shape.Half, shape.Half), shape.Rotation);
    }

    [Fact]
    public void Two_characters_under_one_component_are_both_hit()
    {
        var squad = _scene.Root.Add(new Node("Squad"));
        var shapes = new List<HitboxSettings>();
        foreach (var x in new[] { 0f, 40f })
        {
            var man = Character(new(x, 0, 0), playing: true);
            shapes.AddRange(man.Components!.Hitboxes!.Shapes!.Where(shape => shape.Bone == "Head"));
            man.Components = man.Components with { Hitboxes = null };
            man.Find("Head")!.Name = $"Head {x}";
            squad.Add(man);
        }
        for (var index = 0; index < 2; index++) shapes[index] = shapes[index] with { Bone = $"Head {index * 40}", Name = $"Head {index * 40}" };
        squad.Components = new() { Hitboxes = new() { Shapes = [.. shapes] } };
        Run(3);
        foreach (var x in new[] { 0f, 40f })
        {
            Assert.True(Hitboxes.Raycast(squad.Find($"Head {x}")!.WorldMatrix.Translation + new Vector3(0, 0.1f, 5), -Vector3.UnitZ, 10, out var hit));
            Assert.Equal($"Head {x}", hit.Bone);
        }
    }

    [Fact]
    public void A_hitbox_far_out_on_a_bone_is_hit_there()
    {
        var node = Character(playing: true);
        var tip = node.Find("LowerArm.R")!.Add(new Node("Tip"));
        tip.Transform.Position = new(0, -2.5f, 0);
        Hitboxes.Set(node, new() { Name = "Spear", Bone = "Tip", Shape = HitboxShape.Sphere, Radius = 0.1f });
        Run(5);
        var at = tip.WorldMatrix.Translation;
        Assert.True(Hitboxes.Raycast(at + new Vector3(0, 0, 5), -Vector3.UnitZ, 10, out var hit));
        Assert.Equal(("Spear", 4.9f), (hit.Name, MathF.Round(hit.Distance, 2)));
    }

    [Fact]
    public void Something_new_in_the_scene_does_not_look_for_every_bone_again()
    {
        var node = Character(new(100, 0, 0), playing: true);
        Run(3);
        // The first shot at a character may come after something else was added in the same frame.
        var gone = _scene.Root.Add(new Node("Bullet"));
        Assert.False(Hitboxes.Raycast(Vector3.UnitY, -Vector3.UnitZ, 10, out _));
        var allocated = long.MaxValue;
        for (var shot = 0; shot < 5; shot++)
        {
            if (shot % 2 == 0) _scene.Root.Remove(gone); else _scene.Root.Add(gone);
            var before = Garbage.Mark();
            Hitboxes.Raycast(Vector3.UnitY, -Vector3.UnitZ, 10, out _);
            allocated = Math.Min(allocated, Garbage.Since(before));
        }
        // The bones of twelve hitboxes would be several kilobytes.
        Assert.InRange(allocated, 0, 1000);

        // A change to the character itself counts.
        node.Find("Head")!.Name = "Skull";
        Assert.False(Hitboxes.Raycast(node.Find("Skull")!.WorldMatrix.Translation + new Vector3(0, 0.1f, 5), -Vector3.UnitZ, 10, out var hit) && hit.Bone == "Head");
    }
}
