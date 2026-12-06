using System.Numerics;
using Vultured.Splines;

namespace Vultured.Tests;

public class SplineTests
{
    internal static Spline Circle(float radius, int points, SplineType type = SplineType.CatmullRom)
    {
        var positions = Enumerable.Range(0, points).Select(i =>
        {
            var a = MathF.Tau * i / points;
            return new Vector3(radius * MathF.Cos(a), 0, radius * MathF.Sin(a));
        });
        return Spline.FromPositions(type, true, positions);
    }

    internal static Spline Wiggle() => Spline.FromPositions(SplineType.CatmullRom, false,
    [
        new Vector3(0, 0, 0), new Vector3(6, 0, -3), new Vector3(10, 2, -10), new Vector3(4, 3, -16), new Vector3(-3, 1, -20), new Vector3(-8, 0, -30),
    ]);

    private static void AssertVector(Vector3 expected, Vector3 actual, float tolerance = 1e-4f) =>
        Assert.True(Vector3.Distance(expected, actual) <= tolerance, $"expected {expected}, got {actual}");

    [Theory]
    [InlineData(SplineType.Linear)]
    [InlineData(SplineType.CatmullRom)]
    [InlineData(SplineType.Bezier)]
    public void Collinear_evenly_spaced_points_give_a_straight_curve_of_the_right_length(SplineType type)
    {
        var spline = Spline.FromPositions(type, false, Enumerable.Range(0, 5).Select(i => new Vector3(i * 2.5f, 0, 0)));
        if (type == SplineType.Bezier) spline.AutoSmoothHandles();
        Assert.Equal(10f, spline.Length, 1e-3f);
        for (var d = 0f; d <= 10f; d += 0.5f) AssertVector(new Vector3(d, 0, 0), spline.GetPositionAtDistance(d), 2e-3f);
        AssertVector(Vector3.UnitX, spline.GetTangent(1.3f));
    }

    [Fact]
    public void Curve_passes_through_every_control_point()
    {
        var spline = Wiggle();
        for (var i = 0; i < spline.Points.Count; i++) AssertVector(spline.Points[i].Position, spline.GetPosition(i), 1e-4f);
        var closed = Circle(3, 7);
        for (var i = 0; i < closed.Points.Count; i++) AssertVector(closed.Points[i].Position, closed.GetPosition(i), 1e-4f);
    }

    [Fact]
    public void Closed_circle_has_the_circumference_of_the_circle()
    {
        var spline = Circle(5, 16);
        Assert.Equal(MathF.Tau * 5, spline.Length, MathF.Tau * 5 * 0.002f);
    }

    [Fact]
    public void Bezier_quarter_circle_with_the_classic_handles_is_a_quarter_circle()
    {
        const float k = 0.5522847f;
        var spline = new Spline(SplineType.Bezier);
        spline.AddPoint(new SplinePoint(new Vector3(1, 0, 0), HandleOut: new Vector3(0, 0, k)));
        spline.AddPoint(new SplinePoint(new Vector3(0, 0, 1), HandleIn: new Vector3(k, 0, 0)));
        Assert.Equal(MathF.PI / 2, spline.Length, 3e-4f);
        for (var u = 0f; u <= 1f; u += 0.1f) Assert.Equal(1f, spline.GetPosition(u).Length(), 3e-4f);
    }

    [Fact]
    public void Linear_spline_has_corners_and_exact_length()
    {
        var spline = Spline.FromPositions(SplineType.Linear, false, [Vector3.Zero, new Vector3(3, 0, 0), new Vector3(3, 4, 0)]);
        Assert.Equal(7f, spline.Length, 1e-4f);
        AssertVector(new Vector3(3, 1, 0), spline.GetPositionAtDistance(4));
        AssertVector(Vector3.UnitX, spline.GetTangentAtDistance(2.9f));
        AssertVector(Vector3.UnitY, spline.GetTangentAtDistance(3.1f));
        AssertVector(Vector3.Zero, spline.GetSecondDerivative(0.5f), 1e-4f);
    }

    [Fact]
    public void Derivatives_match_finite_differences()
    {
        foreach (var spline in new[] { Wiggle(), Circle(4, 9), SmoothBezier() })
        {
            const float h = 1e-3f;
            for (var u = 0.1f; u < spline.SegmentCount - 0.1f; u += 0.173f)
            {
                var numeric = (spline.GetPosition(u + h) - spline.GetPosition(u - h)) / (2 * h);
                AssertVector(numeric, spline.GetDerivative(u), 2e-2f);
                var numeric2 = (spline.GetDerivative(u + h) - spline.GetDerivative(u - h)) / (2 * h);
                AssertVector(numeric2, spline.GetSecondDerivative(u), 0.15f);
                Assert.Equal(1f, spline.GetTangent(u).Length(), 1e-5f);
            }
        }
    }

    private static Spline SmoothBezier()
    {
        var spline = Spline.FromPositions(SplineType.Bezier, false, [Vector3.Zero, new Vector3(5, 2, -3), new Vector3(9, 0, -9), new Vector3(2, 4, -12)]);
        spline.AutoSmoothHandles();
        return spline;
    }

    [Fact]
    public void Tangent_is_continuous_across_control_points_of_smooth_splines()
    {
        foreach (var spline in new[] { Wiggle(), SmoothBezier() })
            for (var i = 1; i < spline.SegmentCount; i++)
            {
                var before = spline.GetTangent(i - 1e-4f);
                var after = spline.GetTangent(i + 1e-4f);
                Assert.True(Vector3.Dot(before, after) > 0.9999f);
            }
    }

    [Fact]
    public void Equal_distance_steps_are_equal_steps_in_space()
    {
        var spline = Wiggle();
        var length = spline.Length;
        const float step = 0.1f;
        var previous = spline.GetPositionAtDistance(0);
        var count = (int)(length / step);
        for (var i = 1; i <= count; i++)
        {
            var current = spline.GetPositionAtDistance(i * step);
            // The chord is slightly shorter than the arc on a bend; at this radius the gap is far under 0.5%.
            Assert.Equal(step, Vector3.Distance(previous, current), step * 0.005f);
            previous = current;
        }
    }

    [Fact]
    public void Distance_and_parameter_are_inverses()
    {
        var spline = Wiggle();
        for (var d = 0f; d <= spline.Length; d += 0.77f)
            Assert.Equal(d, spline.ParameterToDistance(spline.DistanceToParameter(d)), 2e-3f);
        Assert.Equal(spline.Length, spline.ParameterToDistance(spline.MaxParameter), 1e-3f);
        Assert.Equal(0f, spline.DistanceToParameter(-5));
        Assert.Equal(spline.MaxParameter, spline.DistanceToParameter(spline.Length + 5), 1e-5f);
    }

    [Fact]
    public void Closed_spline_wraps_in_parameter_and_distance()
    {
        var spline = Circle(2, 8);
        AssertVector(spline.GetPosition(0.3f), spline.GetPosition(0.3f + spline.SegmentCount), 1e-4f);
        AssertVector(spline.GetPositionAtDistance(1f), spline.GetPositionAtDistance(1f + spline.Length), 1e-3f);
        AssertVector(spline.GetPositionAtDistance(spline.Length - 0.5f), spline.GetPositionAtDistance(-0.5f), 1e-3f);
    }

    [Fact]
    public void Frames_on_a_planar_curve_do_not_twist()
    {
        foreach (var spline in new[] { Circle(6, 12), PlanarS() })
            for (var d = 0f; d <= spline.Length; d += spline.Length / 200)
            {
                var frame = spline.GetFrameAtDistance(d);
                Assert.True(frame.Up.Y > 0.9999f, $"up drifted to {frame.Up} at {d}");
            }
    }

    private static Spline PlanarS() => Spline.FromPositions(SplineType.CatmullRom, false,
        [new Vector3(0, 0, 0), new Vector3(5, 0, -4), new Vector3(0, 0, -8), new Vector3(-5, 0, -12), new Vector3(0, 0, -16)]);

    [Fact]
    public void Frames_are_orthonormal_and_right_handed_on_a_3d_curve()
    {
        var spline = Wiggle();
        for (var d = 0f; d <= spline.Length; d += 0.4f)
        {
            var frame = spline.GetFrameAtDistance(d);
            Assert.Equal(1f, frame.Tangent.Length(), 1e-4f);
            Assert.Equal(1f, frame.Up.Length(), 1e-4f);
            Assert.Equal(0f, Vector3.Dot(frame.Tangent, frame.Up), 1e-4f);
            AssertVector(Vector3.Cross(frame.Tangent, frame.Up), frame.Right, 1e-4f);
        }
    }

    [Fact]
    public void Frames_on_a_3d_curve_turn_about_the_tangent_as_little_as_possible()
    {
        // For a rotation-minimising frame the up vector moves only along the tangent: no part of its change points to the right.
        var spline = Wiggle();
        const float step = 0.02f;
        for (var d = 0.5f; d + step < spline.Length - 0.5f; d += 0.3f)
        {
            var a = spline.GetFrameAtDistance(d);
            var b = spline.GetFrameAtDistance(d + step);
            var twist = Vector3.Dot(b.Up - a.Up, a.Right) / step;
            Assert.True(MathF.Abs(twist) < 0.02f, $"twist rate {twist} at {d}");
        }
    }

    [Fact]
    public void Closed_3d_loop_has_a_seamless_frame()
    {
        var points = Enumerable.Range(0, 12).Select(i =>
        {
            var a = MathF.Tau * i / 12;
            return new Vector3(6 * MathF.Cos(a), 2 * MathF.Sin(2 * a), 6 * MathF.Sin(a));
        });
        var spline = Spline.FromPositions(SplineType.CatmullRom, true, points);
        var start = spline.GetFrame(0);
        var end = spline.GetFrame(spline.MaxParameter - 1e-4f);
        Assert.True(Vector3.Dot(start.Up, end.Up) > 0.999f, $"frames disagree at the seam: {start.Up} vs {end.Up}");
        Assert.True(Vector3.Dot(start.Tangent, end.Tangent) > 0.999f);
    }

    [Fact]
    public void Roll_turns_the_frame_about_the_tangent()
    {
        var spline = new Spline(SplineType.Linear);
        spline.AddPoint(new SplinePoint(Vector3.Zero));
        spline.AddPoint(new SplinePoint(new Vector3(0, 0, -10), Roll: MathF.PI / 2));
        AssertVector(Vector3.UnitY, spline.GetFrame(0).Up);
        // Turning the up vector a quarter about -Z, the direction of travel, leaves it along +X.
        AssertVector(Vector3.UnitX, spline.GetFrame(1).Up, 1e-4f);
        var half = spline.GetFrame(0.5f).Up;
        Assert.Equal(MathF.PI / 4, MathF.Acos(Vector3.Dot(half, Vector3.UnitY)), 1e-4f);
    }

    [Fact]
    public void Scale_and_roll_interpolate_between_points()
    {
        var spline = new Spline(SplineType.CatmullRom);
        spline.AddPoint(new SplinePoint(Vector3.Zero, 0, 1));
        spline.AddPoint(new SplinePoint(new Vector3(0, 0, -5), 1, 3));
        Assert.Equal(2f, spline.GetScale(0.5f), 1e-6f);
        Assert.Equal(0.5f, spline.GetRoll(0.5f), 1e-6f);
        Assert.Equal(2f, spline.GetFrame(0.5f).Scale, 1e-6f);
    }

    [Fact]
    public void Frame_rotation_turns_local_minus_z_onto_the_tangent()
    {
        var frame = Wiggle().GetFrameAtDistance(7);
        AssertVector(frame.Tangent, Vector3.Transform(-Vector3.UnitZ, frame.Rotation), 1e-4f);
        AssertVector(frame.Up, Vector3.Transform(Vector3.UnitY, frame.Rotation), 1e-4f);
        AssertVector(frame.Right, Vector3.Transform(Vector3.UnitX, frame.Rotation), 1e-4f);
    }

    [Fact]
    public void Project_finds_the_closest_point()
    {
        var line = Spline.FromPositions(SplineType.CatmullRom, false, [Vector3.Zero, new Vector3(5, 0, 0), new Vector3(10, 0, 0)]);
        var hit = line.Project(new Vector3(3, 4, 1));
        AssertVector(new Vector3(3, 0, 0), hit.Point, 1e-3f);
        Assert.Equal(3f, hit.DistanceAlong, 1e-3f);
        Assert.Equal(MathF.Sqrt(17), hit.Distance, 1e-3f);

        var beyond = line.Project(new Vector3(20, 0, 0));
        AssertVector(new Vector3(10, 0, 0), beyond.Point, 1e-3f);
        Assert.Equal(line.MaxParameter, beyond.Parameter, 1e-3f);

        var circle = Circle(5, 16);
        var onRing = circle.Project(new Vector3(8, 3, 0));
        Assert.Equal(new Vector3(5, 0, 0).X, onRing.Point.X, 0.05f);
        Assert.Equal(MathF.Sqrt(9 + 9), onRing.Distance, 0.05f);
    }

    [Fact]
    public void Project_agrees_with_a_brute_force_search()
    {
        var spline = Wiggle();
        var random = new Random(3);
        for (var i = 0; i < 20; i++)
        {
            var point = new Vector3(random.NextSingle() * 20 - 10, random.NextSingle() * 6 - 3, -random.NextSingle() * 30);
            var hit = spline.Project(point);
            var best = float.MaxValue;
            for (var u = 0f; u <= spline.MaxParameter; u += 0.0005f) best = MathF.Min(best, Vector3.Distance(point, spline.GetPosition(u)));
            Assert.Equal(best, hit.Distance, 2e-3f);
        }
    }

    [Fact]
    public void Editing_points_updates_every_cached_result()
    {
        var spline = Spline.FromPositions(SplineType.Linear, false, [Vector3.Zero, new Vector3(10, 0, 0)]);
        var version = spline.Version;
        Assert.Equal(10f, spline.Length, 1e-4f);

        spline.AddPoint(new Vector3(10, 5, 0));
        Assert.Equal(15f, spline.Length, 1e-4f);
        Assert.Equal(2, spline.SegmentCount);

        spline.MovePoint(2, new Vector3(10, 10, 0));
        Assert.Equal(20f, spline.Length, 1e-4f);
        AssertVector(new Vector3(10, 5, 0), spline.GetPositionAtDistance(15));

        spline.InsertPoint(1, new SplinePoint(new Vector3(5, 0, 0)));
        Assert.Equal(20f, spline.Length, 1e-4f);
        Assert.Equal(3, spline.SegmentCount);

        spline.RemovePoint(2);
        Assert.Equal(2, spline.SegmentCount);
        Assert.Equal(5f + MathF.Sqrt(25 + 100), spline.Length, 1e-4f);

        spline.Closed = true;
        Assert.Equal(3, spline.SegmentCount);
        spline.Type = SplineType.CatmullRom;
        Assert.NotEqual(5f + MathF.Sqrt(125) + 10f, spline.Length);
        Assert.True(spline.Version > version);
    }

    [Fact]
    public void Degenerate_splines_do_not_throw()
    {
        var empty = new Spline();
        Assert.Equal(0f, empty.Length);
        Assert.Equal(Vector3.Zero, empty.GetPosition(1));
        Assert.Equal(-Vector3.UnitZ, empty.GetFrame(0).Tangent);
        var one = Spline.FromPositions(SplineType.CatmullRom, false, [new Vector3(1, 2, 3)]);
        Assert.Equal(new Vector3(1, 2, 3), one.GetPositionAtDistance(5));
        Assert.Throws<InvalidOperationException>(() => one.Project(Vector3.Zero));

        var duplicated = Spline.FromPositions(SplineType.CatmullRom, false, [Vector3.Zero, Vector3.Zero, new Vector3(0, 0, -4)]);
        Assert.True(float.IsFinite(duplicated.Length));
        Assert.True(float.IsFinite(duplicated.GetFrameAtDistance(1).Up.X));
    }

    [Fact]
    public void Vertical_start_gets_a_valid_frame()
    {
        var spline = Spline.FromPositions(SplineType.CatmullRom, false, [Vector3.Zero, new Vector3(0, 5, 0), new Vector3(0, 10, 0)]);
        var frame = spline.GetFrame(0.5f);
        Assert.Equal(1f, frame.Up.Length(), 1e-4f);
        Assert.Equal(0f, Vector3.Dot(frame.Up, frame.Tangent), 1e-4f);
    }
}

public class SplineFollowerTests
{
    private static Spline Line(float length) => Spline.FromPositions(SplineType.Linear, false, [Vector3.Zero, new Vector3(0, 0, -length)]);

    [Fact]
    public void Follower_moves_a_node_at_constant_speed()
    {
        var node = new Node("n");
        var follower = new SplineFollower(Line(10)) { Target = node, Speed = 2, Mode = FollowMode.Once };
        for (var i = 0; i < 120; i++) follower.Update(1 / 60f);
        Assert.Equal(4f, follower.Distance, 1e-3f);
        Assert.Equal(-4f, node.Transform.Position.Z, 1e-3f);
        Assert.False(follower.Finished);
    }

    [Fact]
    public void Once_stops_at_the_end_and_reports_it()
    {
        var follower = new SplineFollower(Line(10)) { Speed = 4, Mode = FollowMode.Once };
        follower.Update(2f);
        Assert.False(follower.Finished);
        follower.Update(1f);
        Assert.True(follower.Finished);
        Assert.Equal(10f, follower.Distance);
        follower.Update(5f);
        Assert.Equal(10f, follower.Distance);
        follower.Restart();
        Assert.False(follower.Finished);
        Assert.Equal(0f, follower.Distance);
    }

    [Fact]
    public void Loop_wraps_around()
    {
        var follower = new SplineFollower(Line(10)) { Speed = 3, Mode = FollowMode.Loop };
        follower.Update(4f);
        Assert.Equal(2f, follower.Distance, 1e-4f);
        var backwards = new SplineFollower(Line(10)) { Speed = -3, Mode = FollowMode.Loop, Distance = 1 };
        backwards.Update(1f);
        Assert.Equal(8f, backwards.Distance, 1e-4f);
    }

    [Fact]
    public void Ping_pong_turns_around_at_both_ends()
    {
        var follower = new SplineFollower(Line(10)) { Speed = 4, Mode = FollowMode.PingPong };
        follower.Update(3f); // 12 m of travel: 10 out, 2 back.
        Assert.Equal(8f, follower.Distance, 1e-4f);
        Assert.Equal(-1, follower.Direction);
        follower.Update(2.5f); // 10 m more: 8 back to the start, 2 out again.
        Assert.Equal(2f, follower.Distance, 1e-4f);
        Assert.Equal(1, follower.Direction);
    }

    [Fact]
    public void Follower_orients_to_the_tangent_and_applies_the_offset()
    {
        var spline = Spline.FromPositions(SplineType.Linear, false, [Vector3.Zero, new Vector3(10, 0, 0)]);
        var node = new Node("n");
        var follower = new SplineFollower(spline) { Target = node, Speed = 1, Offset = new Vector3(1, 2, 0) };
        follower.Update(3f);
        // Travelling along +X, up stays +Y and the right of the path is +Z.
        Assert.True(Vector3.Distance(new Vector3(3, 2, 1), node.Transform.Position) < 1e-3f);
        var facing = Vector3.Transform(-Vector3.UnitZ, node.Transform.Rotation);
        Assert.True(Vector3.Distance(Vector3.UnitX, facing) < 1e-4f);

        follower.OrientToTangent = false;
        node.Transform.Rotation = Quaternion.Identity;
        follower.Update(1f);
        Assert.Equal(Quaternion.Identity, node.Transform.Rotation);
    }

    [Fact]
    public void Follower_drives_a_camera_along_the_path()
    {
        var spline = Spline.FromPositions(SplineType.Linear, false, [Vector3.Zero, new Vector3(10, 0, 0)]);
        var follower = new SplineFollower(spline) { Speed = 1, Offset = new Vector3(0, 1.5f, 0) };
        follower.Update(2f);
        var camera = new Camera();
        follower.ApplyTo(camera);
        Assert.True(Vector3.Distance(new Vector3(2, 1.5f, 0), camera.Position) < 1e-3f);
        Assert.True(Vector3.Distance(Vector3.UnitX, camera.Forward) < 1e-4f);
    }

    [Fact]
    public void Normalized_distance_follows_length_and_edits_to_the_spline()
    {
        var spline = Line(10);
        var follower = new SplineFollower(spline) { NormalizedDistance = 0.5f };
        Assert.Equal(5f, follower.Distance, 1e-4f);
        spline.AddPoint(new Vector3(0, 0, -20));
        Assert.Equal(0.25f, follower.NormalizedDistance, 1e-4f);
    }
}
