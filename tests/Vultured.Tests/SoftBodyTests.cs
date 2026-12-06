using System.Diagnostics;
using System.Numerics;
using Vultured.Physics;
using Vultured.Physics.Soft;
using Xunit.Abstractions;

namespace Vultured.Tests;

public class ClothTests
{
    private const float Step = 1f / 60f;

    private static float[] Strains(SoftObject body)
    {
        var x = body.Positions;
        var edges = body.EdgeParticles;
        var rest = body.EdgeRestLengths;
        var strains = new float[rest.Length];
        for (var i = 0; i < rest.Length; i++) strains[i] = Vector3.Distance(x[edges[2 * i]], x[edges[2 * i + 1]]) / rest[i] - 1;
        return strains;
    }

    private static float RmsSpeed(SoftObject body)
    {
        float sum = 0, mass = 0;
        for (var i = 0; i < body.ParticleCount; i++)
        {
            if (body.InverseMasses[i] == 0) continue;
            sum += body.Velocities[i].LengthSquared() / body.InverseMasses[i];
            mass += 1 / body.InverseMasses[i];
        }
        return MathF.Sqrt(sum / mass);
    }

    private static void AssertFinite(SoftObject body)
    {
        foreach (var p in body.Positions) Assert.True(float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z), $"Non-finite position {p}.");
    }

    [Fact]
    public void Cloth_hanging_from_two_pins_settles_with_bounded_stretch()
    {
        var world = new SoftWorld();
        var cloth = world.Add(Cloth.Create(new ClothOptions { Width = 1, Length = 1, Columns = 24, Rows = 24, Center = new Vector3(0, 2, 0) }));
        cloth.Damping = 1f;
        // Corners held 0.8 m apart, so the top edge sags between them as a real hung sheet does.
        cloth.Pin(cloth.ParticleAt(0, 0), new Vector3(-0.4f, 2, -0.5f));
        cloth.Pin(cloth.ParticleAt(23, 0), new Vector3(0.4f, 2, -0.5f));

        for (var i = 0; i < 9 * 60; i++) world.Step(Step);
        var farEdge = cloth.Positions[cloth.ParticleAt(12, 23)];
        for (var i = 0; i < 60; i++) world.Step(Step);

        AssertFinite(cloth);
        // Settled: the free edge holds its place over the last second. A small flutter stays on the free sides.
        Assert.True(Vector3.Distance(farEdge, cloth.Positions[cloth.ParticleAt(12, 23)]) < 0.01f,
            $"Far edge moved from {farEdge} to {cloth.Positions[cloth.ParticleAt(12, 23)]} in the last second.");
        Assert.True(RmsSpeed(cloth) < 0.1f, $"Still moving at {RmsSpeed(cloth)} m/s (root mean square).");
        // A handful of edges in folds trapped by the corners' jump stay stretched more; the cloth as a whole does not.
        var strains = Strains(cloth);
        Array.Sort(strains);
        Assert.True(strains.Average() < 0.005f, $"Mean stretch {strains.Average():P2}.");
        Assert.True(strains[(int)(strains.Length * 0.99)] < 0.04f, $"99th percentile stretch {strains[(int)(strains.Length * 0.99)]:P1}.");
        Assert.True(strains[^1] < 0.15f, $"Largest stretch {strains[^1]:P1}.");
        // It hangs: the free far edge is now about a cloth length below the pins.
        Assert.True(cloth.Positions[cloth.ParticleAt(12, 23)].Y < 1.2f);
        Assert.Equal(new Vector3(-0.4f, 2, -0.5f), cloth.Positions[cloth.ParticleAt(0, 0)]);
    }

    [Fact]
    public void Energy_does_not_grow_over_ten_seconds_without_damping()
    {
        var world = new SoftWorld();
        var cloth = world.Add(Cloth.Create(new ClothOptions { Width = 1, Length = 1, Columns = 20, Rows = 20, Center = new Vector3(0, 2, 0) }));
        cloth.Damping = 0;
        cloth.Pin(cloth.ParticleAt(0, 0));
        cloth.Pin(cloth.ParticleAt(19, 0));
        var initial = cloth.Energy(world.Gravity);
        // A drop of the whole cloth by its own length, the scale of energy that moves around as it swings.
        var scale = cloth.TotalMass * 9.81f * 1f;

        var highest = float.MinValue;
        for (var i = 0; i < 10 * 60; i++)
        {
            world.Step(Step);
            highest = MathF.Max(highest, cloth.Energy(world.Gravity));
        }

        AssertFinite(cloth);
        Assert.True(highest <= initial + 0.02f * scale, $"Energy rose from {initial} to {highest} J (scale {scale} J).");
    }

    [Fact]
    public void Flat_cloth_without_gravity_stays_flat()
    {
        var world = new SoftWorld(options: new SoftWorldOptions { Gravity = Vector3.Zero });
        var cloth = world.Add(Cloth.Create(new ClothOptions { Columns = 10, Rows = 7, Width = 1.3f, Length = 0.8f, Rotation = Quaternion.CreateFromYawPitchRoll(0.3f, 0.7f, 0.2f) }));
        var before = cloth.Positions.ToArray();
        for (var i = 0; i < 60; i++) world.Step(Step);
        // Only float rounding moves it (velocity is a position difference over a 1/600 s substep).
        for (var i = 0; i < before.Length; i++) Assert.True(Vector3.Distance(before[i], cloth.Positions[i]) < 1e-3f);
    }

    [Fact]
    public void Bending_resists_folding()
    {
        float Sag(float compliance)
        {
            var world = new SoftWorld();
            var cloth = world.Add(Cloth.Create(new ClothOptions { Width = 0.3f, Length = 0.1f, Columns = 7, Rows = 3, BendCompliance = compliance }));
            for (var row = 0; row < 3; row++)
            {
                cloth.Pin(cloth.ParticleAt(0, row));
                cloth.Pin(cloth.ParticleAt(1, row));
            }
            for (var i = 0; i < 180; i++) world.Step(Step);
            return -cloth.Positions[cloth.ParticleAt(6, 1)].Y;
        }
        // A short cantilevered strip droops less when bending is stiffer. (Long strips droop more than the
        // compliance says: one solver pass per substep spreads the moment slowly along many hinges.)
        Assert.True(Sag(1e1f) < 0.25f * Sag(1e3f), $"Stiff sag {Sag(1e1f)}, soft sag {Sag(1e3f)}.");
        Assert.True(Sag(1e3f) < Sag(1e5f), $"Sag {Sag(1e3f)} at 1e3, {Sag(1e5f)} at 1e5.");
    }

    [Fact]
    public void Dihedral_gradient_matches_finite_differences()
    {
        Vector3[] x = [new(0, 0, 0), new(1, 0.1f, 0), new(0.4f, 0.3f, 0.9f), new(0.6f, -0.5f, -0.8f)];
        Assert.True(Cloth.DihedralGradient(x[0], x[1], x[2], x[3], out var theta, out var gp, out var gq, out var g1, out var g2));
        Vector3[] gradient = [gp, gq, g1, g2];
        const float h = 1e-3f;
        for (var corner = 0; corner < 4; corner++)
        for (var axis = 0; axis < 3; axis++)
        {
            var moved = (Vector3[])x.Clone();
            var offset = Vector3.Zero;
            offset[axis] = h;
            moved[corner] += offset;
            Cloth.DihedralGradient(moved[0], moved[1], moved[2], moved[3], out var plus, out _, out _, out _, out _);
            moved[corner] -= 2 * offset;
            Cloth.DihedralGradient(moved[0], moved[1], moved[2], moved[3], out var minus, out _, out _, out _, out _);
            Assert.Equal((plus - minus) / (2 * h), gradient[corner][axis], 0.01f);
        }
        // Flat and consistently wound reads as zero.
        Assert.True(Cloth.DihedralGradient(x[0], x[1], new Vector3(0.5f, 0.05f, 1), new Vector3(0.5f, 0.05f, -1), out theta, out _, out _, out _, out _));
        Assert.Equal(0f, theta, 1e-5f);
    }

    [Fact]
    public void Wind_blows_a_flag_downstream()
    {
        var world = new SoftWorld { Wind = new Vector3(6, 0, 0) };
        // A vertical flag in the XY plane, pinned along its left edge.
        var cloth = world.Add(Cloth.Create(new ClothOptions
        {
            Width = 1.2f, Length = 0.8f, Columns = 16, Rows = 11, Center = new Vector3(0.6f, 2, 0),
            Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2),
        }));
        for (var row = 0; row < cloth.Rows; row++) cloth.Pin(cloth.ParticleAt(0, row));

        for (var i = 0; i < 3 * 60; i++) world.Step(Step);

        // Without wind it would hang down to x ≈ 0; the wind holds the free edge out to the +X side.
        var tip = cloth.Positions[cloth.ParticleAt(15, 5)];
        Assert.True(tip.X > 0.8f, $"Free edge at {tip}.");
        AssertFinite(cloth);
    }

    [Fact]
    public void Two_sided_vertices_mirror_the_front()
    {
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);
        var expectedNormal = Vector3.Transform(Vector3.UnitY, rotation);
        var cloth = Cloth.Create(new ClothOptions { Columns = 4, Rows = 3, Rotation = rotation });
        var data = cloth.CreateMeshData();
        Assert.Equal(2 * cloth.ParticleCount, data.Vertices.Count);
        Assert.Equal(2 * cloth.Triangles.Length, data.Indices.Count);
        var vertices = new Vertex[data.Vertices.Count];
        cloth.WriteVertices(vertices, 1f);
        for (var i = 0; i < cloth.ParticleCount; i++)
        {
            var back = cloth.ParticleCount + i;
            Assert.True(Vector3.Distance(expectedNormal, vertices[i].Normal) < 1e-5f);
            Assert.Equal(-vertices[i].Normal, vertices[back].Normal);
            Assert.Equal(vertices[i].Position, vertices[back].Position);
            Assert.Equal(-vertices[i].Tangent.W, vertices[back].Tangent.W);
            Assert.Equal(vertices[i], data.Vertices[i]);
            Assert.Equal(vertices[back], data.Vertices[back]);
        }
        for (var i = 0; i < cloth.Triangles.Length; i += 3)
        {
            var back = cloth.Triangles.Length + i;
            var offset = (uint)cloth.ParticleCount;
            Assert.Equal(data.Indices[i] + offset, data.Indices[back]);
            Assert.Equal(data.Indices[i + 2] + offset, data.Indices[back + 1]);
            Assert.Equal(data.Indices[i + 1] + offset, data.Indices[back + 2]);
        }
    }

    [Fact]
    public void Ground_plane_stops_cloth()
    {
        var world = new SoftWorld(options: new SoftWorldOptions { GroundHeight = 0.5f });
        var cloth = world.Add(Cloth.Create(new ClothOptions { Columns = 12, Rows = 12, Center = new Vector3(0, 1.5f, 0) }));
        for (var i = 0; i < 2 * 60; i++) world.Step(Step);
        foreach (var p in cloth.Positions) Assert.True(p.Y >= 0.5f + cloth.CollisionRadius - 1e-4f, $"Particle at {p}.");
    }
}

public class SoftBodyTests
{
    private const float Step = 1f / 60f;

    [Fact]
    public void Box_lattice_has_six_positive_tetrahedra_per_cube_and_the_right_volume()
    {
        var mesh = TetMesh.Box(new Vector3(1, 0.5f, 2), cells: 4);
        Assert.Equal(2 * 1 * 4 * 6, mesh.TetrahedronCount);
        Assert.Equal(1f, mesh.TotalVolume(), 1e-4f);
        for (var t = 0; t < mesh.TetrahedronCount; t++) Assert.True(TetMesh.Volume(mesh.Vertices, mesh.Tetrahedra, 4 * t) > 0);
    }

    [Fact]
    public void Sphere_lattice_approximates_the_ball()
    {
        var mesh = TetMesh.Sphere(0.5f, cellsAcross: 9);
        Assert.InRange(mesh.TetrahedronCount, 1800, 2600);
        Assert.Equal(4f / 3 * MathF.PI * 0.125f, mesh.TotalVolume(), 0.1f * 0.52f);
    }

    [Fact]
    public void Surface_of_a_box_faces_outwards()
    {
        var mesh = TetMesh.Box(new Vector3(1), cells: 3);
        var surface = mesh.SurfaceMeshData();
        // 6 sides × 9 squares × 2 triangles.
        Assert.Equal(6 * 9 * 2 * 3, surface.Indices.Count);
        for (var i = 0; i < surface.Indices.Count; i += 3)
        {
            var a = surface.Vertices[(int)surface.Indices[i]].Position;
            var b = surface.Vertices[(int)surface.Indices[i + 1]].Position;
            var c = surface.Vertices[(int)surface.Indices[i + 2]].Position;
            Assert.True(Vector3.Dot(Vector3.Cross(b - a, c - a), (a + b + c) / 3) > 0);
        }
    }

    [Fact]
    public void Soft_cube_dropped_on_the_ground_keeps_its_volume_and_rests_on_it()
    {
        var world = new SoftWorld(options: new SoftWorldOptions { GroundHeight = 0 });
        var cube = world.Add(SoftBody.Create(TetMesh.Box(new Vector3(0.5f), cells: 5),
            new SoftBodyOptions { Position = new Vector3(0, 1, 0), Rotation = Quaternion.CreateFromYawPitchRoll(0.4f, 0.3f, 0.2f), EdgeCompliance = 1e-4f }));
        cube.Damping = 3f; // Jelly wobbles for a while otherwise.
        var lowestVolume = cube.RestVolume;

        for (var i = 0; i < 5 * 60; i++)
        {
            world.Step(Step);
            lowestVolume = MathF.Min(lowestVolume, cube.Volume());
        }

        Assert.InRange(cube.Volume() / cube.RestVolume, 0.97f, 1.03f);
        Assert.True(lowestVolume / cube.RestVolume > 0.9f, $"Volume dipped to {lowestVolume / cube.RestVolume:P1} on impact.");
        var (min, _) = cube.Bounds();
        Assert.Equal(cube.CollisionRadius, min.Y, 0.005f);
        Assert.True(cube.Velocities.ToArray().Max(v => v.Length()) < 0.05f);
    }

    [Fact]
    public void Skin_follows_the_tetrahedra()
    {
        var world = new SoftWorld(options: new SoftWorldOptions { GroundHeight = 0 });
        var ball = world.Add(SoftBody.Create(TetMesh.Sphere(0.5f, 6), new SoftBodyOptions { Position = new Vector3(0, 1, 0) },
            MeshData.Sphere(0.5f, 16, 8)));
        for (var i = 0; i < 60; i++) world.Step(Step);
        var vertices = new Vertex[ball.CreateMeshData().Vertices.Count];
        ball.WriteVertices(vertices, 1f);
        var center = Vector3.Zero;
        foreach (var p in ball.Positions) center += p;
        center /= ball.ParticleCount;
        foreach (var v in vertices)
        {
            // The skin stays a ball around the lattice and its normals face out.
            Assert.InRange(Vector3.Distance(v.Position, center), 0.3f, 0.65f);
            Assert.True(Vector3.Dot(v.Normal, v.Position - center) > 0);
        }
    }
}

[Collection("Physics")]
public class SoftPhysXTests
{
    private const float Frame = 1f / 60f;

    private static void Run(PhysicsWorld world, float seconds, Action? check = null)
    {
        for (var t = 0f; t < seconds; t += Frame)
        {
            world.Advance(Frame);
            check?.Invoke();
        }
    }

    [PhysXFact]
    public void Cloth_stays_outside_a_static_box_and_sphere()
    {
        using var physics = new PhysicsWorld();
        physics.CreateStatic(new ColliderShape.Box(new Vector3(0.6f, 0.4f, 0.6f)), new Vector3(-1, 0.2f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f));
        physics.CreateStatic(new ColliderShape.Sphere(0.4f), new Vector3(1, 0.4f, 0));
        using var world = new SoftWorld(physics);
        var onBox = world.Add(Cloth.Create(new ClothOptions { Columns = 20, Rows = 20, Width = 1.2f, Length = 1.2f, Center = new Vector3(-1, 1, 0) }));
        var onSphere = world.Add(Cloth.Create(new ClothOptions { Columns = 20, Rows = 20, Width = 1.2f, Length = 1.2f, Center = new Vector3(1, 1.2f, 0) }));
        var boxInverse = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -0.5f);
        var deepest = 0f;

        Run(physics, 3f, () =>
        {
            foreach (var p in onBox.Positions)
            {
                var local = Vector3.Abs(Vector3.Transform(p - new Vector3(-1, 0.2f, 0), boxInverse));
                var outside = Vector3.Max(local - new Vector3(0.3f, 0.2f, 0.3f), Vector3.Zero).Length();
                if (local.X < 0.3f && local.Y < 0.2f && local.Z < 0.3f) outside = -1; // Inside the box.
                deepest = MathF.Max(deepest, onBox.CollisionRadius - outside);
            }
            foreach (var p in onSphere.Positions)
                deepest = MathF.Max(deepest, 0.4f + onSphere.CollisionRadius - Vector3.Distance(p, new Vector3(1, 0.4f, 0)));
        });

        Assert.True(deepest < 0.005f, $"A particle went {deepest * 1000:F1} mm into its collider's margin.");
        // Both drape: the middle rests on top, the corners hang below it.
        Assert.Equal(0.4f + onBox.CollisionRadius, onBox.Positions[onBox.ParticleAt(10, 10)].Y, 0.01f);
        Assert.True(onSphere.Positions[0].Y < 0.6f);
    }

    [PhysXFact]
    public void Soft_cube_rests_on_a_heightfield()
    {
        using var physics = new PhysicsWorld();
        var heights = new float[9 * 9];
        Array.Fill(heights, 0.3f);
        heights[0] = 0; // A non-flat corner so the heights get a real quantisation step.
        physics.CreateHeightfield(heights, 9, 9, spacing: 1f, position: new Vector3(-4, 0, -4));
        using var world = new SoftWorld(physics);
        var cube = world.Add(SoftBody.Create(TetMesh.Box(new Vector3(0.4f), 4), new SoftBodyOptions { Position = new Vector3(0.1f, 1, 0.2f) }));
        cube.Damping = 1f;

        Run(physics, 3f);

        var (min, _) = cube.Bounds();
        Assert.Equal(0.3f + cube.CollisionRadius, min.Y, 0.01f);
        Assert.InRange(cube.Volume() / cube.RestVolume, 0.97f, 1.03f);
    }

    [PhysXFact]
    public void Soft_body_pushes_a_dynamic_box()
    {
        using var physics = new PhysicsWorld(new PhysicsWorldOptions { Gravity = Vector3.Zero });
        var crate = physics.CreateDynamic(new ColliderShape.Box(new Vector3(1, 0.2f, 1)), new Vector3(0, 0, 0), density: 100f);
        using var world = new SoftWorld(physics);
        var cube = world.Add(SoftBody.Create(TetMesh.Box(new Vector3(0.3f), 3), new SoftBodyOptions { Position = new Vector3(0, 0.6f, 0) }));

        Run(physics, 1f);

        // Weightless crate, falling jelly: the crate is shoved down, and the jelly sits on it rather than in it.
        Assert.True(crate.LinearVelocity.Y < -0.1f, $"Crate velocity {crate.LinearVelocity}.");
        var (min, _) = cube.Bounds();
        Assert.True(min.Y > crate.Position.Y + 0.1f - 0.01f, $"Jelly bottom {min.Y}, crate top {crate.Position.Y + 0.1f}.");
    }

    [PhysXFact]
    public void Particle_pinned_to_a_body_follows_it()
    {
        using var physics = new PhysicsWorld(new PhysicsWorldOptions { Gravity = Vector3.Zero });
        var carrier = physics.CreateDynamic(new ColliderShape.Sphere(0.1f), new Vector3(0, 2, 0));
        carrier.LinearVelocity = new Vector3(1, 0.5f, 0);
        carrier.AngularVelocity = new Vector3(0, 2, 0);
        using var world = new SoftWorld(physics);
        var cloth = world.Add(Cloth.Create(new ClothOptions { Columns = 8, Rows = 8, Width = 0.5f, Length = 0.5f, Center = new Vector3(0.25f, 1.8f, 0.25f) }));
        var corner = cloth.ParticleAt(0, 0);
        var offset = cloth.Positions[corner] - carrier.Position;
        cloth.PinToBody(corner, carrier);

        Run(physics, 1.5f, () =>
        {
            var expected = carrier.Position + Vector3.Transform(offset, carrier.Rotation);
            Assert.True(Vector3.Distance(expected, cloth.Positions[corner]) < 1e-4f,
                $"Pinned particle {cloth.Positions[corner]}, body point {expected}.");
        });

        Assert.Equal(physics.StepCount, world.StepCount);
        Assert.True(carrier.Position.X > 1.2f); // It really moved.
        // The rest of the cloth trails behind on its edges.
        Assert.True(Vector3.Distance(cloth.Positions[cloth.ParticleAt(1, 0)], cloth.Positions[corner]) < 0.08f);
    }
}

/// <summary>CPU simulation timings. Run this class on its own in Release for comparable measurements.</summary>
public class SoftBenchmarks(ITestOutputHelper output)
{
    private void Measure(string name, SoftWorld world, SoftObject body)
    {
        const int warmup = 60, steps = 300;
        for (var i = 0; i < warmup; i++) world.Step(1f / 60f);
        var before = body.Positions.ToArray();
        var startingStep = world.StepCount;
        var times = new double[steps];
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < steps; i++)
        {
            var start = Stopwatch.GetTimestamp();
            world.Step(1f / 60f);
            times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Assert.Equal(steps, world.StepCount - startingStep);
        Assert.False(body.Positions.SequenceEqual(before));
        foreach (var p in body.Positions) Assert.True(float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z));
        Array.Sort(times);
        output.WriteLine($"{name}: median {times[steps / 2]:F3} ms, p90 {times[steps * 9 / 10]:F3} ms, min {times[0]:F3} ms per 1/60 s step " +
                         $"({world.Substeps} substeps), {allocated} bytes allocated on the test thread over {steps} steps");
    }

    [Fact]
    public void Cloth_64x64()
    {
        var world = new SoftWorld { Wind = new Vector3(4, 0, 1) };
        var cloth = world.Add(Cloth.Create(new ClothOptions { Columns = 64, Rows = 64, Width = 2, Length = 2, Center = new Vector3(0, 2, 0) }));
        cloth.Pin(cloth.ParticleAt(0, 0));
        cloth.Pin(cloth.ParticleAt(63, 0));
        output.WriteLine($"{cloth.ParticleCount} particles, {cloth.EdgeCount} edges, {cloth.BendCount} bending elements, {cloth.Triangles.Length / 3} triangles");
        Measure("cloth 64x64", world, cloth);
    }

    [Fact]
    public void Soft_body_2k_tets()
    {
        var world = new SoftWorld(options: new SoftWorldOptions { GroundHeight = 0 });
        var body = world.Add(SoftBody.Create(TetMesh.Box(new Vector3(1), 7), new SoftBodyOptions { Position = new Vector3(0, 1, 0) }));
        output.WriteLine($"{body.ParticleCount} particles, {body.EdgeCount} edges, {body.TetrahedronCount} tetrahedra");
        Measure("soft body", world, body);
        Assert.InRange(body.Volume() / body.RestVolume, 0.97f, 1.03f);
        Assert.Equal(body.CollisionRadius, body.Bounds().Min.Y, 0.005f);
    }
}
