using System.Numerics;

namespace Vultured.Tests;

public class MeshDataTests
{
    public static TheoryData<string, MeshData> ClosedShapes => new()
    {
        { "cube", MeshData.Cube(2f) },
        { "sphere", MeshData.Sphere(1.5f, segments: 12, rings: 6) },
        { "cylinder", MeshData.Cylinder(1f, 3f, segments: 12) },
        { "cone", MeshData.Cone(1f, 3f, segments: 12) },
        { "capsule", MeshData.Capsule(1f, 4f, segments: 12, rings: 4) },
    };

    [Theory]
    [MemberData(nameof(ClosedShapes))]
    public void Triangles_wind_counter_clockwise_seen_from_outside(string name, MeshData data)
    {
        Assert.True(data.Indices.Count % 3 == 0, name);
        for (var i = 0; i < data.Indices.Count; i += 3)
        {
            var a = data.Vertices[(int)data.Indices[i]].Position;
            var b = data.Vertices[(int)data.Indices[i + 1]].Position;
            var c = data.Vertices[(int)data.Indices[i + 2]].Position;
            var face = Vector3.Cross(b - a, c - a);
            if (face.LengthSquared() < 1e-10f) continue; // Degenerate triangles at the sphere's poles.

            // For a convex shape centred on the origin, the face normal points away from the centre.
            Assert.True(Vector3.Dot(face, (a + b + c) / 3) > 0, $"{name}: triangle {i / 3} faces inward");
        }
    }

    [Theory]
    [MemberData(nameof(ClosedShapes))]
    public void Normals_are_unit_length_and_point_outward(string name, MeshData data)
    {
        foreach (var vertex in data.Vertices)
        {
            Assert.Equal(1f, vertex.Normal.Length(), 4);
            Assert.True(Vector3.Dot(vertex.Normal, vertex.Position) > 0, name);
        }
    }

    [Fact]
    public void Cube_has_four_vertices_per_face_and_the_requested_size()
    {
        var cube = MeshData.Cube(2f);
        Assert.Equal(24, cube.Vertices.Count);
        Assert.Equal(36, cube.Indices.Count);
        Assert.All(cube.Vertices, v =>
            Assert.Equal(1f, MathF.Max(MathF.Abs(v.Position.X), MathF.Max(MathF.Abs(v.Position.Y), MathF.Abs(v.Position.Z))), 4));
    }

    [Fact]
    public void Sphere_vertices_lie_on_the_radius()
    {
        var sphere = MeshData.Sphere(1.5f, segments: 12, rings: 6);
        Assert.All(sphere.Vertices, v => Assert.Equal(1.5f, v.Position.Length(), 4));
    }

    [Fact]
    public void Plane_faces_up_and_repeats_its_texture()
    {
        var plane = MeshData.Plane(size: 4f, uvRepeat: 8f);
        Assert.All(plane.Vertices, v =>
        {
            Assert.Equal(Vector3.UnitY, v.Normal, VectorComparer.Instance);
            Assert.Equal(0f, v.Position.Y);
        });
        Assert.Equal(8f, plane.Vertices.Max(v => v.TexCoord.X));
        Assert.Equal(2f, plane.Vertices.Max(v => v.Position.X));
    }

    public static TheoryData<string, MeshData> TexturedShapes => new()
    {
        { "cube", MeshData.Cube() },
        { "plane", MeshData.Plane(size: 3f, uvRepeat: 2f) },
        { "sphere", MeshData.Sphere(segments: 16, rings: 8) },
        { "cylinder", MeshData.Cylinder(segments: 24) },
        { "cone", MeshData.Cone(segments: 24) },
        { "capsule", MeshData.Capsule(segments: 24, rings: 6) },
    };

    [Theory]
    [MemberData(nameof(TexturedShapes))]
    public void Tangents_are_unit_length_and_perpendicular_to_the_normal(string name, MeshData data)
    {
        foreach (var vertex in data.Vertices)
        {
            var tangent = new Vector3(vertex.Tangent.X, vertex.Tangent.Y, vertex.Tangent.Z);
            Assert.Equal(1f, tangent.Length(), 4);
            Assert.True(MathF.Abs(Vector3.Dot(tangent, vertex.Normal)) < 1e-4f, name);
            Assert.Equal(1f, MathF.Abs(vertex.Tangent.W));
        }
    }

    [Theory]
    [MemberData(nameof(TexturedShapes))]
    public void ComputeTangents_agrees_with_the_generators(string name, MeshData data)
    {
        var expected = data.Vertices.Select(v => v.Tangent).ToArray();

        data.ComputeTangents();

        for (var i = 0; i < expected.Length; i++)
        {
            // The poles collapse to a point, where the tangent direction is arbitrary.
            if (name is "sphere" or "capsule" && MathF.Abs(data.Vertices[i].Normal.Y) > 0.9f) continue;
            // Loose enough for a coarse sphere's faceting, far tighter than a flipped direction or handedness (2).
            Assert.True(Vector4.Distance(expected[i], data.Vertices[i].Tangent) < 0.25f,
                $"{name} vertex {i}: expected {expected[i]}, got {data.Vertices[i].Tangent}");
        }
    }

    private static (Vector3 Min, Vector3 Max) BoundsOf(MeshData data) =>
        (data.Vertices.Aggregate(new Vector3(float.MaxValue), (m, v) => Vector3.Min(m, v.Position)),
         data.Vertices.Aggregate(new Vector3(float.MinValue), (m, v) => Vector3.Max(m, v.Position)));

    public static TheoryData<string, MeshData> RoundShapes => new()
    {
        { "cylinder", MeshData.Cylinder() },
        { "cone", MeshData.Cone() },
        { "capsule", MeshData.Capsule() },
        { "capsule without shaft", MeshData.Capsule(0.5f, 1f, segments: 8, rings: 2) },
    };

    [Theory]
    [MemberData(nameof(RoundShapes))]
    public void Indices_stay_in_range_and_no_triangle_is_degenerate(string name, MeshData data)
    {
        Assert.True(data.Indices.Count % 3 == 0, name);
        Assert.All(data.Indices, index => Assert.True(index < data.Vertices.Count, name));
        for (var i = 0; i < data.Indices.Count; i += 3)
        {
            var a = data.Vertices[(int)data.Indices[i]].Position;
            var b = data.Vertices[(int)data.Indices[i + 1]].Position;
            var c = data.Vertices[(int)data.Indices[i + 2]].Position;
            // Without a shaft the two hemispheres meet in a ring of zero-height quads.
            if (name == "capsule without shaft") continue;
            Assert.True(Vector3.Cross(b - a, c - a).LengthSquared() > 1e-10f, $"{name}: triangle {i / 3} is degenerate");
        }
    }

    [Fact]
    public void Cylinder_bounds_match_the_requested_size()
    {
        var (min, max) = BoundsOf(MeshData.Cylinder(radius: 1.5f, height: 4f, segments: 16));
        Assert.Equal(new Vector3(-1.5f, -2f, -1.5f), min, VectorComparer.Instance);
        Assert.Equal(new Vector3(1.5f, 2f, 1.5f), max, VectorComparer.Instance);
    }

    [Fact]
    public void Cone_has_its_apex_on_top_and_its_base_below()
    {
        var cone = MeshData.Cone(radius: 1.5f, height: 4f, segments: 16);
        var (min, max) = BoundsOf(cone);
        Assert.Equal(new Vector3(-1.5f, -2f, -1.5f), min, VectorComparer.Instance);
        Assert.Equal(new Vector3(1.5f, 2f, 1.5f), max, VectorComparer.Instance);
        var apex = cone.Vertices.Where(v => v.Position.Y > 1.99f).ToArray();
        Assert.NotEmpty(apex);
        Assert.All(apex, v => Assert.Equal(0f, new Vector2(v.Position.X, v.Position.Z).Length(), 4));
    }

    [Fact]
    public void Capsule_height_includes_the_hemispheres()
    {
        var (min, max) = BoundsOf(MeshData.Capsule(radius: 1f, height: 5f, segments: 16, rings: 4));
        Assert.Equal(new Vector3(-1f, -2.5f, -1f), min, VectorComparer.Instance);
        Assert.Equal(new Vector3(1f, 2.5f, 1f), max, VectorComparer.Instance);
    }

    [Fact]
    public void Cylinder_side_normals_are_smooth_and_cap_normals_are_hard()
    {
        var cylinder = MeshData.Cylinder(segments: 16);
        Assert.All(cylinder.Vertices.Where(v => v.Normal.Y == 0), v =>
            Assert.Equal(new Vector3(v.Position.X, 0, v.Position.Z) / 0.5f, v.Normal, VectorComparer.Instance));
        Assert.Equal(2 * 17 + 2 * 17, cylinder.Vertices.Count); // Two side rings, plus two caps of 16 rim vertices and a centre.
        Assert.Contains(cylinder.Vertices, v => v.Normal == Vector3.UnitY);
        Assert.Contains(cylinder.Vertices, v => v.Normal == -Vector3.UnitY);
    }

    [Fact]
    public void Round_shapes_reject_nonsense_arguments()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => MeshData.Cylinder(radius: 0f));
        Assert.Throws<ArgumentOutOfRangeException>(() => MeshData.Cone(height: -1f));
        Assert.Throws<ArgumentOutOfRangeException>(() => MeshData.Cylinder(segments: 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => MeshData.Capsule(radius: 1f, height: 1.5f));
        Assert.Throws<ArgumentOutOfRangeException>(() => MeshData.Capsule(rings: 0));
    }

    [Fact]
    public void ComputeNormals_restores_the_normals_of_a_flat_quad()
    {
        var plane = MeshData.Plane();
        for (var i = 0; i < plane.Vertices.Count; i++)
            plane.Vertices[i] = plane.Vertices[i] with { Normal = Vector3.Zero };

        plane.ComputeNormals();

        Assert.All(plane.Vertices, v => Assert.Equal(Vector3.UnitY, v.Normal, VectorComparer.Instance));
    }
}
