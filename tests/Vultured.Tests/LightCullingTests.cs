using System.Numerics;

namespace Vultured.Tests;

public class LightCullingTests
{
    private const float Near = 0.1f;
    private const float Far = 100f;
    private const float Aspect = 16f / 9f;
    private static readonly float TanHalfFov = MathF.Tan(MathF.PI / 6);
    private static readonly ClusterView View = new(TanHalfFov, Aspect, Near, Far);

    private static ViewSphere SphereAt(float x, float y, float depth, float radius) => new(new Vector3(x, y, -depth), radius);

    /// <summary>The cluster the shader picks for a view-space point: tile from the projected position, slice from depth.</summary>
    private static int ClusterOf(Vector3 p)
    {
        var depth = -p.Z;
        var ndcX = p.X / (depth * TanHalfFov * Aspect);
        var ndcDown = -p.Y / (depth * TanHalfFov); // Framebuffer rows count down from the top.
        var x = Math.Clamp((int)((ndcX * 0.5f + 0.5f) * LightClusters.TilesX), 0, LightClusters.TilesX - 1);
        var y = Math.Clamp((int)((ndcDown * 0.5f + 0.5f) * LightClusters.TilesY), 0, LightClusters.TilesY - 1);
        return LightClusters.Index(x, y, LightClusters.SliceOf(depth, Near, Far));
    }

    private static List<int>[] Assign(ReadOnlySpan<ViewSphere> lights, int indexCapacity = 1 << 16)
    {
        var assigner = new ClusterAssigner();
        var ranges = new ClusterRange[LightClusters.Count];
        var indices = new uint[indexCapacity];
        assigner.Assign(View, lights, ranges, indices);
        return ranges.Select(r => indices.Skip((int)r.Offset).Take((int)r.Count).Select(i => (int)i).ToList()).ToArray();
    }

    [Fact]
    public void Slices_are_exponential_and_span_near_to_far()
    {
        Assert.Equal(Near, LightClusters.SliceStart(0, Near, Far), 5);
        Assert.Equal(Far, LightClusters.SliceStart(LightClusters.Slices, Near, Far), 2);
        var ratio = LightClusters.SliceStart(1, Near, Far) / LightClusters.SliceStart(0, Near, Far);
        Assert.Equal(ratio, LightClusters.SliceStart(11, Near, Far) / LightClusters.SliceStart(10, Near, Far), 3);

        for (var slice = 0; slice < LightClusters.Slices; slice++)
        {
            var middle = MathF.Sqrt(LightClusters.SliceStart(slice, Near, Far) * LightClusters.SliceStart(slice + 1, Near, Far));
            Assert.Equal(slice, LightClusters.SliceOf(middle, Near, Far));
        }
        Assert.Equal(0, LightClusters.SliceOf(0.001f, Near, Far));
        Assert.Equal(LightClusters.Slices - 1, LightClusters.SliceOf(1e6f, Near, Far));
    }

    [Fact]
    public void Cluster_bounds_tile_the_frustum_without_gaps()
    {
        var (min0, max0) = LightClusters.Bounds(0, 0, 3, View);
        var (min1, _) = LightClusters.Bounds(1, 0, 3, View);
        var (minBelow, _) = LightClusters.Bounds(0, 1, 3, View);
        var (_, maxNextSlice) = LightClusters.Bounds(0, 0, 4, View);

        Assert.True(min1.X < max0.X); // Neighbouring tiles overlap or touch because the sides fan out with depth.
        Assert.True(max0.Y > minBelow.Y); // Row 0 is above row 1.
        Assert.True(minBelow.Y < min0.Y);
        Assert.True(maxNextSlice.Z < min0.Z + 1e-3f || maxNextSlice.Z < max0.Z); // The next slice lies further down -Z.
        Assert.True(max0.Z < 0 && min0.Z < max0.Z);
    }

    [Fact]
    public void Every_point_in_view_lies_inside_the_bounds_of_its_cluster()
    {
        var random = new Random(7);
        var bounds = new Dictionary<int, (Vector3 Min, Vector3 Max)>();
        for (var n = 0; n < 5000; n++)
        {
            var depth = Near * MathF.Pow(Far / Near, random.NextSingle() * 0.999f);
            var p = new Vector3(
                (random.NextSingle() * 2 - 1) * depth * TanHalfFov * Aspect * 0.999f,
                (random.NextSingle() * 2 - 1) * depth * TanHalfFov * 0.999f,
                -depth);
            var cluster = ClusterOf(p);
            var z = cluster / (LightClusters.TilesX * LightClusters.TilesY);
            var y = cluster / LightClusters.TilesX % LightClusters.TilesY;
            var x = cluster % LightClusters.TilesX;
            if (!bounds.TryGetValue(cluster, out var box)) bounds[cluster] = box = LightClusters.Bounds(x, y, z, View);

            const float eps = 1e-3f;
            Assert.True(p.X >= box.Min.X - eps && p.X <= box.Max.X + eps, $"x {p} cluster {cluster}");
            Assert.True(p.Y >= box.Min.Y - eps && p.Y <= box.Max.Y + eps, $"y {p} cluster {cluster}");
            Assert.True(p.Z >= box.Min.Z - eps && p.Z <= box.Max.Z + eps, $"z {p} cluster {cluster}");
        }
    }

    [Fact]
    public void Every_fragment_inside_a_lights_sphere_finds_the_light_in_its_cluster()
    {
        var random = new Random(11);
        var lights = new ViewSphere[200];
        for (var i = 0; i < lights.Length; i++)
        {
            var depth = Near + random.NextSingle() * 60f;
            lights[i] = SphereAt(
                (random.NextSingle() * 2 - 1) * depth, (random.NextSingle() * 2 - 1) * depth * 0.6f, depth,
                0.2f + random.NextSingle() * 6f);
        }

        var assigned = Assign(lights);

        var checkedPoints = 0;
        for (var i = 0; i < lights.Length; i++)
        {
            for (var n = 0; n < 200; n++)
            {
                var offset = new Vector3(random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1);
                if (offset.LengthSquared() > 1) continue;
                var p = lights[i].Center + offset * lights[i].Radius;
                var depth = -p.Z;
                if (depth < Near || depth > Far) continue;
                if (MathF.Abs(p.X) > depth * TanHalfFov * Aspect || MathF.Abs(p.Y) > depth * TanHalfFov) continue; // Off screen.

                Assert.Contains(i, assigned[ClusterOf(p)]);
                checkedPoints++;
            }
        }
        Assert.True(checkedPoints > 1000);
    }

    [Fact]
    public void Light_never_lands_in_a_cluster_whose_box_it_misses()
    {
        var lights = new[] { SphereAt(3f, 1f, 12f, 2f), SphereAt(-6f, -2f, 30f, 4f) };

        var assigned = Assign(lights);

        for (var c = 0; c < LightClusters.Count; c++)
        {
            var (min, max) = LightClusters.Bounds(
                c % LightClusters.TilesX, c / LightClusters.TilesX % LightClusters.TilesY,
                c / (LightClusters.TilesX * LightClusters.TilesY), View);
            foreach (var light in assigned[c]) Assert.True(LightClusters.Intersects(min, max, lights[light]));
        }
        Assert.Contains(assigned, list => list.Contains(0));
        Assert.Contains(assigned, list => list.Contains(1));
    }

    [Fact]
    public void Light_in_front_of_the_camera_lands_in_its_own_cluster_only_nearby()
    {
        var lights = new[] { SphereAt(0f, 0f, 20f, 0.5f) };

        var assigned = Assign(lights);

        Assert.Contains(0, assigned[ClusterOf(new Vector3(0, 0, -20))]);
        var hit = assigned.Count(list => list.Count > 0);
        Assert.InRange(hit, 1, 12);
        Assert.Empty(assigned[LightClusters.Index(0, 0, 0)]);
    }

    [Fact]
    public void Light_behind_or_beyond_the_view_reaches_nothing()
    {
        var assigned = Assign([SphereAt(0, 0, -30f, 5f), SphereAt(0, 0, Far + 50f, 5f)]);

        Assert.All(assigned, list => Assert.Empty(list));
    }

    [Fact]
    public void Light_around_the_camera_reaches_every_tile_of_the_near_slice()
    {
        var assigned = Assign([new ViewSphere(Vector3.Zero, 3f)]);

        for (var y = 0; y < LightClusters.TilesY; y++)
        for (var x = 0; x < LightClusters.TilesX; x++)
            Assert.Contains(0, assigned[LightClusters.Index(x, y, 0)]);
    }

    [Fact]
    public void Running_out_of_index_space_drops_whole_references_and_keeps_ranges_consistent()
    {
        var lights = Enumerable.Range(0, 20).Select(_ => new ViewSphere(new Vector3(0, 0, -5), 4f)).ToArray();
        var assigner = new ClusterAssigner();
        var ranges = new ClusterRange[LightClusters.Count];
        var indices = new uint[50];

        var used = assigner.Assign(View, lights, ranges, indices);

        Assert.Equal(50, used);
        Assert.True(assigner.Dropped > 0);
        var end = 0u;
        foreach (var range in ranges)
        {
            Assert.Equal(end, range.Offset);
            end += range.Count;
        }
        Assert.Equal(50u, end);
    }

    [Fact]
    public void Spot_attenuation_is_one_inside_the_core_zero_outside_and_smooth_between()
    {
        const float inner = 0.3f, outer = 0.7f;
        var (scale, offset) = SpotCone.ScaleOffset(inner, outer);

        Assert.Equal(1f, SpotCone.Attenuation(MathF.Cos(inner), scale, offset), 4);
        Assert.Equal(1f, SpotCone.Attenuation(1f, scale, offset), 4);
        Assert.Equal(0f, SpotCone.Attenuation(MathF.Cos(outer), scale, offset), 4);
        Assert.Equal(0f, SpotCone.Attenuation(-1f, scale, offset), 4);

        var previous = 1f;
        for (var angle = inner; angle <= outer; angle += 0.02f)
        {
            var value = SpotCone.Attenuation(MathF.Cos(angle), scale, offset);
            Assert.InRange(value, 0f, previous + 1e-6f);
            previous = value;
        }
    }

    [Fact]
    public void Degenerate_cone_angles_are_clamped_to_a_valid_cone()
    {
        var (inner, outer) = SpotCone.ClampAngles(2f, 5f);
        Assert.True(outer < MathF.PI / 2 && inner <= outer);

        var (scale, offset) = SpotCone.ScaleOffset(0.5f, 0.5f); // A hard-edged cone must not divide by zero.
        Assert.True(float.IsFinite(scale) && float.IsFinite(offset));
    }

    [Theory]
    [InlineData(0.15f)]
    [InlineData(0.6f)]
    [InlineData(MathF.PI / 4)]
    [InlineData(1.3f)]
    public void Bounding_sphere_contains_every_point_the_cone_reaches(float outerAngle)
    {
        var position = new Vector3(1, 2, 3);
        var direction = Vector3.Normalize(new Vector3(0.3f, -1f, 0.2f));
        const float range = 7f;
        var sphere = SpotCone.BoundingSphere(position, direction, range, outerAngle);
        var random = new Random(3);
        var side = Vector3.Normalize(Vector3.Cross(direction, Vector3.UnitX));
        var up = Vector3.Cross(direction, side);

        for (var n = 0; n < 2000; n++)
        {
            var angle = random.NextSingle() * outerAngle;
            var around = random.NextSingle() * MathF.Tau;
            var ray = direction * MathF.Cos(angle) + (side * MathF.Cos(around) + up * MathF.Sin(around)) * MathF.Sin(angle);
            foreach (var distance in (ReadOnlySpan<float>)[range, range * random.NextSingle()])
            {
                var p = position + ray * distance;
                Assert.True(Vector3.Distance(p, sphere.Center) <= sphere.Radius + 1e-3f, $"angle {angle} distance {distance}");
            }
        }
        Assert.True(sphere.Radius <= range); // Never worse than the plain range sphere.
    }
}
