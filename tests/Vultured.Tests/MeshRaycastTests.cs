using System.Numerics;

namespace Vultured.Tests;

public class MeshRaycastTests
{
    private static MeshData Soup(int triangles, int seed)
    {
        var random = new Random(seed);
        var data = new MeshData();
        Vector3 RandomPoint() => new(random.NextSingle() * 10 - 5, random.NextSingle() * 10 - 5, random.NextSingle() * 10 - 5);
        for (var i = 0; i < triangles; i++)
        {
            var origin = RandomPoint();
            var first = (uint)data.Vertices.Count;
            for (var k = 0; k < 3; k++)
                data.Vertices.Add(new Vertex(origin + (RandomPoint() * 0.2f), Vector3.UnitY, Vector2.Zero, new Vector4(1, 0, 0, 1)));
            data.Indices.AddRange([first, first + 1, first + 2]);
        }
        return data;
    }

    [Fact]
    public void Quad_hit_returns_the_expected_uv_distance_and_normal()
    {
        var quad = MeshData.Plane(size: 2f); // Spans x and z in -1..1; u = (x + 1) / 2, v = (z + 1) / 2.

        Assert.True(quad.Raycast(new Ray(new Vector3(0.5f, 3, -0.5f), -Vector3.UnitY), float.PositiveInfinity, false, out var hit));

        Assert.Equal(3f, hit.Distance, 1e-5f);
        Assert.Equal(0.75f, hit.TexCoord.X, 1e-4f);
        Assert.Equal(0.25f, hit.TexCoord.Y, 1e-4f);
        Assert.Equal(Vector3.UnitY, hit.Normal, VectorComparer.Instance);
        Assert.Equal(1f, hit.Barycentric.X + hit.Barycentric.Y + hit.Barycentric.Z, 1e-5f);
        Assert.Equal(new Vector3(0.5f, 0, -0.5f), hit.Point, VectorComparer.Instance);
        Assert.False(hit.BackFace);
    }

    [Fact]
    public void Quad_seen_from_behind_is_a_back_face_that_culling_skips()
    {
        var quad = MeshData.Plane(2f);
        var fromBelow = new Ray(new Vector3(0, -2, 0), Vector3.UnitY);

        Assert.False(quad.Raycast(fromBelow, float.PositiveInfinity, cullBackFaces: true, out _));
        Assert.True(quad.Raycast(fromBelow, float.PositiveInfinity, cullBackFaces: false, out var hit));
        Assert.True(hit.BackFace);
        Assert.Equal(2f, hit.Distance, 1e-5f);
    }

    [Fact]
    public void Max_distance_limits_the_hit()
    {
        var quad = MeshData.Plane(2f);
        var ray = new Ray(new Vector3(0, 3, 0), -Vector3.UnitY);
        Assert.False(quad.Raycast(ray, 2.9f, false, out _));
        Assert.True(quad.Raycast(ray, 3.1f, false, out _));
    }

    [Fact]
    public void Sphere_hit_returns_the_uv_of_the_surface_point()
    {
        var sphere = MeshData.Sphere(radius: 0.5f, segments: 64, rings: 32);

        // Straight at +X: azimuth a quarter turn, polar angle at the equator.
        Assert.True(sphere.Raycast(new Ray(new Vector3(3, 0, 0), -Vector3.UnitX), float.PositiveInfinity, true, out var hit));
        Assert.Equal(2.5f, hit.Distance, 5e-3f);
        Assert.Equal(0.25f, hit.TexCoord.X, 5e-3f);
        Assert.Equal(0.5f, hit.TexCoord.Y, 5e-3f);
        Assert.Equal(Vector3.UnitX, hit.Normal, new LooseVectorComparer(0.02f));

        // An arbitrary direction, checked against the parametrisation MeshData.Sphere uses.
        var direction = Vector3.Normalize(new Vector3(0.3f, 0.6f, -0.5f));
        Assert.True(sphere.Raycast(new Ray(direction * 4, -direction), float.PositiveInfinity, true, out hit));
        var azimuth = MathF.Atan2(direction.X, direction.Z);
        if (azimuth < 0) azimuth += MathF.Tau;
        Assert.Equal(azimuth / MathF.Tau, hit.TexCoord.X, 8e-3f);
        Assert.Equal(MathF.Acos(direction.Y) / MathF.PI, hit.TexCoord.Y, 8e-3f);
        Assert.Equal(3.5f, hit.Distance, 5e-3f);
    }

    [Theory]
    [InlineData(1, 200)]
    [InlineData(2, 1500)]
    public void Bvh_and_brute_force_agree_on_random_rays_through_a_triangle_soup(int seed, int triangles)
    {
        var data = Soup(triangles, seed);
        var bvh = new MeshBvh(data);
        var random = new Random(seed * 31);
        var hits = 0;
        for (var i = 0; i < 3000; i++)
        {
            var origin = new Vector3(random.NextSingle() * 14 - 7, random.NextSingle() * 14 - 7, random.NextSingle() * 14 - 7);
            var target = new Vector3(random.NextSingle() * 10 - 5, random.NextSingle() * 10 - 5, random.NextSingle() * 10 - 5);
            var ray = Ray.Create(origin, target - origin);
            var cull = i % 3 == 0;
            var limit = i % 5 == 0 ? 6f : float.PositiveInfinity;

            var fast = bvh.Raycast(ray, limit, cull, out var fastTriangle, out var fastT, out _, out _);
            var slow = bvh.RaycastBruteForce(ray, limit, cull, out var slowTriangle, out var slowT, out _, out _);

            Assert.Equal(slow, fast);
            Assert.Equal(slow, bvh.RaycastAny(ray, limit, cull));
            if (!fast) continue;
            hits++;
            Assert.Equal(slowT, fastT, 1e-4f);
            if (fastTriangle != slowTriangle) Assert.Equal(slowT, fastT, 1e-6f); // Only a tie may pick another triangle.
        }
        Assert.True(hits > 100, $"only {hits} rays hit; the test would prove little");
    }

    [Fact]
    public void Bvh_and_brute_force_agree_on_a_sphere_mesh()
    {
        var data = MeshData.Sphere(1f, 48, 24);
        var bvh = new MeshBvh(data);
        var random = new Random(5);
        for (var i = 0; i < 2000; i++)
        {
            var origin = Vector3.Normalize(new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f)) * 3;
            var target = new Vector3(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f);
            var ray = Ray.Create(origin, target - origin);
            var fast = bvh.Raycast(ray, float.PositiveInfinity, false, out _, out var fastT, out _, out _);
            var slow = bvh.RaycastBruteForce(ray, float.PositiveInfinity, false, out _, out var slowT, out _, out _);
            Assert.Equal(slow, fast);
            if (fast) Assert.Equal(slowT, fastT, 1e-4f);
        }
    }

    [Fact]
    public void The_hierarchy_is_cached_per_mesh_data_and_rebuilt_when_the_data_grows()
    {
        var data = MeshData.Plane(2f);
        var first = MeshBvh.For(data);
        Assert.Same(first, MeshBvh.For(data));

        var extra = MeshData.Plane(2f);
        foreach (var v in extra.Vertices) data.Vertices.Add(v with { Position = v.Position + Vector3.UnitY });
        data.Indices.AddRange(extra.Indices.Select(i => i + 4));
        Assert.NotSame(first, MeshBvh.For(data));
        Assert.Equal(4, MeshBvh.For(data).TriangleCount);
    }

    [Fact]
    public void An_empty_mesh_never_hits()
    {
        Assert.False(new MeshData().Raycast(new Ray(Vector3.Zero, Vector3.UnitX), 10, false, out _));
    }

    // ---- Scene -----------------------------------------------------------------------------------------------

    private static (Node Node, Dictionary<Node, SceneQueries.RayGeometry> Shapes) Tree()
    {
        // A node cannot hold a Mesh without a GPU, so the tests describe the geometry directly.
        return (new Node("root"), []);
    }

    private static Node AddShape(Node parent, Dictionary<Node, SceneQueries.RayGeometry> shapes, MeshData data, string name)
    {
        var node = parent.Add(new Node(name));
        shapes[node] = new SceneQueries.RayGeometry(BoundingSphere.FromPoints(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(data.Vertices)),
            Aabb.FromVertices(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(data.Vertices)), data);
        return node;
    }

    private static bool Cast(Node root, Dictionary<Node, SceneQueries.RayGeometry> shapes, Ray ray, out SceneHit hit,
        RaycastPrecision precision = RaycastPrecision.Triangles, float max = float.PositiveInfinity, bool cull = false) =>
        SceneQueries.RaycastWith(root, n => shapes.TryGetValue(n, out var g) ? g : null, ray, out hit, max, precision, cull);

    [Fact]
    public void Scene_raycast_follows_the_node_transform()
    {
        var (root, shapes) = Tree();
        var ball = AddShape(root, shapes, MeshData.Sphere(0.5f, 64, 32), "ball");
        ball.Transform.Scale = new Vector3(2);
        ball.Transform.Position = new Vector3(5, 0, 0);
        ball.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);

        // World radius 1 around (5, 0, 0); the ray comes from +Z so it meets the point (5, 0, 1).
        Assert.True(Cast(root, shapes, new Ray(new Vector3(5, 0, 10), -Vector3.UnitZ), out var hit));

        Assert.Same(ball, hit.Node);
        Assert.Equal(9f, hit.Distance, 1e-2f);
        Assert.Equal(new Vector3(5, 0, 1), hit.Point, new LooseVectorComparer(1e-2f));
        Assert.Equal(Vector3.UnitZ, hit.Normal, new LooseVectorComparer(0.03f));
        // A quarter turn about Y takes local -X to world +Z, and the sphere's u is 0.75 at -X.
        Assert.Equal(0.75f, hit.TexCoord.X, 1e-2f);
        Assert.Equal(0.5f, hit.TexCoord.Y, 1e-2f);
    }

    [Fact]
    public void Scene_normals_use_the_inverse_transpose_so_squashed_nodes_keep_perpendicular_normals()
    {
        var (root, shapes) = Tree();
        var plate = AddShape(root, shapes, MeshData.Plane(2f), "plate");
        plate.Transform.Scale = new Vector3(3, 1, 1);
        plate.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 6);

        var expected = Vector3.Transform(Vector3.UnitY, plate.Transform.Rotation);
        Assert.True(Cast(root, shapes, new Ray(expected * 5, -expected), out var hit));
        Assert.Equal(expected, hit.Normal, VectorComparer.Instance);
        Assert.Equal(5f, hit.Distance, 1e-4f);
    }

    [Fact]
    public void Precision_levels_hit_the_sphere_box_or_triangles()
    {
        var (root, shapes) = Tree();
        AddShape(root, shapes, MeshData.Sphere(1f, 32, 16), "ball");
        var centred = new Ray(new Vector3(0, 0, 5), -Vector3.UnitZ);

        Assert.True(Cast(root, shapes, centred, out var sphereHit, RaycastPrecision.BoundingSphere));
        Assert.True(Cast(root, shapes, centred, out var boxHit, RaycastPrecision.BoundingBox));
        Assert.True(Cast(root, shapes, centred, out var meshHit, RaycastPrecision.Triangles));
        Assert.Equal(4f, sphereHit.Distance, 1e-3f);
        Assert.Equal(4f, boxHit.Distance, 1e-3f);
        Assert.Equal(4f, meshHit.Distance, 1e-2f);
        Assert.Equal(-1, boxHit.Triangle);
        Assert.True(meshHit.Triangle >= 0);

        // Near the corner of the bounding box and outside the sphere, only the box test hits.
        var offCentre = Ray.Create(new Vector3(0.95f, 0.95f, 5), -Vector3.UnitZ);
        Assert.True(Cast(root, shapes, offCentre, out boxHit, RaycastPrecision.BoundingBox));
        Assert.Equal(Vector3.UnitZ, boxHit.Normal, VectorComparer.Instance);
        Assert.False(Cast(root, shapes, offCentre, out _, RaycastPrecision.BoundingSphere));
        Assert.False(Cast(root, shapes, offCentre, out _, RaycastPrecision.Triangles));
    }

    [Fact]
    public void RaycastAll_is_sorted_and_invisible_nodes_with_their_children_are_skipped()
    {
        var (root, shapes) = Tree();
        var far = AddShape(root, shapes, MeshData.Plane(4f), "far");
        far.Transform.Position = new Vector3(0, -6, 0);
        var near = AddShape(root, shapes, MeshData.Plane(4f), "near");
        near.Transform.Position = new Vector3(0, -2, 0);
        var hidden = AddShape(root, shapes, MeshData.Plane(4f), "hidden");
        hidden.Transform.Position = new Vector3(0, -4, 0);
        hidden.Visible = false;
        var child = AddShape(hidden, shapes, MeshData.Plane(4f), "child of hidden");

        var ray = new Ray(Vector3.Zero, -Vector3.UnitY);
        var results = new List<SceneHit>();
        Assert.Equal(2, SceneQueries.RaycastAllWith(root, n => shapes.TryGetValue(n, out var g) ? g : null, ray, results, float.PositiveInfinity, RaycastPrecision.Triangles, false));

        Assert.Same(near, results[0].Node);
        Assert.Same(far, results[1].Node);
        Assert.Equal(2f, results[0].Distance, 1e-4f);
        Assert.Equal(6f, results[1].Distance, 1e-4f);
        Assert.DoesNotContain(results, h => h.Node == hidden || h.Node == child);

        Assert.True(Cast(root, shapes, ray, out var closest));
        Assert.Same(near, closest.Node);
        Assert.False(Cast(root, shapes, ray, out _, max: 1f));
    }
}

internal sealed class LooseVectorComparer(float tolerance) : IEqualityComparer<Vector3>
{
    public bool Equals(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < tolerance;
    public int GetHashCode(Vector3 v) => 0;
}
