using System.Numerics;
using Vultured.Physics;
using Vultured.Splines;

namespace Vultured.Tests;

public class SplineExtrusionTests
{
    private static Spline Straight(float length) =>
        Spline.FromPositions(SplineType.Linear, false, [Vector3.Zero, new Vector3(0, 0, -length)]);

    private static Spline Bend() => Spline.FromPositions(SplineType.CatmullRom, false,
        [new Vector3(0, 0, 0), new Vector3(16, 0, -8), new Vector3(34, 0, -6), new Vector3(52, 0, -18), new Vector3(64, 0, -38)]);
    // Gentle enough that no bend is tighter than half the widest section, or the inside edge would fold over itself.

    /// <summary>Signed volume of a closed triangle mesh; positive when the faces point outward.</summary>
    internal static float SignedVolume(MeshData mesh)
    {
        var volume = 0f;
        for (var i = 0; i < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[(int)mesh.Indices[i]].Position;
            var b = mesh.Vertices[(int)mesh.Indices[i + 1]].Position;
            var c = mesh.Vertices[(int)mesh.Indices[i + 2]].Position;
            volume += Vector3.Dot(a, Vector3.Cross(b, c)) / 6;
        }
        return volume;
    }

    [Fact]
    public void Flat_strip_has_the_expected_counts_and_uvs()
    {
        var mesh = SplineExtruder.Extrude(Straight(10), ExtrusionProfile.Flat(4), new ExtrudeOptions { Spacing = 1 });
        Assert.Equal(11 * 2, mesh.Vertices.Count);
        Assert.Equal(10 * 6, mesh.Indices.Count);
        for (var ring = 0; ring <= 10; ring++)
        {
            var left = mesh.Vertices[ring * 2];
            var right = mesh.Vertices[ring * 2 + 1];
            Assert.Equal(0f, left.TexCoord.X);
            Assert.Equal(1f, right.TexCoord.X);
            Assert.Equal(ring, left.TexCoord.Y, 1e-4f);
            Assert.Equal(-ring, left.Position.Z, 1e-4f);
            Assert.Equal(-2f, left.Position.X, 1e-4f);
            Assert.Equal(2f, right.Position.X, 1e-4f);
            Assert.Equal(Vector3.UnitY, left.Normal);
        }
    }

    [Fact]
    public void V_is_continuous_and_scales_with_meters_per_v()
    {
        var spline = Bend();
        var mesh = SplineExtruder.Extrude(spline, ExtrusionProfile.Flat(3), new ExtrudeOptions { Spacing = 0.7f, MetersPerV = 4 });
        var rings = mesh.Vertices.Count / 2;
        Assert.Equal(spline.Length / 4, mesh.Vertices[^1].TexCoord.Y, 1e-3f);
        Assert.Equal(0f, mesh.Vertices[0].TexCoord.Y);
        for (var ring = 1; ring < rings; ring++)
        {
            var step = mesh.Vertices[ring * 2].TexCoord.Y - mesh.Vertices[(ring - 1) * 2].TexCoord.Y;
            Assert.Equal(spline.Length / (rings - 1) / 4, step, 1e-4f);
            // V follows arc length: neighbouring rings are about one step of road apart.
            var centre = (mesh.Vertices[ring * 2].Position + mesh.Vertices[ring * 2 + 1].Position) / 2;
            var previous = (mesh.Vertices[(ring - 1) * 2].Position + mesh.Vertices[(ring - 1) * 2 + 1].Position) / 2;
            var gap = Vector3.Distance(centre, previous);
            Assert.True(gap <= step * 4 + 1e-3f);
            Assert.True(gap >= step * 4 * 0.97f);
        }
    }

    [Fact]
    public void Faces_point_outward_for_every_profile()
    {
        var cases = new (Spline Spline, ExtrusionProfile Profile)[]
        {
            (Bend(), ExtrusionProfile.Flat(4)),
            (Bend(), ExtrusionProfile.Road()),
            (Bend(), ExtrusionProfile.Circle(0.5f, 12)),
            (SplineTests.Circle(10, 12), ExtrusionProfile.Road(4)),
        };
        for (var caseIndex = 0; caseIndex < cases.Length; caseIndex++)
        {
            var (spline, profile) = cases[caseIndex];
            var mesh = SplineExtruder.Extrude(spline, profile, new ExtrudeOptions { Spacing = 0.8f });
            for (var i = 0; i < mesh.Indices.Count; i += 3)
            {
                var a = mesh.Vertices[(int)mesh.Indices[i]];
                var b = mesh.Vertices[(int)mesh.Indices[i + 1]];
                var c = mesh.Vertices[(int)mesh.Indices[i + 2]];
                var face = Vector3.Cross(b.Position - a.Position, c.Position - a.Position);
                Assert.True(face.LengthSquared() > 0, "degenerate triangle");
                Assert.True(Vector3.Dot(face, a.Normal + b.Normal + c.Normal) > 0, $"case {caseIndex}: triangle {i / 3} faces against its normals");
            }
        }
    }

    [Fact]
    public void Road_profile_makes_hard_edges_at_the_curbs()
    {
        var profile = ExtrusionProfile.Road(6, 0.15f, 0.3f, 0.3f);
        var mesh = SplineExtruder.Extrude(Straight(5), profile, new ExtrudeOptions { Spacing = 1 });
        var perRing = profile.Points.Count;
        Assert.Equal(6 * perRing, mesh.Vertices.Count);
        var degenerate = Enumerable.Range(0, perRing - 1).Count(i => profile.Points[i].Position == profile.Points[i + 1].Position);
        Assert.True(degenerate > 0);
        Assert.Equal(5 * (perRing - 1 - degenerate) * 6, mesh.Indices.Count);
        // The lane is flat and faces up; the curb's inner wall faces the lane.
        Assert.Contains(profile.Points, p => p.Position == new Vector2(-3, 0) && p.Normal == Vector2.UnitY);
        Assert.Contains(profile.Points, p => p.Position == new Vector2(-3, 0) && Vector2.Distance(p.Normal, Vector2.UnitX) < 1e-5f);
        // U is the planar position across the section: 0 at the outer left edge, 1 at the outer right.
        Assert.Equal(0.3f / 6.6f, profile.Points.First(p => p.Position == new Vector2(-3, 0)).U, 1e-5f);
        Assert.Equal(1f, profile.Points.Max(p => p.U), 1e-6f);
    }

    [Fact]
    public void Tangents_run_along_u_and_are_perpendicular_to_normals()
    {
        var mesh = SplineExtruder.Extrude(Bend(), ExtrusionProfile.Road(), new ExtrudeOptions { Spacing = 1 });
        foreach (var vertex in mesh.Vertices)
        {
            var tangent = new Vector3(vertex.Tangent.X, vertex.Tangent.Y, vertex.Tangent.Z);
            Assert.Equal(1f, tangent.Length(), 1e-4f);
            Assert.Equal(0f, Vector3.Dot(tangent, vertex.Normal), 1e-4f);
            Assert.True(vertex.Tangent.W is 1f or -1f);
        }
        // On the flat lane the tangent points to the road's right, which is +X for a road heading along -Z.
        var straight = SplineExtruder.Extrude(Straight(4), ExtrusionProfile.Flat(2), new ExtrudeOptions { Spacing = 1 });
        Assert.Equal(Vector3.UnitX, new Vector3(straight.Vertices[0].Tangent.X, straight.Vertices[0].Tangent.Y, straight.Vertices[0].Tangent.Z));
        // The handedness agrees with the one MeshData.ComputeTangents derives from the same UVs.
        var reference = SplineExtruder.Extrude(Straight(4), ExtrusionProfile.Flat(2), new ExtrudeOptions { Spacing = 1 });
        reference.ComputeTangents();
        Assert.Equal(reference.Vertices[0].Tangent.W, straight.Vertices[0].Tangent.W);
    }

    [Fact]
    public void Closed_spline_meets_itself_with_v_carrying_on()
    {
        var spline = SplineTests.Circle(8, 10);
        var profile = ExtrusionProfile.Flat(2);
        var mesh = SplineExtruder.Extrude(spline, profile, new ExtrudeOptions { Spacing = 1, MetersPerV = 2 });
        var last = mesh.Vertices.Count - 2;
        Assert.True(Vector3.Distance(mesh.Vertices[0].Position, mesh.Vertices[last].Position) < 2e-3f);
        Assert.True(Vector3.Distance(mesh.Vertices[1].Position, mesh.Vertices[last + 1].Position) < 2e-3f);
        Assert.Equal(spline.Length / 2, mesh.Vertices[last].TexCoord.Y, 1e-3f);
    }

    [Fact]
    public void Adaptive_spacing_is_sparse_on_straights_and_dense_on_bends()
    {
        var options = new ExtrudeOptions { Adaptive = true, Spacing = 5, MaxAngleDegrees = 3, MinSpacing = 0.05f };
        var straight = SplineExtruder.Extrude(Straight(20), ExtrusionProfile.Flat(2), options);
        Assert.Equal(5 * 2, straight.Vertices.Count); // 20 m at 5 m.

        var circle = SplineTests.Circle(6, 12);
        var curved = SplineExtruder.Extrude(circle, ExtrusionProfile.Flat(2), options);
        var rings = curved.Vertices.Count / 2;
        Assert.True(rings > 20, $"only {rings} sections on a circle");
        for (var i = 1; i < rings; i++)
        {
            var a = circle.GetTangentAtDistance(curved.Vertices[(i - 1) * 2].TexCoord.Y);
            var b = circle.GetTangentAtDistance(curved.Vertices[i * 2].TexCoord.Y);
            Assert.True(MathF.Acos(Math.Clamp(Vector3.Dot(a, b), -1, 1)) <= float.DegreesToRadians(3.05f));
        }
    }

    [Fact]
    public void Scale_widens_the_section()
    {
        var spline = new Spline(SplineType.Linear);
        spline.AddPoint(new SplinePoint(Vector3.Zero, Scale: 1));
        spline.AddPoint(new SplinePoint(new Vector3(0, 0, -10), Scale: 3));
        var mesh = SplineExtruder.Extrude(spline, ExtrusionProfile.Flat(2), new ExtrudeOptions { Spacing = 10 });
        Assert.Equal(2f, mesh.Vertices[1].Position.X - mesh.Vertices[0].Position.X, 1e-4f);
        Assert.Equal(6f, mesh.Vertices[3].Position.X - mesh.Vertices[2].Position.X, 1e-4f);
        var plain = SplineExtruder.Extrude(spline, ExtrusionProfile.Flat(2), new ExtrudeOptions { Spacing = 10, UseScale = false });
        Assert.Equal(2f, plain.Vertices[3].Position.X - plain.Vertices[2].Position.X, 1e-4f);
    }

    [Fact]
    public void Sub_range_covers_only_the_asked_stretch()
    {
        var mesh = SplineExtruder.Extrude(Straight(20), ExtrusionProfile.Flat(2),
            new ExtrudeOptions { Spacing = 1, StartDistance = 5, EndDistance = 9 });
        Assert.Equal(5 * 2, mesh.Vertices.Count);
        Assert.Equal(-5f, mesh.Vertices[0].Position.Z, 1e-4f);
        Assert.Equal(-9f, mesh.Vertices[^1].Position.Z, 1e-4f);
        Assert.Empty(SplineExtruder.Extrude(new Spline(), ExtrusionProfile.Flat(2)).Vertices);
    }

    [Fact]
    public void Capped_road_is_a_closed_solid_with_the_right_volume()
    {
        var profile = ExtrusionProfile.Road(6, 0.15f, 0.3f, 0.3f);
        var open = SplineExtruder.Extrude(Straight(10), profile, new ExtrudeOptions { Spacing = 1 });
        var capped = SplineExtruder.Extrude(Straight(10), profile, new ExtrudeOptions { Spacing = 1, CapStart = true, CapEnd = true });
        Assert.True(capped.Indices.Count > open.Indices.Count);

        // Cross-section: the slab under the lane and curbs plus the two curbs standing on it.
        const float area = (6 + 2 * 0.3f) * 0.3f + 2 * 0.3f * 0.15f;
        Assert.Equal(area * 10, SignedVolume(capped), 0.01f);

        // Both caps face away from the road.
        var start = capped.Vertices.Skip(open.Vertices.Count).First();
        Assert.Equal(Vector3.UnitZ, start.Normal, new Vector3Comparer());
    }

    [Fact]
    public void Capped_pipe_on_a_curve_has_the_volume_of_a_swept_circle()
    {
        var spline = Bend();
        var mesh = SplineExtruder.Extrude(spline, ExtrusionProfile.Circle(0.5f, 32),
            new ExtrudeOptions { Spacing = 0.25f, CapStart = true, CapEnd = true });
        var expected = MathF.PI * 0.25f * spline.Length;
        Assert.Equal(expected, SignedVolume(mesh), expected * 0.02f);
    }

    private sealed class Vector3Comparer : IEqualityComparer<Vector3>
    {
        public bool Equals(Vector3 x, Vector3 y) => Vector3.Distance(x, y) < 1e-4f;
        public int GetHashCode(Vector3 v) => 0;
    }

    [Fact]
    public void Ear_clipping_covers_a_concave_polygon_exactly()
    {
        // An L shape, listed clockwise: area 3.
        Vector2[] polygon = [new(0, 0), new(0, 2), new(1, 2), new(1, 1), new(2, 1), new(2, 0)];
        var triangles = SplineExtruder.Triangulate(polygon);
        Assert.Equal(4 * 3, triangles.Count);
        var area = 0f;
        for (var i = 0; i < triangles.Count; i += 3)
        {
            var a = polygon[triangles[i]];
            var b = polygon[triangles[i + 1]];
            var c = polygon[triangles[i + 2]];
            var signed = ((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)) / 2;
            Assert.True(signed >= 0, "triangle is not counter-clockwise");
            area += signed;
        }
        Assert.Equal(3f, area, 1e-5f);
    }
}

public class SplineDeformerTests
{
    /// <summary>A square rod of half-width <paramref name="half"/> along +X from 0 to <paramref name="length"/>, cut into slices.</summary>
    internal static MeshData Rod(float length = 1f, int slices = 8, float half = 0.1f)
    {
        var mesh = new MeshData();
        Vector3[] corners = [new(0, half, half), new(0, half, -half), new(0, -half, -half), new(0, -half, half)];
        for (var side = 0; side < 4; side++)
        {
            var a = corners[side];
            var b = corners[(side + 1) % 4];
            var normal = Vector3.Normalize(Vector3.Cross(Vector3.UnitX, b - a));
            var first = (uint)mesh.Vertices.Count;
            for (var s = 0; s <= slices; s++)
            {
                var x = length * s / slices;
                mesh.Vertices.Add(new Vertex(a + new Vector3(x, 0, 0), normal, new Vector2((float)s / slices, 0), new Vector4(Vector3.UnitX, 1)));
                mesh.Vertices.Add(new Vertex(b + new Vector3(x, 0, 0), normal, new Vector2((float)s / slices, 1), new Vector4(Vector3.UnitX, 1)));
            }
            for (var s = 0; s < slices; s++)
            {
                var i = first + (uint)s * 2;
                mesh.Indices.AddRange([i, i + 2, i + 1, i + 1, i + 2, i + 3]);
            }
        }
        return mesh;
    }

    private static Spline Curve() => SplineTests.Wiggle();

    [Fact]
    public void The_module_keeps_its_vertex_colours()
    {
        var rod = Rod();
        rod.Vertices[0] = rod.Vertices[0] with { Color = new(1, 0, 0, 1) };

        Assert.Equal(new Vector4(1, 0, 0, 1), SplineDeformer.Deform(Curve(), rod).Vertices[0].Color);
    }

    [Fact]
    public void Stretch_fits_a_whole_number_of_modules_to_the_length()
    {
        var spline = Curve();
        var rod = Rod();
        var mesh = SplineDeformer.Deform(spline, rod, new DeformOptions { Fit = ModuleFit.Stretch });
        var count = (int)MathF.Round(spline.Length / 1f);
        Assert.Equal(count * rod.Vertices.Count, mesh.Vertices.Count);
        Assert.Equal(count * rod.Indices.Count, mesh.Indices.Count);
        Assert.All(mesh.Indices, i => Assert.True(i < mesh.Vertices.Count));
    }

    [Fact]
    public void Repeat_keeps_the_natural_length_and_leaves_the_remainder_empty()
    {
        var spline = Spline.FromPositions(SplineType.Linear, false, [Vector3.Zero, new Vector3(0, 0, -10.6f)]);
        var mesh = SplineDeformer.Deform(spline, Rod(), new DeformOptions { Fit = ModuleFit.Repeat });
        Assert.Equal(10 * Rod().Vertices.Count, mesh.Vertices.Count);
        Assert.Equal(-10f, mesh.Vertices.Min(v => v.Position.Z), 1e-3f);
    }

    [Fact]
    public void Straight_spline_maps_module_axes_onto_the_frame()
    {
        var spline = Spline.FromPositions(SplineType.Linear, false, [Vector3.Zero, new Vector3(0, 0, -10)]);
        var rod = Rod(1, 4, 0.1f);
        var mesh = SplineDeformer.Deform(spline, rod, new DeformOptions { Offset = new Vector2(0.5f, 2) });
        // Module +X goes along the road (-Z); module Y goes up; module Z (Forward x Up) goes to the road's right (+X).
        for (var i = 0; i < rod.Vertices.Count; i++)
        {
            var p = rod.Vertices[i].Position;
            var expected = new Vector3(p.Z + 0.5f, p.Y + 2, -p.X);
            Assert.True(Vector3.Distance(expected, mesh.Vertices[i].Position) < 1e-3f, $"{expected} vs {mesh.Vertices[i].Position}");
        }
    }

    [Fact]
    public void Deformed_mesh_stays_inside_a_tube_around_the_curve()
    {
        const float half = 0.1f;
        var spline = Curve();
        var mesh = SplineDeformer.Deform(spline, Rod(1, 16, half), new DeformOptions());
        var radius = half * MathF.Sqrt(2);
        var farthest = 0f;
        foreach (var vertex in mesh.Vertices)
        {
            var distance = spline.Project(vertex.Position).Distance;
            farthest = MathF.Max(farthest, distance);
            Assert.True(distance <= radius + 0.01f, $"{distance} is outside the tube of radius {radius}");
        }
        Assert.True(farthest > radius - 0.02f, "the module collapsed onto the curve");
    }

    [Fact]
    public void Offset_moves_the_tube_off_the_curve()
    {
        var spline = SplineTests.Circle(10, 12);
        var mesh = SplineDeformer.Deform(spline, Rod(1, 16, 0.05f), new DeformOptions { Offset = new Vector2(1.5f, 0) });
        var distances = mesh.Vertices.Select(v => spline.Project(v.Position).Distance).ToArray();
        Assert.InRange(distances.Min(), 1.4f - 0.02f, 1.5f);
        Assert.InRange(distances.Max(), 1.5f, 1.6f + 0.02f);
    }

    [Fact]
    public void Recomputed_normals_are_unit_and_stay_perpendicular_to_the_path()
    {
        var spline = Curve();
        var mesh = SplineDeformer.Deform(spline, Rod(1, 16), new DeformOptions());
        foreach (var vertex in mesh.Vertices)
        {
            Assert.Equal(1f, vertex.Normal.Length(), 1e-4f);
            var tangent = spline.GetTangent(spline.Project(vertex.Position).Parameter);
            Assert.True(MathF.Abs(Vector3.Dot(vertex.Normal, tangent)) < 0.2f);
            // Faces point away from the axis of the rod.
            var axisPoint = spline.Project(vertex.Position).Point;
            Assert.True(Vector3.Dot(vertex.Normal, vertex.Position - axisPoint) > 0);
        }
    }

    [Fact]
    public void Kept_normals_are_rotated_with_the_frame()
    {
        var spline = Spline.FromPositions(SplineType.Linear, false, [Vector3.Zero, new Vector3(0, 0, -4)]);
        var kept = SplineDeformer.Deform(spline, Rod(1, 2), new DeformOptions { RecomputeNormals = false });
        var source = Rod(1, 2);
        for (var i = 0; i < source.Vertices.Count; i++)
        {
            // Module normal (0, 0, 1) is the module's "right", which becomes world +X.
            var n = source.Vertices[i].Normal;
            var expected = new Vector3(n.Z, n.Y, -n.X);
            Assert.True(Vector3.Distance(expected, kept.Vertices[i].Normal) < 1e-4f);
        }
    }

    [Fact]
    public void Bad_arguments_are_rejected_and_empty_input_yields_nothing()
    {
        Assert.Throws<ArgumentException>(() => SplineDeformer.Deform(Curve(), Rod(), new DeformOptions { Up = Vector3.UnitX }));
        Assert.Empty(SplineDeformer.Deform(new Spline(), Rod()).Vertices);
        Assert.Empty(SplineDeformer.Deform(Curve(), new MeshData()).Vertices);
    }
}

[Collection("Physics")]
public class RoadColliderTests
{
    [PhysXFact]
    public void Raycast_hits_the_top_of_a_cooked_road()
    {
        var spline = Spline.FromPositions(SplineType.CatmullRom, false,
            [new Vector3(0, 0, 0), new Vector3(10, 0, -10), new Vector3(25, 0, -12), new Vector3(35, 0, -25)]);
        var mesh = SplineExtruder.Extrude(spline, ExtrusionProfile.Road(6, 0.15f, 0.3f, 0.3f), new ExtrudeOptions { Spacing = 0.5f });
        using var world = new PhysicsWorld();
        var road = world.CreateStaticMesh(mesh);

        for (var d = 1f; d < spline.Length - 1; d += spline.Length / 9)
        {
            var frame = spline.GetFrameAtDistance(d);
            // Down onto the middle of the lane.
            Assert.True(world.Raycast(frame.Position + Vector3.UnitY * 5, -Vector3.UnitY, 20, out var hit), $"no hit at {d}");
            Assert.Same(road, hit.Body);
            Assert.Equal(5f, hit.Distance, 0.01f);
            Assert.Equal(0f, hit.Point.Y, 0.01f);
            Assert.True(hit.Normal.Y > 0.99f);

            // Down onto the top of the curb, which is higher.
            var curb = frame.Position + frame.Right * 3.15f + Vector3.UnitY * 5;
            Assert.True(world.Raycast(curb, -Vector3.UnitY, 20, out var curbHit));
            Assert.Equal(0.15f, curbHit.Point.Y, 0.01f);

            // Off the side of the road there is nothing.
            Assert.False(world.Raycast(frame.Position + frame.Right * 6 + Vector3.UnitY * 5, -Vector3.UnitY, 20, out _));
        }
    }

    [PhysXFact]
    public void Collider_matches_the_mesh_after_the_spline_is_edited()
    {
        var spline = Spline.FromPositions(SplineType.Linear, false, [Vector3.Zero, new Vector3(0, 0, -10)]);
        using var world = new PhysicsWorld();
        var profile = ExtrusionProfile.Flat(4);
        world.CreateStaticMesh(SplineExtruder.Extrude(spline, profile));
        Assert.False(world.Raycast(new Vector3(0, 5, -15), -Vector3.UnitY, 20, out _));

        spline.AddPoint(new Vector3(0, 3, -20));
        var bodies = world.Bodies.Count;
        world.CreateStaticMesh(SplineExtruder.Extrude(spline, profile));
        Assert.Equal(bodies + 1, world.Bodies.Count);
        Assert.True(world.Raycast(new Vector3(0, 10, -15), -Vector3.UnitY, 20, out var hit));
        Assert.Equal(1.5f, hit.Point.Y, 0.05f);
    }

    [PhysXFact]
    public void Rays_pass_through_the_back_of_a_one_sided_strip()
    {
        var spline = Spline.FromPositions(SplineType.Linear, false, [Vector3.Zero, new Vector3(0, 0, -10)]);
        using var world = new PhysicsWorld();
        world.CreateStaticMesh(SplineExtruder.Extrude(spline, ExtrusionProfile.Flat(4)));
        Assert.True(world.Raycast(new Vector3(0, 3, -5), -Vector3.UnitY, 10, out _));
        Assert.False(world.Raycast(new Vector3(0, -3, -5), Vector3.UnitY, 10, out _));
    }

    [PhysXFact]
    public void Triangle_meshes_cannot_be_dynamic_and_empty_meshes_are_rejected()
    {
        using var world = new PhysicsWorld();
        var mesh = MeshData.Cube(1);
        Assert.Throws<ArgumentException>(() => world.CreateDynamic(new ColliderShape.TriangleMesh(mesh), Vector3.Zero));
        Assert.Throws<ArgumentException>(() => world.CreateStaticMesh(new MeshData()));
    }

    [PhysXFact]
    public void Ball_rolls_onto_a_banked_road_and_stays_on_it()
    {
        var spline = Spline.FromPositions(SplineType.Linear, false, [Vector3.Zero, new Vector3(0, 0, -20)]);
        var mesh = SplineExtruder.Extrude(spline, ExtrusionProfile.Road(6, 0.15f, 0.3f, 0.3f), new ExtrudeOptions { Spacing = 2 });
        using var world = new PhysicsWorld();
        world.CreateStaticMesh(mesh, material: world.CreateMaterial(0.8f, 0.8f, 0f));
        var ball = world.CreateDynamic(new ColliderShape.Sphere(0.5f), new Vector3(0, 2, -10), material: world.CreateMaterial(0.8f, 0.8f, 0f));
        for (var i = 0; i < 240; i++) world.Advance(1f / 60f);
        Assert.Equal(0.5f, ball.Position.Y, 0.05f);
    }
}
