using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Vultured.Editor;
using Vultured.Physics;
using Vultured.Player;
using Xunit.Abstractions;

namespace Vultured.Tests;

/// <summary>Bodies of several shapes in the editor, in exported builds and in the queries of the web player.</summary>
public sealed class ColliderEditingTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _path = Directory.CreateTempSubdirectory("vultured-colliders-").FullName;

    public void Dispose() => Directory.Delete(_path, recursive: true);

    private static Node Make(string name, NodeComponents components, Vector3 position = default, params Node[] children)
    {
        var node = new Node(name) { Components = components };
        node.Transform.Position = position;
        foreach (var child in children) node.Add(child);
        return node;
    }

    [Theory]
    [InlineData(BodyShape.Box)]
    [InlineData(BodyShape.Sphere)]
    [InlineData(BodyShape.Capsule)]
    public void A_fitted_shape_encloses_the_mesh_and_touches_it(BodyShape shape)
    {
        var mesh = MeshData.Capsule(0.3f, 2);
        for (var index = 0; index < mesh.Vertices.Count; index++)
            mesh.Vertices[index] = mesh.Vertices[index] with { Position = Vector3.Transform(mesh.Vertices[index].Position, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2)) + new Vector3(1, 2, 3) };
        var scale = new Vector3(2, 1, 1);
        var fitted = ColliderFit.ToMesh(new() { Shape = shape, Name = "Kept" }, mesh, scale);
        Assert.Equal("Kept", fitted.Name);
        Assert.Null(fitted.Problem);

        var geometry = ColliderGeometry.Shape(null, fitted, scale, _ => null, ConvexDecomposition.Cached);
        var center = fitted.Offset * scale;
        var gaps = mesh.Vertices.Select(vertex => Gap(geometry, Vector3.Transform(vertex.Position * scale - center, Quaternion.Conjugate(fitted.OffsetRotation)))).ToArray();
        Assert.InRange(gaps.Max(), -0.001f, 0.001f);
        Assert.True(Vector3.Distance(center, new(2, 2, 3)) < 0.001f);
        if (shape == BodyShape.Capsule) Assert.Equal(0.3f, fitted.Radius * 2, 0.01f); // Lies along the mesh.

        static float Gap(ColliderShape shape, Vector3 point) => shape switch
        {
            ColliderShape.Box box => Vector3.Abs(point) - box.Size / 2 is var over ? MathF.Max(over.X, MathF.Max(over.Y, over.Z)) : 0,
            ColliderShape.Sphere sphere => point.Length() - sphere.Radius,
            ColliderShape.Capsule capsule => (point - new Vector3(0, Math.Clamp(point.Y, capsule.Radius - capsule.Height / 2, capsule.Height / 2 - capsule.Radius), 0)).Length() - capsule.Radius,
            _ => throw new NotSupportedException(),
        };
    }

    [PhysXFact]
    public async Task The_tools_list_fit_split_and_query_the_shapes()
    {
        var project = new Workspace(_path);
        project.Initialize("Colliders", demo: false);
        Guid table = default, top = default;
        project.Edit("Main", null, scene =>
        {
            var legs = Make("Legs", new() { MeshRenderer = new() { Mesh = "builtin:Cube" } }, new(0, 0.5f, 0));
            var node = Make("Table", new() { Body = new() { Shape = BodyShape.None }, Colliders = new() { Shapes = [new() { Name = "Top" }] } }, default, legs);
            legs.Transform.Scale = new(2, 1, 2);
            scene.Root.Add(node);
            (table, top) = (node.Id, legs.Id);
            return 0;
        });

        var bounds = (await Call("collider_fit", new { scene = "Main", nodeId = table, index = 0 })).GetProperty("changed").GetProperty("settings");
        Assert.Equal((2, 1, 0.5f), (bounds.GetProperty("boxSize").GetProperty("x").GetSingle(), bounds.GetProperty("boxSize").GetProperty("y").GetSingle(), bounds.GetProperty("offset").GetProperty("y").GetSingle()));

        var type = ComponentEditing.Find("colliders");
        var assets = new ProjectAssets(project.Assets);
        project.Edit("Main", null, scene =>
        {
            var legs = SceneEditing.Find(scene, top);
            type.Set(legs, new() { ["shapes"] = JsonSerializer.SerializeToNode(new[] { new ColliderSettings { Name = "Split", Shape = BodyShape.ConvexPieces } }, Workspace.Json) }, assets);
            var alone = scene.Root.Add(new Node("Alone"));
            Assert.Contains("Physics body", ComponentEditing.Unavailable(alone, type, assets));
            Assert.Throws<ArgumentException>(() => type.Set(alone, new() { ["shapes"] = new System.Text.Json.Nodes.JsonArray() }, assets));
            alone.Components = new() { Body = new() };
            Assert.Null(ComponentEditing.Unavailable(alone, type, assets));
            var error = Assert.ThrowsAny<Exception>(() => type.Set(alone, new() { ["shapes"] = JsonSerializer.SerializeToNode(new[] { new ColliderSettings { Shape = BodyShape.ConvexPieces } }, Workspace.Json) }, assets));
            Assert.Contains("mesh", error.GetBaseException().Message);
            scene.Root.Remove(alone);
            return 0;
        });

        var list = (await Call("collider_list", new { scene = "Main", nodeId = top })).GetProperty("shapes").EnumerateArray().ToArray();
        Assert.Equal(["Top", "Split"], list.Select(shape => shape.GetProperty("name").GetString()));
        var split = await Call("collider_split", new { scene = "Main", nodeId = top, index = 0 });
        Assert.Equal(8, Assert.Single(split.GetProperty("hulls").EnumerateArray()).GetProperty("vertices").GetInt32());

        var found = await Call("physics_query", new { scene = "Main", query = new { kind = "Ray", origin = new { x = 0, y = 5, z = 0 } } });
        Assert.All(found.GetProperty("hits").EnumerateArray(), hit => Assert.Equal(table.ToString(), hit.GetProperty("body").GetProperty("nodeId").GetString()));
        Assert.Contains(found.GetProperty("hits").EnumerateArray(), hit => hit.GetProperty("collider").GetString() == "Top");
        var near = await Call("physics_query", new { scene = "Main", query = new { kind = "OverlapSphere", origin = new { x = 0, y = 0.5f, z = 0 } } });
        Assert.Equal(["Split", "Top"], near.GetProperty("colliders").EnumerateArray().Select(collider => collider.GetProperty("name").GetString()).Order());

        async Task<JsonElement> Call(string operation, object arguments) => JsonSerializer.SerializeToElement(
            await new EditorTools(project).Execute(operation, JsonSerializer.SerializeToElement(arguments), CancellationToken.None), Workspace.Json);
    }

    [Fact]
    public void A_build_carries_the_hulls_and_the_library_keeps_them()
    {
        var project = new Workspace(_path);
        project.Initialize("Colliders", demo: false);
        var assets = new ProjectAssets(project.Assets);
        var scene = new Scene();
        var settings = new ConvexDecompositionSettings { Quality = DecompositionQuality.Fast, MaxHulls = 5 };
        scene.Root.Add(Make("Prop", new() { MeshRenderer = new() { Mesh = "builtin:Sphere" }, Body = new() { Shape = BodyShape.ConvexPieces, Decomposition = settings } }));
        scene.Root.Add(Make("Same", new() { MeshRenderer = new() { Mesh = "builtin:Sphere" }, Colliders = new() { Shapes = [new() { Shape = BodyShape.ConvexPieces, Decomposition = settings }, new()] } }));

        var entries = new Dictionary<string, string>();
        BuildExport.CookHulls([scene], assets, new CookCache(Path.Combine(_path, "Library", "Assets")), entries, default);
        var (entry, file) = Assert.Single(entries);
        var mesh = SceneEditing.PrimitiveMesh("builtin:Sphere");
        Assert.Equal(PackageEntries.HullsEntry(ConvexDecomposition.Key(mesh, settings)), entry);

        // Hulls that no one could compute show where they come from.
        File.Delete(file);
        using (var marked = File.Create(file)) ConvexDecomposition.Write(marked, [MeshData.Cube()]);
        Assert.Equal(8, Corners(Assert.Single(assets.SplitConvex(mesh, settings))));

        var pack = Path.Combine(_path, "game.pack");
        AssetPack.Write(pack, entries, default);
        using var opened = new AssetPack(pack);
        Assert.True(opened.Contains(entry));

        static int Corners(MeshData hull) => hull.Vertices.Select(vertex => vertex.Position).Distinct().Count();
    }

    [Fact]
    public void Web_queries_see_every_shape_and_name_it()
    {
        var bowl = ConvexDecompositionTests.Bowl();
        var scene = new Scene();
        var table = scene.Root.Add(Make("Table", new()
        {
            Body = new() { Shape = BodyShape.None, Layer = 2 },
            Colliders = new() { Shapes = [new() { Name = "Top", BoxSize = new(2, 0.1f, 2), Offset = new(0, 1, 0), Surface = "Wood" }, new() { Name = "Off", Enabled = false, Offset = new(0, 5, 0) }] },
        }, default,
            Make("Bell", new() { Colliders = new() { Shapes = [new() { Shape = BodyShape.Sphere, Layer = 7, IsTrigger = true }] } }, new(0, 3, 0)),
            Make("Bowl", new() { MeshRenderer = new() { Mesh = "bowl" }, Colliders = new() { Shapes = [new() { Shape = BodyShape.ConvexPieces, Decomposition = new() { MaxHulls = 24 } }] } }, new(10, 0, 0))));
        var physics = new WebPhysics(() => [scene], _ => bowl);
        physics.Surfaces.Register("Wood", new() { Tag = "Hard" });
        var down = new Ray(new(0, 9, 0), -Vector3.UnitY);

        var top = physics.Raycast(down)!.Value;
        Assert.Equal((table, "Top", "Hard"), (top.Node, top.ColliderName, top.Surface!.Tag));
        Assert.Equal(1.05f, top.Point.Y, 0.001f);
        Assert.Equal("Bell", physics.Raycast(down, includeTriggers: true)!.Value.ColliderName);
        Assert.Null(physics.Raycast(down, layers: 1u << 7));
        Assert.Equal("Bell", physics.Raycast(down, layers: 1u << 7, includeTriggers: true)!.Value.ColliderName);

        // The inside of the bowl is hollow: the ray ends near the bottom, not at the rim.
        var inside = physics.Raycast(new Ray(new(10, 5, 0), -Vector3.UnitY))!.Value;
        Assert.Equal((table, "Bowl"), (inside.Node, inside.ColliderName));
        Assert.InRange(inside.Point.Y, 0.1f, 0.35f);
        Assert.Empty(physics.OverlapSphere(new(10, 0.8f, 0), 0.3f));
        Assert.Same(table, Assert.Single(physics.OverlapSphere(new(10, 0, 0), 0.2f)));

        // A script switches a shape on, and the next query knows.
        var shapes = table.Components!.Colliders!.Shapes;
        table.Components = table.Components with { Colliders = new() { Shapes = [shapes[0], shapes[1] with { Enabled = true }] } };
        Assert.Equal("Off", physics.Raycast(down)!.Value.ColliderName);
        Assert.Equal(["Off", "Top"], physics.OverlapSphereColliders(new(0, 3, 0), 2).Select(hit => hit.ColliderName).Order());
    }

    [Fact]
    public void A_web_character_stands_on_a_child_shape_and_feels_only_the_trigger_one()
    {
        var scene = new Scene();
        var stage = scene.Root.Add(Make("Stage", new() { Body = new() { Shape = BodyShape.None } }, default,
            Make("Deck", new() { Colliders = new() { Shapes = [new() { BoxSize = new(4, 1, 4), Offset = new(0, -0.5f, 0) }] } }, new(0, 2, 0)),
            Make("Gate", new() { Colliders = new() { Shapes = [new() { IsTrigger = true, Offset = new(0, 2.5f, 0) }] } })));
        var walker = scene.Root.Add(Make("Walker", new() { Character = new() }, new(0, 2.5f, 0)));
        var character = new WebCharacter(walker, new WebPhysics(() => [scene]));
        for (var frame = 0; frame < 60; frame++) character.Move(default, 1f / 60);
        Assert.True(character.Grounded);
        Assert.Equal(2, walker.Transform.Position.Y, 0.01f);
        Assert.Equal("Deck", Assert.Single(character.ReportHits()).Value.Collider);
        Assert.Same(stage, Assert.Single(character.Triggers()));
    }

    [Fact]
    public void Splitting_a_mesh_of_20000_triangles_is_a_short_wait()
    {
        var mesh = ConvexDecompositionTests.Bowl(around: 100, down: 50);
        Assert.InRange(mesh.Indices.Count / 3, 20_000, 21_000);
        ConvexDecomposition.Split(mesh, new() { Quality = DecompositionQuality.Fast });
        foreach (var quality in Enum.GetValues<DecompositionQuality>())
        {
            var clock = Stopwatch.StartNew();
            var hulls = ConvexDecomposition.Split(mesh, new() { Quality = quality });
            output.WriteLine($"measured {quality}: {clock.ElapsedMilliseconds} ms, {hulls.Count} hulls");
            Assert.InRange(clock.Elapsed.TotalSeconds, 0, 60);
        }
    }
}
