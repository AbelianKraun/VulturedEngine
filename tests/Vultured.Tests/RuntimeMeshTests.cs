using System.Numerics;
using System.Runtime.CompilerServices;
using Vultured.Physics;
using Vultured.Player;

namespace Vultured.Tests;

public sealed class RuntimeMeshTests
{
    private sealed class Script(Action<Behaviour> start, Action<Behaviour>? update = null) : Behaviour
    {
        public override void Start() => start(this);
        public override void Update(Time time) => update?.Invoke(this);
    }

    private static Material FakeMaterial() => (Material)RuntimeHelpers.GetUninitializedObject(typeof(Material));

    /// <summary>App services with no GPU: meshes stay on the CPU, which is all these tests draw from.</summary>
    internal static AppServices Services(Scene scene, List<IDisposable> owned, Func<string, string>? assetPath = null,
        Func<PhysicsWorld>? physics = null, Func<Node, PhysicsBody?>? body = null) =>
        new(null!, scene, null!, physics!, body!, null!, null!, null!, null!, owned.Add, assetPath!, null!, null!, null!);

    private static Script Run(Scene scene, AppServices services, Action<Behaviour> start, Action<Behaviour>? update = null)
    {
        var script = new Script(start, update) { App = services, Scene = scene, Node = scene.Root.Add(new Node("Generator")) };
        script.Start();
        return script;
    }

    private static RenderItem Drawn(Scene scene) => Assert.Single(Items(scene));

    private static List<RenderItem> Items(Scene scene)
    {
        var items = new List<RenderItem>();
        scene.CollectRenderItems(items);
        return items;
    }

    private static Vertex At(float x, float y, float z) => new(new Vector3(x, y, z), Vector3.UnitY, Vector2.Zero, new Vector4(1, 0, 0, 1));

    [Fact]
    public void Script_creates_grows_moves_and_empties_a_drawn_mesh()
    {
        var scene = new Scene();
        var owned = new List<IDisposable>();
        Mesh mesh = null!;
        var step = 0;
        var script = Run(scene, Services(scene, owned), start: s =>
        {
            mesh = s.App.CreateMesh(MeshData.Plane(2), MeshUsage.Dynamic);
            s.Node.AddMeshRenderer(mesh, FakeMaterial());
            s.Node.Transform.Position = new Vector3(5, 0, 0);
        }, update: s =>
        {
            switch (step++)
            {
                case 0: // Grow: one more triangle standing up from the plane.
                    mesh.Edit(data =>
                    {
                        var first = (uint)data.Vertices.Count;
                        data.Vertices.AddRange([At(0, 0, 0), At(0.5f, 0, 0), At(0, 2, 0)]);
                        data.Indices.AddRange([first, first + 1, first + 2]);
                    });
                    break;
                case 1: // Move: lift every vertex by one metre, same count and triangles.
                    mesh.SetVertices(mesh.Source!.Vertices.Select(v => v with { Position = v.Position + Vector3.UnitY }).ToArray());
                    break;
                default:
                    mesh.SetGeometry([], []);
                    break;
            }
        });

        var item = Drawn(scene);
        Assert.Same(mesh, item.Mesh);
        Assert.True(mesh.IsEditable);
        Assert.Contains(mesh, owned); // released with the scene
        Assert.Equal((4, 6u), (mesh.VertexCount, mesh.IndexCount));
        Assert.Equal(new Aabb(new Vector3(-1, 0, -1), new Vector3(1, 0, 1)), mesh.LocalBox);
        Assert.Equal(new Vector3(5, 0, 0), item.WorldBounds.Center);

        var topology = mesh.TopologyVersion;
        script.Update(new Time());
        Assert.Equal((7, 9u), (mesh.VertexCount, Drawn(scene).Mesh.IndexCount));
        Assert.Equal(new Aabb(new Vector3(-1, 0, -1), new Vector3(1, 2, 1)), mesh.LocalBox);
        Assert.True(Drawn(scene).WorldBounds.Radius > Math.Sqrt(2) + 0.1, "culling bounds follow the new triangle");
        Assert.NotEqual(topology, mesh.TopologyVersion); // new triangles: ray tracing rebuilds

        (topology, var version) = (mesh.TopologyVersion, mesh.VertexVersion);
        script.Update(new Time());
        Assert.Equal(topology, mesh.TopologyVersion); // moved vertices only: ray tracing refits
        Assert.NotEqual(version, mesh.VertexVersion);
        Assert.Equal(new Aabb(new Vector3(-1, 1, -1), new Vector3(1, 3, 1)), mesh.LocalBox);
        Assert.Equal(new Vector3(5, 2, 0), Drawn(scene).WorldBounds.Center);

        script.Update(new Time());
        Assert.Equal((0, 0u), (mesh.VertexCount, mesh.IndexCount));
        Assert.All(Items(scene), drawn => Assert.Equal(0u, drawn.Mesh.IndexCount));
    }

    [Fact]
    public void Recalculating_normals_and_tangents_follows_the_new_shape()
    {
        var owned = new List<IDisposable>();
        var services = Services(new Scene(), owned);
        var mesh = services.CreateMesh(MeshData.Plane(2));
        // Tilt the plane about Z: its normal leans towards -X.
        mesh.SetVertices(mesh.Source!.Vertices.Select(v => v with { Position = v.Position with { Y = v.Position.X } }).ToArray());
        Assert.All(mesh.Source!.Vertices, v => Assert.Equal(Vector3.UnitY, v.Normal));

        mesh.RecalculateNormals();
        mesh.RecalculateTangents();

        var expected = Vector3.Normalize(new Vector3(-1, 1, 0));
        Assert.All(mesh.Source!.Vertices, v =>
        {
            Assert.Equal(expected.X, v.Normal.X, 4);
            Assert.Equal(expected.Y, v.Normal.Y, 4);
            Assert.Equal(0, Vector3.Dot(v.Normal, new Vector3(v.Tangent.X, v.Tangent.Y, v.Tangent.Z)), 4);
        });
    }

    [Fact]
    public void Invalid_edits_are_rejected_and_leave_the_mesh_unchanged()
    {
        var mesh = Services(new Scene(), []).CreateMesh(MeshData.Plane(), MeshUsage.Dynamic);
        var (vertices, indices, version) = (mesh.Source!.Vertices.ToArray(), mesh.Source.Indices.ToArray(), mesh.VertexVersion);

        Assert.Throws<ArgumentException>(() => mesh.SetIndices([0, 1, 9]));
        Assert.Throws<ArgumentException>(() => mesh.SetIndices([0, 1]));
        Assert.Throws<ArgumentException>(() => mesh.SetVertices([At(0, 0, 0)])); // the indices still need four vertices
        Assert.Throws<ArgumentException>(() => mesh.Edit(data => data.Indices.AddRange([0, 1, 4])));
        Assert.Throws<InvalidOperationException>(() => mesh.Edit(_ => throw new InvalidOperationException()));

        Assert.Equal(vertices, mesh.Source!.Vertices);
        Assert.Equal(indices, mesh.Source.Indices);
        Assert.Equal(version, mesh.VertexVersion);
        Assert.Equal((4, 6u), (mesh.VertexCount, mesh.IndexCount));
    }

    [Fact]
    public void Meshes_loaded_from_assets_are_read_only()
    {
        var shared = (Mesh)RuntimeHelpers.GetUninitializedObject(typeof(Mesh));
        Assert.False(shared.IsEditable);
        Assert.Throws<InvalidOperationException>(() => shared.SetVertices([At(0, 0, 0)]));
        Assert.Throws<InvalidOperationException>(() => shared.Edit(_ => { }));
    }

    [Fact]
    public void Picking_hits_the_mesh_where_it_is_after_each_edit()
    {
        var scene = new Scene();
        var mesh = Services(scene, []).CreateMesh(MeshData.Plane(4));
        scene.Root.Add(new Node("Ground", mesh, FakeMaterial()));
        var ray = new Ray(new Vector3(0.3f, 5, 0.2f), -Vector3.UnitY);
        Assert.True(scene.Raycast(ray, out var hit));
        Assert.Equal(5, hit.Distance, 4);

        mesh.SetVertices(mesh.Source!.Vertices.Select(v => v with { Position = v.Position + Vector3.UnitY }).ToArray());
        Assert.True(scene.Raycast(ray, out hit));
        Assert.Equal(4, hit.Distance, 4);

        mesh.SetGeometry([], []);
        Assert.False(scene.Raycast(ray, out _));
    }

    [Fact]
    public void A_saved_mesh_is_a_project_asset_its_key_loads()
    {
        var root = Directory.CreateTempSubdirectory("vultured-runtime-mesh-").FullName;
        try
        {
            var assets = new ProjectAssets(Directory.CreateDirectory(Path.Combine(root, "Assets")).FullName);
            var services = Services(new Scene(), [], assets.TextureFile);
            var mesh = services.CreateMesh(MeshData.Sphere(0.75f, 12, 6));

            var key = services.SaveMeshAsset(mesh, "Generated/ball.glb");

            Assert.Equal("glb:Generated/ball.glb#0", key);
            Assert.Contains("Generated/ball.glb", assets.ListFiles());
            var model = assets.Read("Generated/ball.glb");
            var data = Assert.Single(Assert.Single(model.Meshes).Primitives).Data;
            Assert.Equal(mesh.Source!.Indices, data.Indices);
            Assert.Equal(mesh.Source.Vertices.Select(v => v.Position), data.Vertices.Select(v => v.Position));
            var part = Assert.Single(ModelHierarchy.CreateHierarchy(model, "Generated/ball.glb").Children);
            Assert.Equal(key, part.Components!.MeshRenderer!.Mesh);

            Assert.Throws<ArgumentException>(() => services.SaveMeshAsset(mesh, "../outside.glb"));
            Assert.Throws<ArgumentException>(() => services.SaveMeshAsset(mesh, "Generated/ball.obj"));
            Assert.Throws<ArgumentException>(() => services.SaveMeshAsset(services.CreateMesh(new MeshData()), "Generated/empty.glb"));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}

[Collection("Physics")]
public sealed class RuntimeMeshColliderTests
{
    [PhysXFact]
    public void Rebuilding_the_collider_follows_the_mesh_the_node_draws()
    {
        using var world = new PhysicsWorld();
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Floor"));
        PhysicsBody? body = null;
        var services = RuntimeMeshTests.Services(scene, [], physics: () => world, body: n => n == node ? body : null);
        var mesh = services.CreateMesh(MeshData.Plane(1));
        node.AddMeshRenderer(mesh, null);
        node.Components = node.Components! with { Body = new BodySettings { Shape = BodyShape.TriangleMesh } };
        body = PhysicsAuthoring.CreateBody(world, node, node.Components.Body!, n => n.MeshRenderer?.Mesh?.Source);
        var probe = new Vector3(3, 5, 0);
        Assert.False(world.Raycast(probe, -Vector3.UnitY, 10, out _));

        mesh.SetGeometry([.. MeshData.Plane(10).Vertices], [.. MeshData.Plane(10).Indices]);
        Assert.False(world.Raycast(probe, -Vector3.UnitY, 10, out _)); // the collider waits for the explicit rebuild
        services.RebuildMeshCollider(node);
        world.Advance(1f / 60);

        Assert.True(world.Raycast(probe, -Vector3.UnitY, 10, out var hit));
        Assert.Same(body, hit.Body);
        Assert.Equal(0, hit.Point.Y, 3);

        node.Components = node.Components with { Body = new BodySettings { Shape = BodyShape.Box } };
        Assert.Throws<ArgumentException>(() => services.RebuildMeshCollider(node));
    }
}
