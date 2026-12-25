using System.Numerics;
using System.Text.Json;
using Vultured.Editor;
using Vultured.Physics;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>Dropping, scattering and snapping objects in an authored scene, through the editor's commands.</summary>
[Collection("Physics")]
public sealed class PhysicsPlacementTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("vultured placement ");
    private readonly Workspace _project;
    private readonly ProjectAssets _assets;

    public PhysicsPlacementTests()
    {
        _project = new(Path.Combine(_root.FullName, "Game"));
        _project.Initialize("Game", demo: false);
        _assets = new(_project.Assets);
    }

    public void Dispose() => _root.Delete(recursive: true);

    /// <summary>What the command changed in the scene.</summary>
    private async Task<JsonElement> Call(string operation, object arguments) =>
        JsonSerializer.SerializeToElement(await new EditorTools(_project).Execute(operation, JsonSerializer.SerializeToElement(arguments, Workspace.Json), CancellationToken.None), Workspace.Json).GetProperty("changed");

    private void Author(Action<Scene> edit) => _project.Edit("Main", null, scene => { edit(scene); return true; });
    private Node Find(Guid id) => SceneEditing.Find(_project.Load("Main").Scene, id);

    private static Node Add(Node parent, string name, string mesh, Vector3 position, BodySettings? body)
    {
        var node = parent.Add(new Node(name) { Components = new() { MeshRenderer = new() { Mesh = mesh, Material = "builtin:Default" }, Body = body } });
        node.Transform.Position = position;
        return node;
    }

    private static void Floor(Scene scene) => Add(scene.Root, "Floor", "builtin:Cube", new(0, -0.5f, 0), new() { BoxSize = Vector3.One }).Transform.Scale = new(40, 1, 40);

    private static string Outcome(JsonElement result, int index = 0) => result.GetProperty("nodes")[index].GetProperty("outcome").GetString()!;

    [PhysXFact]
    public async Task Props_settle_on_the_scene_which_does_not_move_and_keep_their_place_in_the_tree()
    {
        Guid crate = default, ball = default, table = default;
        Author(scene =>
        {
            Floor(scene);
            // A dynamic table stands still while other things land on it.
            table = Add(scene.Root, "Table", "builtin:Cube", new(0, 3, 0), new() { Motion = BodyMotion.Dynamic }).Id;
            var group = scene.Root.Add(new Node("Group"));
            group.Transform.Position = new(5, 1, 0);
            group.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1);
            group.Transform.Scale = new(2);
            crate = Add(group, "Crate", "builtin:Cube", new(0, 2, 0), new() { Motion = BodyMotion.Dynamic }).Id;
            ball = Add(scene.Root, "Ball", "builtin:Sphere", new(0, 5, 0), new() { Shape = BodyShape.Sphere }).Id;
        });

        var result = await Call("nodes_settle", new { scene = "Main", nodeIds = new[] { crate, ball } });

        Assert.Equal("Settled", Outcome(result));
        Assert.Equal(1, Find(crate).WorldMatrix.Translation.Y, 0.03f); // Twice as large, so its centre is a metre up.
        Assert.Equal(("Group", new Vector3(1)), (Find(crate).Parent!.Name, Find(crate).Transform.Scale));
        Assert.Equal(new Vector3(0, 3, 0), Find(table).Transform.Position);
        Assert.Equal(4, Find(ball).Transform.Position.Y, 0.05f);
    }

    [PhysXFact]
    public async Task Compound_and_decomposed_colliders_carry_the_object_they_describe()
    {
        Guid stool = default, arch = default;
        Author(scene =>
        {
            Floor(scene);
            // A seat with two legs 1 m long as colliders of nodes below it: it stands on them.
            var node = Add(scene.Root, "Stool", "builtin:Cube", new(0, 4, 0), new() { Motion = BodyMotion.Dynamic, BoxSize = new(1.4f, 0.2f, 1) });
            foreach (var x in new[] { -0.6f, 0.6f })
                node.Add(new Node("Leg") { Components = new() { Colliders = new() { Shapes = [new() { BoxSize = new(0.2f, 1, 1), Offset = new(x, -0.6f, 0) }] } } });
            stool = node.Id;
            arch = Add(scene.Root, "Ring", "builtin:Cylinder", new(5, 4, 0), new() { Shape = BodyShape.ConvexPieces }).Id;
        });

        await Call("nodes_settle", new { scene = "Main", nodeIds = new[] { stool, arch } });

        Assert.Equal(1.1f, Find(stool).Transform.Position.Y, 0.03f);
        Assert.Equal(-MeshData.Cylinder().Vertices.Min(vertex => vertex.Position.Y), Find(arch).Transform.Position.Y, 0.05f);
    }

    [PhysXFact]
    public async Task An_object_without_a_collider_falls_as_its_mesh_and_one_over_nothing_goes_back()
    {
        Guid vase = default, lost = default;
        Author(scene =>
        {
            Floor(scene);
            vase = Add(scene.Root, "Vase", "builtin:Cube", new(0, 3, 0), null).Id;
            lost = Add(scene.Root, "Lost", "builtin:Cube", new(100, 3, 0), null).Id;
            Add(scene.Root, "Drawn only", "builtin:Cube", new(100, 0, 0), null);
        });

        var result = await Call("nodes_settle", new { scene = "Main", nodeIds = new[] { vase, lost }, seconds = 3 });

        Assert.Equal(("Settled", "Fell"), (Outcome(result, 0), Outcome(result, 1)));
        Assert.Equal(0.5f, Find(vase).Transform.Position.Y, 0.03f);
        Assert.Equal(new Vector3(100, 3, 0), Find(lost).Transform.Position);
        Assert.Null(Find(vase).Components!.Body);

        // The cube under it has no collider, but it is drawn.
        result = await Call("nodes_settle", new { scene = "Main", nodeIds = new[] { lost }, meshes = true });
        Assert.Equal("Settled", Outcome(result));
        Assert.Equal(1, Find(lost).Transform.Position.Y, 0.03f);
    }

    [PhysXFact]
    public async Task Spin_turns_the_objects_and_the_seed_picks_the_result()
    {
        Guid crate = default;
        Author(scene => { Floor(scene); crate = Add(scene.Root, "Crate", "builtin:Cube", new(0, 4, 0), new()).Id; });

        async Task<(Vector3, Quaternion)> Drop(int seed, float spin)
        {
            Author(scene => (SceneEditing.Find(scene, crate).Transform.Position, SceneEditing.Find(scene, crate).Transform.Rotation) = (new(0, 4, 0), Quaternion.Identity));
            await Call("nodes_settle", new { scene = "Main", nodeIds = new[] { crate }, seed, spin });
            return (Find(crate).Transform.Position, Find(crate).Transform.Rotation);
        }

        var (straight, first, again, other) = (await Drop(1, 0), await Drop(1, 200), await Drop(1, 200), await Drop(2, 200));
        Assert.True(MathF.Abs(straight.Item2.W) > 0.999f);
        Assert.Equal(first, again);
        Assert.NotEqual(first, other);
        Assert.NotEqual(straight, first);
    }

    [PhysXFact]
    public async Task Copies_of_a_prefab_scatter_inside_the_circle_and_do_not_overlap()
    {
        Guid id = default;
        Author(scene => { Floor(scene); id = Add(scene.Root, "Crate", "builtin:Cube", new(30, 1, 0), new() { Motion = BodyMotion.Dynamic }).Id; });
        await Call("prefab_create", new { scene = "Main", nodeId = id, asset = "Crate.prefab.json" });
        var before = _project.Load("Main").Scene.Root.Children.Count;

        var result = await Call("nodes_scatter", new { scene = "Main", asset = _assets.ListPrefabs()[0], center = new[] { 2f, 0, 3 }, radius = 3, count = 12, spin = 40, seconds = 10 });

        var scene = _project.Load("Main").Scene;
        Assert.Equal(before + 12, scene.Root.Children.Count);
        var copies = result.GetProperty("nodes").EnumerateArray().Select(node => SceneEditing.Find(scene, node.GetProperty("nodeId").GetGuid())).ToArray();
        Assert.All(copies, copy => Assert.NotNull(copy.Prefab));
        Assert.All(copies, copy => Assert.True(Vector2.Distance(new(2, 3), new(copy.Transform.Position.X, copy.Transform.Position.Z)) < 6 && copy.Transform.Position.Y > 0.45f, $"{copy.Transform.Position}"));
        for (var a = 0; a < copies.Length; a++)
            for (var b = 0; b < a; b++) Assert.True(Vector3.Distance(copies[a].Transform.Position, copies[b].Transform.Position) > 0.95f, "two crates are inside each other");
        // Scattered, not stacked in one place.
        Assert.True(copies.Select(copy => copy.Transform.Position.X).Max() - copies.Select(copy => copy.Transform.Position.X).Min() > 2);
    }

    [Fact]
    public async Task An_object_snaps_to_the_surface_under_the_ray_along_its_normal()
    {
        Guid lamp = default, ramp = default;
        Author(scene =>
        {
            var slope = Add(scene.Root, "Ramp", "builtin:Cube", default, null);
            slope.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 6);
            slope.Transform.Scale = new(10, 1, 10);
            ramp = slope.Id;
            lamp = Add(scene.Root, "Lamp", "builtin:Cube", new(0, 5, 0), null).Id;
        });

        var result = await Call("node_snap_surface", new { scene = "Main", nodeId = lamp });

        var normal = Vector3.Transform(Vector3.UnitY, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 6));
        var node = Find(lamp);
        Assert.Equal(ramp, result.GetProperty("surfaceId").GetGuid());
        Assert.True(Vector3.Distance(normal, Vector3.Transform(Vector3.UnitY, node.Transform.Rotation)) < 1e-3f);
        // Half a metre of ramp and half a metre of lamp along the normal.
        Assert.Equal(1, Vector3.Dot(node.Transform.Position, normal), 1e-3f);

        await Call("node_snap_surface", new { scene = "Main", nodeId = lamp, origin = new[] { 1f, 9, 0 }, align = false });
        Assert.True(MathF.Abs(Vector3.Transform(Vector3.UnitY, Find(lamp).Transform.Rotation).Y - normal.Y) < 1e-3f, "it keeps its rotation");
        await Assert.ThrowsAsync<ArgumentException>(() => Call("node_snap_surface", new { scene = "Main", nodeId = lamp, direction = new[] { 0f, 1, 0 } }));
    }

    [Fact]
    public async Task Objects_snap_to_the_terrain_and_wrong_arguments_change_nothing()
    {
        Guid rock = default;
        LandscapeSettings land = new() { Height = 15, Seed = 5 };
        Author(scene => { scene.Landscape = land; rock = Add(scene.Root, "Rock", "builtin:Sphere", new(12, 60, -7), null).Id; });

        await Call("node_snap_surface", new { scene = "Main", nodeId = rock });

        var at = Find(rock).Transform.Position;
        Assert.InRange(at.Y - new LandscapeEditing(_assets).Field(land).GetHeight(at.X, at.Z), 0.4f, 0.7f);

        var revision = _project.GetRevision("Main");
        if (PhysicsWorld.IsNativeAvailable) await Assert.ThrowsAsync<ArgumentException>(() => Call("nodes_settle", new { scene = "Main", nodeIds = new[] { rock }, seconds = 0 }));
        await Assert.ThrowsAsync<ArgumentException>(() => Call("nodes_scatter", new { scene = "Main", asset = "Scripts/a.cs" }));
        Assert.Equal(revision, _project.GetRevision("Main"));
    }

    [PhysXFact]
    public void Cancelling_a_live_placement_puts_every_object_back()
    {
        var scene = new Scene();
        Floor(scene);
        var crate = Add(scene.Root, "Crate", "builtin:Cube", new(0, 4, 0), new());
        var before = SceneSerializer.Save(scene);
        using var placement = new PhysicsPlacement(scene, [crate], _assets, new SceneRays(_assets).MeshFor, new() { Spin = 90 });

        for (var frame = 0; frame < 20; frame++) placement.Advance(1f / 60);
        Assert.InRange(crate.Transform.Position.Y, 1, 3.8f);
        Assert.False(placement.Finished);
        placement.Restore();

        Assert.Equal(before, SceneSerializer.Save(scene));
    }

    [PhysXTheory]
    [InlineData(6, 0.5f)]
    [InlineData(170, 6)]
    public async Task An_object_still_above_the_ground_when_the_time_is_over_stays_there(float height, float seconds)
    {
        Guid crate = default;
        Author(scene => { Floor(scene); crate = Add(scene.Root, "Crate", "builtin:Cube", new(0, height, 0), new()).Id; });
        var result = await Call("nodes_settle", new { scene = "Main", nodeIds = new[] { crate }, seconds });
        Assert.Equal("Moving", Outcome(result));
        Assert.InRange(Find(crate).Transform.Position.Y, 0.5f, height - 1);
    }

    [PhysXFact]
    public async Task A_tall_pile_of_copies_waits_until_all_of_them_have_landed()
    {
        Guid id = default;
        Author(scene =>
        {
            Floor(scene);
            scene.Root.Find("Floor")!.Transform.Scale = new(200, 1, 200);
            id = Add(scene.Root, "Crate", "builtin:Cube", new(30, 1, 0), new() { Motion = BodyMotion.Dynamic }).Id;
        });
        await Call("prefab_create", new { scene = "Main", nodeId = id, asset = "Crate.prefab.json" });
        var before = _project.Load("Main").Scene.Root.Children.Count;

        var result = await Call("nodes_scatter", new { scene = "Main", asset = _assets.ListPrefabs()[0], radius = 1.5, count = 150, seconds = 1 });

        Assert.DoesNotContain("Fell", result.GetProperty("nodes").EnumerateArray().Select(node => node.GetProperty("outcome").GetString()));
        Assert.Equal(before + 150, _project.Load("Main").Scene.Root.Children.Count);
    }

    [PhysXFact]
    public async Task Props_land_on_terrain_and_fall_through_a_hole_only_to_what_is_below()
    {
        Guid rock = default, over = default, lost = default;
        LandscapeSettings land = new() { Height = 0, Collision = true, Holes = [new(new(20, 0), 6), new(new(-20, 0), 6)] };
        var ground = 0f;
        Author(scene =>
        {
            scene.Landscape = land;
            ground = new LandscapeEditing(_assets).Field(land).GetHeight(0, 0);
            rock = Add(scene.Root, "Rock", "builtin:Cube", new(0, ground + 4, 0), new()).Id;
            // A tunnel floor five metres down is under one hole and nothing is under the other.
            Add(scene.Root, "Tunnel", "builtin:Cube", new(20, ground - 5.5f, 0), new() { BoxSize = Vector3.One }).Transform.Scale = new(20, 1, 20);
            over = Add(scene.Root, "Barrel", "builtin:Cube", new(20, ground + 4, 0), new()).Id;
            lost = Add(scene.Root, "Lost", "builtin:Cube", new(-20, ground + 4, 0), new()).Id;
        });

        var result = await Call("nodes_settle", new { scene = "Main", nodeIds = new[] { rock, over, lost } });

        Assert.Equal(("Settled", "Settled", "Fell"), (Outcome(result, 0), Outcome(result, 1), Outcome(result, 2)));
        Assert.Equal(ground + 0.5f, Find(rock).Transform.Position.Y, 0.1f);
        Assert.Equal(ground - 4.5f, Find(over).Transform.Position.Y, 0.05f);
        Assert.Equal(ground + 4, Find(lost).Transform.Position.Y, 0.001f);
    }

    [Fact]
    public void The_drop_status_never_counts_past_its_own_total()
    {
        Assert.Equal("2.5 / 6 s", EditorApp.DropTime(2.5f, 6));
        Assert.Equal("12.0 s", EditorApp.DropTime(12, 6));
    }
}
