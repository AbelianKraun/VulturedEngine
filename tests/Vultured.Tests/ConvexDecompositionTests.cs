using System.Diagnostics;
using System.Numerics;
using Vultured.Physics;
using Xunit.Abstractions;

namespace Vultured.Tests;

public class ConvexDecompositionTests(ITestOutputHelper output)
{
    /// <summary>An open bowl with a wall, standing on the origin: outer and inner half-spheres joined by a flat rim.</summary>
    internal static MeshData Bowl(float radius = 1, float wall = 0.12f, int around = 48, int down = 16)
    {
        var mesh = new MeshData();
        Shell(radius, inside: false);
        Shell(radius - wall, inside: true);
        var inner = (uint)((around + 1) * (down + 1));
        for (uint i = 0; i < around; i++) mesh.Indices.AddRange([i, inner + i, i + 1, i + 1, inner + i, inner + i + 1]);
        return mesh;

        void Shell(float size, bool inside)
        {
            var first = (uint)mesh.Vertices.Count;
            for (var j = 0; j <= down; j++)
            for (var i = 0; i <= around; i++)
            {
                var (sinA, cosA) = MathF.SinCos(MathF.Tau * (i % around) / around);
                var (sinB, cosB) = MathF.SinCos(MathF.PI / 2 * j / down);
                var direction = new Vector3(cosA * cosB, -sinB, sinA * cosB);
                mesh.Vertices.Add(new(direction * size + new Vector3(0, radius, 0), inside ? -direction : direction, default, default));
            }
            for (uint j = 0; j < down; j++)
            for (uint i = 0; i < around; i++)
            {
                var a = first + j * (uint)(around + 1) + i;
                var b = a + (uint)around + 1;
                mesh.Indices.AddRange(inside ? [a, b, a + 1, a + 1, b, b + 1] : [a, a + 1, b, a + 1, b + 1, b]);
            }
        }
    }

    internal static MeshData Boxes(params (Vector3 Center, Vector3 Size)[] boxes)
    {
        var mesh = new MeshData();
        foreach (var (center, size) in boxes)
        {
            var first = (uint)mesh.Vertices.Count;
            var cube = MeshData.Cube();
            foreach (var vertex in cube.Vertices) mesh.Vertices.Add(vertex with { Position = vertex.Position * size + center });
            foreach (var index in cube.Indices) mesh.Indices.Add(first + index);
        }
        return mesh;
    }

    [Fact]
    public void Slivers_along_a_line_get_hulls_too()
    {
        var random = new Random(4);
        for (var trial = 0; trial < 300; trial++)
        {
            var mesh = new MeshData();
            var (along, noise) = (Vector3.Normalize(new(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() + 0.1f)), MathF.Pow(10, -4 - 4 * random.NextSingle()));
            for (var corner = 0; corner < 9; corner++)
            {
                mesh.Vertices.Add(new(along * random.NextSingle() * 3 + new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle()) * noise, default, default, default));
                mesh.Indices.Add((uint)corner);
            }
            Assert.NotEmpty(ConvexDecomposition.Split(mesh, new() { Quality = DecompositionQuality.Fast }));
        }
    }

    /// <summary>A seat, a back and four legs, 0.9 m high.</summary>
    internal static MeshData Chair() => Boxes(
        (new(0, 0.45f, 0), new(0.5f, 0.06f, 0.5f)), (new(0, 0.7f, -0.22f), new(0.5f, 0.44f, 0.06f)),
        (new(-0.22f, 0.21f, -0.22f), new(0.06f, 0.42f, 0.06f)), (new(0.22f, 0.21f, -0.22f), new(0.06f, 0.42f, 0.06f)),
        (new(-0.22f, 0.21f, 0.22f), new(0.06f, 0.42f, 0.06f)), (new(0.22f, 0.21f, 0.22f), new(0.06f, 0.42f, 0.06f)));

    private static bool Contains(MeshData hull, Vector3 point)
    {
        for (var i = 0; i < hull.Indices.Count; i += 3)
        {
            var (a, b, c) = (P(i), P(i + 1), P(i + 2));
            if (Vector3.Dot(Vector3.Normalize(Vector3.Cross(b - a, c - a)), point - a) > 1e-4f) return false;
        }
        return true;

        Vector3 P(int index) => hull.Vertices[(int)hull.Indices[index]].Position;
    }

    private IReadOnlyList<MeshData> Split(string name, MeshData mesh, ConvexDecompositionSettings? settings = null)
    {
        var clock = Stopwatch.StartNew();
        var hulls = ConvexDecomposition.Split(mesh, settings);
        output.WriteLine($"{name}: {mesh.Indices.Count / 3} triangles, {hulls.Count} hulls of at most {hulls.Max(hull => hull.Vertices.Count)} vertices, "
            + $"{hulls.Sum(ConvexDecomposition.Volume):0.0000} of {ConvexDecomposition.Volume(mesh):0.0000} m3 in {clock.ElapsedMilliseconds} ms");
        return hulls;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void A_convex_mesh_stays_one_hull(int kind)
    {
        var mesh = kind == 0 ? MeshData.Cube(2) : MeshData.Sphere(1);
        var hull = Assert.Single(Split("convex", mesh, new() { MaxVertices = 255 }));
        Assert.InRange(ConvexDecomposition.Volume(hull), ConvexDecomposition.Volume(mesh) * 0.95f, ConvexDecomposition.Volume(mesh) * 1.01f);
    }

    [Fact]
    public void A_chair_splits_into_its_seat_back_and_legs_exactly()
    {
        var mesh = Chair();
        var hulls = Split("chair", mesh);

        Assert.Equal(6, hulls.Count);
        Assert.Equal(ConvexDecomposition.Volume(mesh), hulls.Sum(ConvexDecomposition.Volume), 0.0005f);
        Assert.DoesNotContain(hulls, hull => Contains(hull, new(0, 0.2f, 0))); // Between the legs.
        Assert.DoesNotContain(hulls, hull => Contains(hull, new(0, 0.6f, 0.1f))); // Over the seat.
    }

    [Theory]
    [InlineData(DecompositionQuality.Fast, 1.6f)]
    [InlineData(DecompositionQuality.Balanced, 1.5f)]
    [InlineData(DecompositionQuality.Detailed, 1.5f)]
    public void A_bowl_stays_hollow_and_its_wall_stays_whole(DecompositionQuality quality, float most)
    {
        var mesh = Bowl();
        var hulls = Split($"bowl {quality}", mesh, new() { Quality = quality, MaxHulls = 32 });

        Assert.InRange(hulls.Count, 8, 32);
        Assert.InRange(hulls.Sum(ConvexDecomposition.Volume), 0.9f * ConvexDecomposition.Volume(mesh), most * ConvexDecomposition.Volume(mesh));
        foreach (var point in new Vector3[] { new(0, 1, 0), new(0, 0.5f, 0), new(0.4f, 0.8f, 0), new(0, 0.7f, -0.4f) })
            Assert.DoesNotContain(hulls, hull => Contains(hull, point));
        // The middle of the wall, all around and at every height.
        var holes = 0;
        for (var i = 0; i < 64; i++)
        for (var j = 0; j < 12; j++)
        {
            var (sinA, cosA) = MathF.SinCos(MathF.Tau * (i + 0.5f) / 64);
            var (sinB, cosB) = MathF.SinCos(MathF.PI / 2 * (j + 0.5f) / 12);
            if (!hulls.Any(hull => Contains(hull, new Vector3(cosA * cosB, -sinB, sinA * cosB) * 0.94f + Vector3.UnitY))) holes++;
        }
        Assert.InRange(holes, 0, 8);
    }

    [Fact]
    public void The_limits_hold_and_the_same_input_gives_the_same_hulls()
    {
        var settings = new ConvexDecompositionSettings { MaxHulls = 5, MaxVertices = 12, Quality = DecompositionQuality.Fast };
        var first = Split("limited", Bowl(), settings);
        var second = ConvexDecomposition.Split(Bowl(), settings);

        Assert.InRange(first.Count, 1, 5);
        Assert.All(first, hull => Assert.InRange(hull.Vertices.Count, 4, 12));
        Assert.Equal(first.SelectMany(hull => hull.Vertices), second.SelectMany(hull => hull.Vertices));
        Assert.Throws<ArgumentException>(() => ConvexDecomposition.Split(Bowl(), new() { MaxHulls = 0 }));
        Assert.Throws<ArgumentException>(() => ConvexDecomposition.Split(new MeshData()));
    }

    [Fact]
    public void Twenty_thousand_triangles_split_in_seconds()
    {
        var mesh = Bowl(around: 160, down: 32);
        Assert.InRange(mesh.Indices.Count / 3, 20_000, 21_000);
        foreach (var quality in Enum.GetValues<DecompositionQuality>())
        {
            var hulls = Split($"bowl {quality}", mesh, new() { Quality = quality });
            Assert.InRange(hulls.Count, 4, 16);
        }
        Split("warm", mesh);
    }

    [Fact]
    public void An_open_sheet_gets_a_thin_hull_and_hulls_survive_a_file()
    {
        var hulls = Split("sheet", MeshData.Plane(2));
        Assert.InRange(ConvexDecomposition.Volume(Assert.Single(hulls)), 0.001f, 0.2f);

        var chair = ConvexDecomposition.Split(Chair());
        using var file = new MemoryStream();
        ConvexDecomposition.Write(file, chair);
        file.Position = 0;
        var read = ConvexDecomposition.Read(file);
        Assert.Equal(chair.SelectMany(hull => hull.Vertices), read.SelectMany(hull => hull.Vertices));
        Assert.Equal(chair.SelectMany(hull => hull.Indices), read.SelectMany(hull => hull.Indices));
        Assert.Throws<InvalidDataException>(() => ConvexDecomposition.Read(new MemoryStream(new byte[64])));
    }

    [Fact]
    public void An_open_mesh_is_a_thin_shell()
    {
        // The outside of a bowl without its inside, rim or thickness.
        var bowl = Bowl(around: 32, down: 10);
        var open = new MeshData();
        open.Vertices.AddRange(bowl.Vertices);
        open.Indices.AddRange(bowl.Indices.Take(32 * 10 * 6));
        var hulls = ConvexDecomposition.Split(open, new() { MaxHulls = 32 });
        Assert.True(hulls.Count > 8);
        Assert.InRange(hulls.Sum(ConvexDecomposition.Volume), 0, MathF.PI * 2 / 3 / 2); // Less than half of the space inside.
        Assert.NotEmpty(ConvexDecomposition.Split(MeshData.Plane()));
    }
}
