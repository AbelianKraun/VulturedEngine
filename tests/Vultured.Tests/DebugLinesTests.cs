using System.Numerics;

namespace Vultured.Tests;

public class DebugLinesTests
{
    private static int Drain(DebugLines lines, int capacity = 4096) => lines.Collect(new DebugVertex[capacity]) / 2;

    [Fact]
    public void A_zero_lifetime_line_is_drawn_once()
    {
        var lines = new DebugLines(() => 0);
        lines.Line(Vector3.Zero, Vector3.UnitX, DebugColors.Red);

        Assert.Equal(1, Drain(lines));
        Assert.Equal(0, Drain(lines));
    }

    [Fact]
    public void A_timed_line_is_drawn_until_its_time_is_up_and_at_least_once()
    {
        var now = 0.0;
        var lines = new DebugLines(() => now);
        lines.Line(Vector3.Zero, Vector3.UnitX, DebugColors.Red, lifetime: 1f);
        lines.Line(Vector3.Zero, Vector3.UnitY, DebugColors.Red, lifetime: 0.001f);

        now = 0.5;
        Assert.Equal(2, Drain(lines));
        now = 0.9;
        Assert.Equal(1, Drain(lines)); // The short one was drawn once and dropped.
        now = 1.5;
        Assert.Equal(1, Drain(lines)); // Past its time, but it was queued during the frame before, so it is drawn a last time.
        Assert.Equal(0, Drain(lines));
    }

    [Fact]
    public void Shapes_produce_the_expected_number_of_lines()
    {
        var lines = new DebugLines(() => 0);
        lines.Box(Vector3.Zero, Vector3.One, Quaternion.Identity, DebugColors.White);
        Assert.Equal(12, lines.Count);
        lines.Clear();

        lines.Sphere(Vector3.Zero, 1, DebugColors.White);
        Assert.Equal(3 * DebugLines.CircleSegments, lines.Count);
        lines.Clear();

        lines.Axes(Vector3.Zero, Quaternion.Identity, 1);
        Assert.Equal(3, lines.Count);
        lines.Clear();

        lines.Point(Vector3.Zero, 1, DebugColors.White);
        Assert.Equal(3, lines.Count);
        lines.Clear();

        lines.Frustum(new Camera().ViewProjection(1.5f), DebugColors.Cyan);
        Assert.Equal(12, lines.Count);
    }

    [Fact]
    public void Box_edges_have_the_length_of_the_box_sides()
    {
        var lines = new DebugLines(() => 0);
        lines.Box(new Vector3(1, 2, 3), new Vector3(2, 4, 6), Quaternion.Identity, DebugColors.White);
        var vertices = new DebugVertex[64];
        var count = lines.Collect(vertices);

        Assert.Equal(24, count);
        var lengths = Enumerable.Range(0, 12).Select(i => Vector3.Distance(vertices[2 * i].Position, vertices[2 * i + 1].Position)).Order().ToArray();
        Assert.Equal([2f, 2, 2, 2, 4, 4, 4, 4, 6, 6, 6, 6], lengths, new Tolerance());
        Assert.All(vertices.Take(count), v => Assert.InRange(v.Position.X, 0f, 2f));
    }

    [Fact]
    public void Frustum_corners_lie_at_the_near_and_far_distances()
    {
        var camera = new Camera { Position = Vector3.Zero, Near = 1, Far = 10 };
        var lines = new DebugLines(() => 0);
        lines.Frustum(camera.ViewProjection(1.5f), DebugColors.Cyan);
        var vertices = new DebugVertex[64];
        var count = lines.Collect(vertices);

        var depths = vertices.Take(count).Select(v => -v.Position.Z).Distinct(new Tolerance()).Order().ToArray();
        Assert.Equal(2, depths.Length);
        Assert.Equal(1f, depths[0], 1e-3f);
        Assert.Equal(10f, depths[1], 1e-2f);
    }

    [Fact]
    public void Capsule_outline_stays_within_the_capsule()
    {
        var lines = new DebugLines(() => 0);
        lines.Capsule(new Vector3(0, -1, 0), new Vector3(0, 1, 0), 0.5f, DebugColors.White);
        var vertices = new DebugVertex[4096];
        var count = lines.Collect(vertices);

        Assert.True(count > 0);
        foreach (var vertex in vertices.Take(count))
        {
            var p = vertex.Position;
            var onAxis = new Vector3(0, Math.Clamp(p.Y, -1f, 1f), 0);
            Assert.True(Vector3.Distance(p, onAxis) <= 0.5f + 1e-4f);
        }
        Assert.Contains(vertices.Take(count), v => MathF.Abs(v.Position.Y - 1.5f) < 1e-3f); // The cap tip.
    }

    [Fact]
    public void Output_beyond_the_buffer_is_dropped_not_written()
    {
        var lines = new DebugLines(() => 0);
        for (var i = 0; i < 10; i++) lines.Line(Vector3.Zero, Vector3.One * i, DebugColors.White);
        Assert.Equal(4, Drain(lines, capacity: 9)); // Room for four whole lines.
    }

    [Fact]
    public void Colour_is_packed_as_rgba8()
    {
        var lines = new DebugLines(() => 0);
        lines.Line(Vector3.Zero, Vector3.One, new Vector4(1, 0, 0.5f, 1));
        var vertices = new DebugVertex[2];
        lines.Collect(vertices);
        Assert.Equal(0xFF80_00FFu, vertices[0].Color);
    }

    private sealed class Tolerance : IEqualityComparer<float>
    {
        public bool Equals(float a, float b) => MathF.Abs(a - b) < 1e-3f;
        public int GetHashCode(float v) => 0;
    }
}
