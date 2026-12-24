using System.Numerics;
using Vultured.Physics;

namespace Vultured.Tests;

/// <summary>Breakable objects in a running scene: what hits, explosions and scripts take off them, and where it goes.</summary>
[Collection("Physics")]
public sealed class BreakableTests : IDisposable
{
    private const float Frame = 1f / 60;

    private sealed class Listener : Behaviour
    {
        public List<BreakEvent> Breaks { get; } = [];
        public override void OnBreak(BreakEvent broken) => Breaks.Add(broken);
    }

    private readonly ScriptAssembly _scripts = new(Type.EmptyTypes);
    private readonly Time _time = new();
    private readonly Scene _scene = new();
    private readonly string _saves = Directory.CreateTempSubdirectory("vultured-breakable-tests").FullName;
    private readonly SceneRuntime _runtime;

    public BreakableTests() => _runtime = Start(_scene);

    private SceneRuntime Start(Scene scene) => new(null!, scene, null, new() { Saves = new(new SaveGames(new FileSaveStorage(_saves))) }, isolatedWidgets: true, sharedScripts: _scripts);

    private AppServices App => _runtime.App;

    public void Dispose()
    {
        _runtime.Dispose();
        _scripts.Unload();
        Directory.Delete(_saves, recursive: true);
    }

    private void Run(float seconds)
    {
        for (var frame = 0; frame < MathF.Round(seconds / Frame); frame++)
        {
            _time.Advance(Frame);
            _runtime.Update(_time);
        }
    }

    private static readonly FractureData Slab = FractureData.Create(FractureTests.Box(new(2, 2, 0.1f)), new() { Pieces = 40, Seed = 1 });
    private static readonly FractureData Crate = FractureData.Create(FractureTests.Box(new(1)), new() { Pieces = 16, Seed = 2 });

    private Node Wall(BreakableSettings? settings = null, Vector3? position = null)
    {
        App.Breakables.Register("slab", Slab);
        var node = new Node("Wall")
        {
            Components = new() { MeshRenderer = new(), Body = new() { BoxSize = new(2, 2, 0.1f) }, Breakable = (settings ?? new()) with { Fracture = "slab" } },
        };
        node.Transform.Position = position ?? new(0, 1, 0);
        return App.Spawn(node);
    }

    private Node Box(Vector3 position, BreakableSettings? settings = null, float mass = 20)
    {
        App.Breakables.Register("crate", Crate);
        var node = new Node("Crate")
        {
            Components = new()
            {
                MeshRenderer = new(), Body = new() { Motion = BodyMotion.Dynamic, Mass = mass }, Breakable = (settings ?? new()) with { Fracture = "crate" },
            },
        };
        node.Transform.Position = position;
        return App.Spawn(node);
    }

    private Node Floor() => App.Spawn(new Node("Floor") { Components = new() { Body = new() { BoxSize = new(40, 1, 40), Offset = new(0, -0.5f, 0) } } });

    private Node Ball(Vector3 position, Vector3 velocity, float mass = 5)
    {
        var node = new Node("Ball") { Components = new() { Body = new() { Motion = BodyMotion.Dynamic, Shape = BodyShape.Sphere, Radius = 0.15f, Mass = mass, GravityScale = 0, CollisionDetection = CollisionDetection.Continuous } } };
        node.Transform.Position = position;
        App.Spawn(node);
        App.GetBody(node)!.LinearVelocity = velocity;
        return node;
    }

    [PhysXFact]
    public void A_script_breaks_the_pieces_near_a_hit_off()
    {
        var wall = Wall();
        var listener = App.AddBehaviour<Listener>(wall);
        var breakable = App.GetBreakable(wall)!;
        Run(Frame);
        Assert.False(breakable.IsBroken);
        Assert.Equal(40, breakable.Attached.Count);

        var released = breakable.Hit(new(0, 1.2f, 0), new(0, 0, -60));

        Assert.InRange(released, 1, 20);
        Assert.True(breakable.IsBroken);
        Assert.Equal(40 - released, breakable.Attached.Count);
        var broken = Assert.Single(listener.Breaks);
        Assert.Equal((new Vector3(0, 1.2f, 0), new Vector3(0, 0, -60), null, null), (broken.Point, broken.Impulse, broken.By, broken.From));
        Assert.Equal(released, broken.Pieces.Count);
        Assert.Empty(broken.Pieces.Intersect(breakable.Attached));
        Assert.Equal(App.Breakables.Debris, broken.Debris);
        // The hit pushes them on, away from where it came.
        Run(Frame);
        Assert.All(broken.Debris, node => Assert.True(App.GetBody(node)!.LinearVelocity.Z <= 0));
        Assert.Contains(broken.Debris, node => App.GetBody(node)!.LinearVelocity.Z < -0.3f);
        // What is left stands, with a hull for each piece and a hole where the others were.
        var body = App.GetBody(wall)!;
        Assert.Equal(breakable.Attached.Count, body.Colliders.Count(collider => collider.Enabled));
        Run(1);
        Assert.False(App.Physics.Raycast(new(new(0, 1.2f, 1), -Vector3.UnitZ), 2, out _));
        Assert.True(App.Physics.Raycast(new(new(0.9f, 0.1f, 1), -Vector3.UnitZ), 2, out var hit));
        Assert.Same(body, hit.Body);
    }

    [PhysXFact]
    public void The_mesh_gives_way_to_nodes_that_draw_the_pieces()
    {
        var wall = Wall(new() { InteriorMaterial = "material:brick" });
        var breakable = App.GetBreakable(wall)!;
        Assert.False(wall.IsInPieces);
        breakable.Hit(new(0, 1.2f, 0), new(0, 0, -60));

        Assert.True(wall.IsInPieces);
        Assert.Equal(breakable.Attached.Count, wall.Children.Count);
        Assert.All(wall.Children, piece =>
        {
            Assert.True(piece.Transient);
            Assert.NotNull(piece.Children[0].MeshRenderer!.Mesh);
            Assert.Equal("material:brick", piece.Children[0].Components!.MeshRenderer!.Material);
        });
        // The pieces of debris are drawn where they were in the wall.
        foreach (var debris in _scene.Breakables.Debris)
            foreach (var (piece, view) in debris.Views)
                Assert.True(Vector3.Distance(Vector3.Transform(Slab.Pieces[piece].Center, view.WorldMatrix), Slab.Pieces[piece].Center + new Vector3(0, 1, 0)) < 1e-3f);
        breakable.Repair();
        Assert.False(wall.IsInPieces);
        Assert.Empty(wall.Children);
    }

    [PhysXFact]
    public void Weak_hits_add_up_and_very_weak_ones_do_nothing()
    {
        var wall = Wall(new() { Strength = 100, DamageThreshold = 0.3f });
        var breakable = App.GetBreakable(wall)!;
        var point = new Vector3(0, 1.5f, 0);

        for (var hit = 0; hit < 20; hit++) Assert.Equal(0, breakable.Hit(point, new(0, 0, -29)));
        Assert.Equal(0, breakable.Damage);
        Assert.Equal(0, breakable.Hit(point, new(0, 0, -40)));
        Assert.Equal(0.4f, breakable.Damage, 3);
        Assert.Equal(0, breakable.Hit(point, new(0, 0, -40)));
        Assert.True(breakable.Hit(point, new(0, 0, -40)) > 0);
    }

    [PhysXFact]
    public void A_ball_flies_through_a_pane_and_breaks_it()
    {
        var wall = Wall(new() { Strength = 10, Density = 200 });
        var listener = App.AddBehaviour<Listener>(wall);
        var ball = Ball(new(0, 1.3f, 2), new(0, 0, -15));

        Run(0.6f);

        Assert.NotEmpty(listener.Breaks);
        Assert.Same(ball, listener.Breaks[0].By);
        Assert.InRange(listener.Breaks[0].Point.Z, 0.04f, 0.12f);
        Assert.True(listener.Breaks[0].Impulse.Z < -10);
        Assert.True(ball.Transform.Position.Z < -1, $"the ball is at {ball.Transform.Position}");
        Assert.InRange(App.GetBody(ball)!.LinearVelocity.Z, -15, -4);
        Assert.NotEmpty(App.GetBreakable(wall)!.Attached);
    }

    [PhysXFact]
    public void A_ball_that_is_too_light_bounces_off()
    {
        var wall = Wall(new() { Strength = 200 });
        var ball = Ball(new(0, 1.3f, 1), new(0, 0, -15));
        Run(0.5f);
        Assert.False(App.GetBreakable(wall)!.IsBroken);
        Assert.True(ball.Transform.Position.Z > 0);
    }

    [PhysXFact]
    public void Weight_that_rests_on_an_object_does_not_wear_it_down()
    {
        // A table top with a box on it whose weight in one step is above the damage threshold.
        var table = Wall(new() { AnchorSides = AnchorSides.Left | AnchorSides.Right });
        table.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
        App.GetBody(table)!.SetPose(table.Transform.Position, table.Transform.Rotation);
        var box = new Node("Safe") { Components = new() { Body = new() { Motion = BodyMotion.Dynamic, BoxSize = new(0.5f), Mass = 120 } } };
        box.Transform.Position = new(0, 1.301f, 0);
        App.Spawn(box);
        Run(3);
        Assert.False(App.GetBreakable(table)!.IsBroken);
        Assert.Equal(0, App.GetBreakable(table)!.Damage);
        Assert.InRange(box.Transform.Position.Y, 1.28f, 1.31f);

        // Dropped from half a metre it goes through.
        App.GetBody(box)!.SetPose(new(0, 1.8f, 0), Quaternion.Identity);
        App.GetBody(box)!.WakeUp();
        Run(1);
        Assert.True(App.GetBreakable(table)!.IsBroken);
    }

    [PhysXFact]
    public void Debris_that_breaks_again_keeps_its_mass()
    {
        App.Breakables.Register("slab", Slab);
        var slab = new Node("Door")
        {
            Components = new() { MeshRenderer = new(), Body = new() { Motion = BodyMotion.Dynamic, BoxSize = new(2, 2, 0.1f), Mass = 20 }, Breakable = new() { Fracture = "slab", Density = 5000 } },
        };
        slab.Transform.Position = new(0, 50, 0);
        App.Spawn(slab);
        var breakable = App.GetBreakable(slab)!;
        // A cut a little off the middle: the smaller half comes off in one part.
        for (var x = -1f; x <= 1; x += 0.2f) breakable.Break(new(x, 50.2f, 0), 0.06f);
        var part = _scene.Breakables.Debris.MaxBy(static debris => debris.Pieces.Count)!;
        Assert.True(part.Pieces.Count > 3);
        var before = part.Body!.Mass;
        Assert.InRange(before, 2, 10);

        var pieces = part.Pieces.ToHashSet();
        _scene.Breakables.Cut(part, part.Pose.Position, 5, default);
        var after = _scene.Breakables.Debris.Where(debris => debris.Pieces.TrueForAll(pieces.Contains)).Sum(static debris => debris.Body!.Mass);
        Assert.InRange(after, before * 0.95f, before * 1.05f);
    }

    [PhysXFact]
    public void The_largest_part_of_a_spinning_object_keeps_the_motion_of_its_place()
    {
        var crate = Box(new(0, 50, 0), new() { AnchorSides = AnchorSides.None });
        var body = App.GetBody(crate)!;
        body.AngularVelocity = new(0, 3, 0);
        // A corner comes off, and the middle of what is left lies on the other side.
        Assert.InRange(App.GetBreakable(crate)!.Break(new(0.5f, 50.5f, 0.5f), 0.4f), 1, 7);
        var middle = body.CenterOfMass - new Vector3(0, 50, 0);
        Assert.True(middle.Length() > 0.01f, $"{middle}");
        var expected = Vector3.Cross(new(0, 3, 0), middle);
        Assert.True(Vector3.Distance(expected, body.LinearVelocity) < 0.01f, $"{body.LinearVelocity} instead of {expected}");
    }

    [PhysXFact]
    public void An_object_of_the_scene_file_breaks_once_a_script_registers_its_fracture()
    {
        var wall = new Node("Wall") { Components = new() { MeshRenderer = new(), Body = new() { BoxSize = new(2, 2, 0.1f) }, Breakable = new() { Fracture = "late" } } };
        _scene.Root.Add(wall);
        Run(0.1f);
        Assert.Equal(0, App.GetBreakable(wall)!.PieceCount);
        App.Breakables.Register("late", Slab);
        Assert.Equal(40, App.GetBreakable(wall)!.PieceCount);
        Assert.True(App.GetBreakable(wall)!.Shatter() > 0);
    }

    [PhysXFact]
    public void Anchors_keep_what_hangs_on_them_standing()
    {
        var wall = Wall(new() { AnchorSides = AnchorSides.Bottom });
        var breakable = App.GetBreakable(wall)!;
        // A cut right through the middle: the upper half has nothing to stand on.
        for (var x = -1f; x <= 1; x += 0.2f) breakable.Break(new(x, 1, 0), 0.06f);

        Assert.All(breakable.Attached, piece => Assert.True(Slab.Pieces[piece].Min.Y < 0));
        Assert.Contains(breakable.Attached, breakable.IsAnchored);
        // It fell off in one part, not in pieces.
        Assert.Contains(_scene.Breakables.Debris, debris => debris.Pieces.Count > 5);

        Assert.True(breakable.Shatter() > 0);
        Assert.All(breakable.Attached, piece => Assert.True(breakable.IsAnchored(piece)));
        Assert.Equal(Enumerable.Range(0, 40).Count(breakable.IsAnchored), breakable.Attached.Count);
    }

    [PhysXFact]
    public void A_script_anchors_single_pieces()
    {
        var wall = Wall(new() { AnchorSides = AnchorSides.None });
        var breakable = App.GetBreakable(wall)!;
        breakable.SetAnchored(7, true);
        breakable.SetAnchored(3, true);
        breakable.SetAnchored(7, false);
        breakable.SetAnchored(11, true);
        Assert.Equal([3, 11], breakable.Settings.Anchors);

        breakable.Shatter();
        Assert.Equal([3, 11], breakable.Attached);
        Assert.Throws<ArgumentOutOfRangeException>(() => breakable.SetAnchored(40, true));
    }

    [PhysXFact]
    public void A_crate_breaks_when_it_falls_far_and_its_parts_keep_its_speed_and_mass()
    {
        Floor();
        var near = Box(new(-5, 0.7f, 0), new() { Strength = 100 });
        var far = Box(new(5, 6, 0), new() { Strength = 100 });
        var listener = App.AddBehaviour<Listener>(far);
        Run(2);

        Assert.False(App.GetBreakable(near)!.IsBroken);
        Assert.NotEmpty(listener.Breaks);
        var mass = _scene.Breakables.Debris.Sum(debris => App.GetBody(debris.Node)!.Mass);
        var body = App.GetBody(far)!;
        if (!body.IsKinematic) mass += body.Mass;
        // The hulls are a little smaller than the pieces.
        Assert.InRange(mass, 18, 20.5f);
        Assert.All(App.Breakables.Debris, node => Assert.InRange(node.Transform.Position.Y, 0, 2));
    }

    [PhysXFact]
    public void What_comes_off_a_moving_object_moves_on_with_it()
    {
        var crate = Box(new(0, 50, 0), new() { AnchorSides = AnchorSides.None });
        var body = App.GetBody(crate)!;
        (body.LinearVelocity, body.AngularVelocity) = (new(6, 0, 0), new(0, 2, 0));
        App.GetBreakable(crate)!.Shatter();

        Assert.Equal(16, App.Breakables.Debris.Count);
        Assert.Empty(App.GetBreakable(crate)!.Attached);
        Assert.All(App.Breakables.Debris, node =>
        {
            var part = App.GetBody(node)!;
            var expected = new Vector3(6, 0, 0) + Vector3.Cross(new(0, 2, 0), part.Position - new Vector3(0, 50, 0));
            Assert.True(Vector3.Distance(expected, part.LinearVelocity) < 0.05f, $"{part.LinearVelocity} instead of {expected}");
            Assert.Equal(2, part.AngularVelocity.Y, 3);
        });
        Run(0.5f);
        // Nothing is left to fall.
        Assert.Equal(50, crate.Transform.Position.Y, 2);
    }

    [PhysXFact]
    public void An_explosion_breaks_what_it_reaches_and_throws_the_pieces()
    {
        var (near, away) = (Wall(), Wall(position: new(0, 1, -20)));
        App.Explode(new(0, 1, 0.5f), 3, 200);

        Assert.True(App.GetBreakable(near)!.IsBroken);
        Assert.False(App.GetBreakable(away)!.IsBroken);
        Run(Frame);
        Assert.Contains(App.Breakables.Debris, node => App.GetBody(node)!.LinearVelocity.Z < -1);
    }

    [PhysXFact]
    public void Debris_goes_after_its_time_and_the_oldest_beyond_the_budget()
    {
        Floor();
        var wall = Wall(new() { DebrisLifetime = 2, DebrisFade = 0.5f });
        App.GetBreakable(wall)!.Shatter();
        var count = App.Breakables.Debris.Count;
        Assert.True(count > 10);
        Run(1.9f);
        Assert.Equal(count, App.Breakables.Debris.Count);
        Run(0.4f);
        Assert.All(App.Breakables.Debris, node => Assert.InRange(node.Transform.Scale.X, 0.01f, 0.95f));
        Run(0.5f);
        Assert.Empty(App.Breakables.Debris);

        _scene.DebrisBudget = 5;
        App.GetBreakable(wall)!.Repair();
        App.GetBreakable(wall)!.Shatter();
        Run(0.5f);
        Assert.Equal(5, App.Breakables.Debris.Count);
        App.Breakables.ClearDebris();
        Assert.Empty(App.Breakables.Debris);
    }

    [PhysXFact]
    public void Repair_puts_the_node_and_its_body_back()
    {
        var crate = Box(new(0, 5, 0));
        var body = App.GetBody(crate)!;
        var breakable = App.GetBreakable(crate)!;
        breakable.Shatter();
        Assert.True(body.IsKinematic);

        breakable.Repair();

        Assert.False(breakable.IsBroken);
        Assert.Empty(App.Breakables.Debris);
        Assert.False(body.IsKinematic);
        Assert.Equal(20, body.Mass, 2);
        Assert.IsType<ColliderShape.Box>(Assert.Single(body.Colliders).Shape);
        Assert.True(body.Colliders[0].Enabled);
        Run(0.2f);
        Assert.True(crate.Transform.Position.Y < 5);
        Assert.Equal(16, breakable.Shatter());
    }

    [PhysXFact]
    public void Nothing_is_left_behind_when_nodes_and_components_go()
    {
        var before = (_runtime.TrackedNodes, _scene.Root.Children.Count);
        var wall = Wall();
        App.GetBreakable(wall)!.Shatter();
        // Its debris outlives it, until the debris goes too.
        App.Destroy(wall);
        Assert.NotEmpty(App.Breakables.Debris);
        Run(0.1f);
        App.Destroy(App.Breakables.Debris[0]);
        App.Breakables.ClearDebris();
        Assert.Equal(before, (_runtime.TrackedNodes, _scene.Root.Children.Count));

        var other = Wall();
        App.GetBreakable(other)!.Shatter();
        other.Components = other.Components! with { Breakable = null };
        Assert.Null(App.GetBreakable(other));
        Assert.True(App.GetBody(other)!.Colliders[0].Enabled);
        Assert.DoesNotContain(other.Children, child => child.Transient);
    }

    [PhysXFact]
    public void A_mesh_is_fractured_from_script_and_gets_the_component()
    {
        var node = new Node("Vase", App.CreateMesh(MeshData.Sphere(0.5f, 24, 12)), null);
        node.Components = node.Components! with { Body = new() { Shape = BodyShape.Sphere } };
        App.Spawn(node);

        var data = App.Breakables.Fracture(node, new() { Pieces = 12, Seed = 3 });

        Assert.Equal(12, data.Pieces.Count);
        Assert.Same(data, App.GetBreakable(node)!.Fracture);
        Assert.Throws<InvalidOperationException>(() => App.Breakables.Fracture(App.Spawn(new Node("Empty"))));
        App.GetBreakable(node)!.Settings = App.GetBreakable(node)!.Settings with { AnchorSides = AnchorSides.None };
        Assert.Equal(12, App.GetBreakable(node)!.Shatter(new(0, 5, 0)));
        Assert.Throws<ArgumentException>(() => App.GetBreakable(node)!.Settings = new() { Strength = -1 });
    }

    [PhysXFact]
    public void Chunks_come_off_whole()
    {
        var data = FractureData.Create(FractureTests.Box(new(2, 2, 0.1f)), new() { Pieces = 48, Chunks = 8, Seed = 5 });
        var wall = Wall();
        var breakable = App.GetBreakable(wall)!;
        breakable.Fracture = data;
        breakable.Settings = breakable.Settings with { Strength = 50, ChunkStrength = 10, Radius = 0.05f };

        Assert.True(breakable.Hit(new(0, 1.8f, 0), new(0, 0, -60)) > 1);

        var debris = Assert.Single(_scene.Breakables.Debris);
        Assert.Single(debris.Pieces.Select(piece => data.Pieces[piece].Chunk).Distinct());
        Assert.Equal(data.Pieces.Count(piece => piece.Chunk == data.Pieces[debris.Pieces[0]].Chunk), debris.Pieces.Count);
    }

    [PhysXFact]
    public void The_surface_sounds_and_throws_its_prefab()
    {
        App.Surfaces.Types.Register("glass", new() { Breaks = new() { Clips = ["crash.wav"], MinVolume = 1 }, BreakPrefab = "dust" });
        App.Prefabs.Register("dust", new Node("Dust"));
        var effects = new List<SurfaceEffect>();
        App.Surfaces.Played += effects.Add;
        var wall = Wall(new() { Surface = "glass" });

        App.GetBreakable(wall)!.Hit(new(0, 1.2f, 0), new(0, 0, -60));

        var effect = Assert.Single(effects);
        Assert.Equal((SurfaceEffectKind.Break, "glass", "crash.wav"), (effect.Kind, effect.Surface!.Key, effect.Clip));
        Assert.Equal("Dust", effect.Prefab!.Name);
        Assert.Same(wall, effect.Node);
        // A hit three times as strong as it needs is not louder than the file, and one without a hit is not silent.
        Assert.Equal(1, effect.Volume);
        effects.Clear();
        App.GetBreakable(wall)!.Shatter();
        Assert.Equal(1, Assert.Single(effects).Volume);
    }

    [PhysXFact]
    public async Task A_save_brings_the_broken_state_back()
    {
        Floor();
        var wall = Wall(new() { DebrisLifetime = 0 });
        wall.Components = wall.Components! with { Saveable = new() };
        var whole = Wall(position: new(8, 1, 0));
        whole.Components = whole.Components! with { Saveable = new() };
        var breakable = App.GetBreakable(wall)!;
        breakable.Hit(new(0, 1.2f, 0), new(0, 0, -60));
        Run(0.5f);
        var (attached, damage) = (breakable.Attached.ToArray(), breakable.Damage);
        var lying = _scene.Breakables.Debris.Select(debris => (Pieces: string.Join(",", debris.Pieces), App.GetBody(debris.Node)!.Position)).ToArray();
        await App.Saves.Save("broken");

        breakable.Shatter();
        App.GetBreakable(whole)!.Shatter();
        var load = App.Saves.Load("broken");
        _time.Advance(Frame);
        _runtime.Simulate(_time);
        await load;

        Assert.Equal(attached, breakable.Attached);
        Assert.Equal(damage, breakable.Damage, 3);
        Assert.False(App.GetBreakable(whole)!.IsBroken);
        var back = _scene.Breakables.Debris.ToDictionary(debris => string.Join(",", debris.Pieces), debris => App.GetBody(debris.Node)!.Position);
        Assert.Equal(lying.Length, back.Count);
        Assert.All(lying, item => Assert.True(Vector3.Distance(item.Position, back[item.Pieces]) < 0.2f));
        Assert.Equal(attached.Length, App.GetBody(wall)!.Colliders.Count(collider => collider.Enabled));
    }

    [PhysXFact]
    public async Task An_object_that_lay_in_pieces_gets_the_speed_of_the_save()
    {
        var crate = Box(new(0, 50, 0), new() { AnchorSides = AnchorSides.None });
        crate.Components = crate.Components! with { Saveable = new() };
        App.GetBody(crate)!.LinearVelocity = new(6, 0, 0);
        App.GetBreakable(crate)!.Break(new(0.5f, 50.5f, 0.5f), 0.1f);
        await App.Saves.Save("flying");
        App.GetBreakable(crate)!.Shatter();
        Run(0.1f);
        var load = App.Saves.Load("flying");
        _time.Advance(Frame);
        _runtime.Simulate(_time);
        await load;
        Assert.InRange(App.GetBody(crate)!.LinearVelocity.X, 5.5f, 6.5f);
    }

    [PhysXFact]
    public void A_pooled_instance_comes_back_whole()
    {
        App.Breakables.Register("slab", Slab);
        App.Prefabs.Register("wall", new Node("Wall") { Components = new() { MeshRenderer = new(), Body = new() { BoxSize = new(2, 2, 0.1f) }, Breakable = new() { Fracture = "slab" } } });
        var first = App.Prefabs.Spawn("wall", new(0, 1, 0));
        App.GetBreakable(first)!.Shatter();
        App.Prefabs.Despawn(first);
        App.Breakables.ClearDebris();

        var again = App.Prefabs.Spawn("wall", new(0, 1, 0));

        Assert.Same(first, again);
        Assert.False(again.IsInPieces);
        Assert.Empty(again.Children);
        Assert.False(App.GetBreakable(again)!.IsBroken);
        Assert.True(App.GetBreakable(again)!.Shatter() > 0);
    }

    // The browser's way, which needs no native physics.
    [PhysXFact]
    public void Without_rigid_bodies_the_pieces_fall_and_come_to_rest_on_the_floor()
    {
        var web = new WebPhysics(() => [_scene]);
        _scene.Breakables.Connect(App, new LooseFragments(web));
        Floor();
        var wall = Wall();
        var breakable = App.GetBreakable(wall)!;
        Assert.NotNull(web.Raycast(new(new(0, 1.2f, 1), -Vector3.UnitZ), 2));

        Assert.True(breakable.Hit(new(0, 1.2f, 0), new(0, 0, -60)) > 0);

        Assert.Null(web.Raycast(new(new(0, 1.2f, 1), -Vector3.UnitZ), 2));
        Assert.Same(wall, web.Raycast(new(new(0.9f, 0.1f, 1), -Vector3.UnitZ), 2)!.Value.Node);
        LooseFragments.Explode(_scene.Breakables, web, new(0, 1, 0.5f), 3, 30, uint.MaxValue, lineOfSight: false);
        for (var step = 0; step < 300; step++) LooseFragments.Step(_scene.Breakables, Frame);

        Assert.All(_scene.Breakables.Debris, debris =>
        {
            Assert.True(((LooseBody)debris.Body!).IsAsleep, $"{debris.Node.Transform.Position} moves by {debris.Body.Linear}, {debris.Body.Angular}");
            var lowest = debris.Pieces.SelectMany(piece => debris.Data.Pieces[piece].Hull.Vertices).Min(vertex => debris.ToWorld(vertex.Position).Y);
            Assert.InRange(lowest, -0.05f, 0.05f);
            Assert.InRange(debris.Node.Transform.Position.Length(), 0, 15);
        });
        Assert.Contains(_scene.Breakables.Debris, debris => debris.Node.Transform.Position.Z < -0.5f);
    }

    [Fact]
    public void Settings_and_the_budget_are_saved_with_the_scene()
    {
        var settings = new BreakableSettings
        {
            Fracture = "Models/wall.fracture", InteriorMaterial = "material:Materials/brick.material.json", Strength = 80, ChunkStrength = 2, Radius = 0.7f, DamageThreshold = 0.5f,
            AnchorSides = AnchorSides.Bottom | AnchorSides.Left, Anchors = [2, 5], Density = 2400, Surface = "Surfaces/brick.surfacetype", DebrisLifetime = 4, DebrisFade = 2,
        };
        var scene = new Scene { DebrisBudget = 60 };
        scene.Root.Add(new Node("Wall") { Components = new() { Breakable = settings } });

        var loaded = SceneSerializer.Load(SceneSerializer.Save(scene), _ => null, _ => null);

        Assert.Equal(60, loaded.DebrisBudget);
        Assert.Equal(settings, loaded.Root.Children[0].Components!.Breakable);
        Assert.Throws<ArgumentException>(() => (settings with { DamageThreshold = 2 }).Validate());
    }
}
