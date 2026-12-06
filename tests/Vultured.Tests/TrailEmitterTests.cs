using System.Numerics;
using Vultured.Animation;
using Vultured.Splines;

namespace Vultured.Tests;

public class TrailEmitterTests
{
    private const float Frame = 1f / 60f;

    /// <summary>Moves a point along +X at <paramref name="speed"/> m/s for <paramref name="seconds"/>.</summary>
    private static Vector3 Run(TrailEmitter trail, float speed, float seconds, float startX = 0)
    {
        var position = new Vector3(startX, 0, 0);
        for (var t = 0f; t < seconds - 1e-4f; t += Frame)
        {
            position.X += speed * Frame;
            trail.Update(Frame, position);
        }
        return position;
    }

    [Fact]
    public void Samples_are_spaced_by_the_minimum_distance_and_expire_with_age()
    {
        var trail = new TrailEmitter { MinDistance = 0.2f, MaxAge = 0.5f };
        Run(trail, speed: 6, seconds: 2);
        // 6 m/s with a 0.2 m gap is one sample per 1/30 s, and half a second holds about 15 of them.
        Assert.InRange(trail.SampleCount, 14, 17);

        trail.Update(1f, new Vector3(100, 0, 0)); // Everything has aged out; only the new point remains.
        Assert.Equal(1, trail.SampleCount);
    }

    [Fact]
    public void A_stationary_point_leaves_no_ribbon()
    {
        var trail = new TrailEmitter();
        for (var i = 0; i < 100; i++) trail.Update(Frame, new Vector3(1, 2, 3));
        Assert.Equal(1, trail.SampleCount);
        Assert.Equal(0, trail.Build(new Vector3(0, 5, 0)));
        Assert.Empty(trail.Indices);
    }

    [Fact]
    public void Max_points_and_max_length_limit_the_trail()
    {
        var capped = new TrailEmitter { MinDistance = 0.1f, MaxAge = 100, MaxPoints = 10 };
        Run(capped, 5, 3);
        Assert.Equal(10, capped.SampleCount);

        var short_ = new TrailEmitter { MinDistance = 0.1f, MaxAge = 100, MaxLength = 2f };
        Run(short_, 5, 3);
        short_.Build(new Vector3(0, 5, 0));
        var length = 0f;
        for (var i = 2; i < short_.Vertices.Count; i += 2) length += Vector3.Distance(short_.Vertices[i].Position + short_.Vertices[i + 1].Position, short_.Vertices[i - 2].Position + short_.Vertices[i - 1].Position) / 2;
        Assert.InRange(length, 1.9f, 2.3f);
    }

    [Fact]
    public void Build_makes_two_vertices_per_sample_and_valid_indices()
    {
        var trail = new TrailEmitter { MinDistance = 0.1f, MaxAge = 1 };
        Run(trail, 3, 1);
        var vertices = trail.Build(new Vector3(0, 5, 0));
        Assert.Equal(vertices, trail.Vertices.Count);
        Assert.Equal(0, vertices % 2);
        Assert.Equal(6 * (vertices / 2 - 1), trail.Indices.Count);
        Assert.All(trail.Indices, i => Assert.True(i < vertices));

        // Building again replaces the data instead of adding to it.
        Assert.Equal(vertices, trail.Build(new Vector3(0, 5, 0)));
        Assert.Equal(vertices, trail.Vertices.Count);
    }

    [Fact]
    public void Live_end_follows_the_point_between_samples()
    {
        var trail = new TrailEmitter { MinDistance = 5f, MaxAge = 10 };
        trail.Update(Frame, Vector3.Zero);
        trail.Update(Frame, new Vector3(1, 0, 0));
        Assert.Equal(1, trail.SampleCount);
        trail.Build(new Vector3(0, 5, 0));
        Assert.Equal(4, trail.Vertices.Count);
        var newest = (trail.Vertices[2].Position + trail.Vertices[3].Position) / 2;
        Assert.True(Vector3.Distance(newest, new Vector3(1, 0, 0)) < 1e-4f);
    }

    [Fact]
    public void Fixed_up_ribbon_lies_flat_and_faces_up()
    {
        var trail = new TrailEmitter { MinDistance = 0.1f, Width = 0.4f, Orientation = TrailOrientation.FixedUp };
        Run(trail, 3, 0.5f);
        trail.Build(new Vector3(0, 5, 0));
        Assert.All(trail.Vertices, v => Assert.Equal(0f, v.Position.Y, 1e-5f));
        for (var i = 0; i < trail.Vertices.Count; i += 2)
            Assert.Equal(0.4f, Vector3.Distance(trail.Vertices[i].Position, trail.Vertices[i + 1].Position), 1e-4f);
        AssertFacing(trail, _ => Vector3.UnitY);
    }

    [Fact]
    public void Camera_facing_ribbon_turns_towards_the_camera()
    {
        var camera = new Vector3(2, 6, 4);
        var trail = new TrailEmitter { MinDistance = 0.1f, Width = 0.3f };
        Run(trail, 3, 0.5f);
        trail.Build(camera);
        AssertFacing(trail, centre => camera - centre);
        // The ribbon's width direction is perpendicular to the view direction at the centre.
        var a = trail.Vertices[4].Position;
        var b = trail.Vertices[5].Position;
        Assert.Equal(0f, Vector3.Dot(b - a, camera - (a + b) / 2), 1e-3f);
    }

    private static void AssertFacing(TrailEmitter trail, Func<Vector3, Vector3> expectedFacing)
    {
        for (var i = 0; i < trail.Indices.Count; i += 3)
        {
            var a = trail.Vertices[(int)trail.Indices[i]].Position;
            var b = trail.Vertices[(int)trail.Indices[i + 1]].Position;
            var c = trail.Vertices[(int)trail.Indices[i + 2]].Position;
            var normal = Vector3.Cross(b - a, c - a);
            Assert.True(normal.LengthSquared() > 0);
            Assert.True(Vector3.Dot(normal, expectedFacing((a + b + c) / 3)) > 0, "triangle faces away");
        }
    }

    [Fact]
    public void Width_curve_and_colour_gradient_follow_age()
    {
        var trail = new TrailEmitter
        {
            MinDistance = 0.1f,
            MaxAge = 1f,
            Width = 1f,
            Orientation = TrailOrientation.FixedUp,
            WidthCurve = AnimationCurve.Linear(0, 1, 1, 0),
            Color = new ColorGradient(new Vector4(1, 1, 0, 1), new Vector4(1, 0, 0, 0)),
        };
        Run(trail, 3, 0.9f);
        trail.Build(new Vector3(0, 5, 0));

        var newest = trail.Vertices.Count - 2;
        Assert.Equal(1f, Vector3.Distance(trail.Vertices[newest].Position, trail.Vertices[newest + 1].Position), 1e-3f);
        Assert.Equal(new Vector4(1, 1, 0, 1), trail.Vertices[newest].Color);

        // The oldest sample is about 0.9 s old: a tenth of the width and of the alpha left.
        var oldestWidth = Vector3.Distance(trail.Vertices[0].Position, trail.Vertices[1].Position);
        Assert.InRange(oldestWidth, 0.05f, 0.15f);
        Assert.InRange(trail.Vertices[0].Color.W, 0.05f, 0.15f);
        Assert.Equal(trail.Vertices[0].Color, trail.Vertices[1].Color);

        // Width and alpha only ever shrink towards the old end.
        for (var i = 2; i < trail.Vertices.Count; i += 2)
        {
            Assert.True(trail.Vertices[i].Color.W >= trail.Vertices[i - 2].Color.W);
            Assert.True(Vector3.Distance(trail.Vertices[i].Position, trail.Vertices[i + 1].Position) >=
                        Vector3.Distance(trail.Vertices[i - 2].Position, trail.Vertices[i - 1].Position) - 1e-5f);
        }
    }

    [Fact]
    public void V_counts_meters_back_from_the_newest_end()
    {
        var trail = new TrailEmitter { MinDistance = 0.1f, MetersPerV = 2, MaxAge = 10 };
        Run(trail, 3, 1);
        trail.Build(new Vector3(0, 5, 0));
        var last = trail.Vertices.Count - 2;
        Assert.Equal(0f, trail.Vertices[last].TexCoord.Y, 1e-5f);
        Assert.Equal(0f, trail.Vertices[0].TexCoord.X);
        Assert.Equal(1f, trail.Vertices[1].TexCoord.X);
        var along = Vector3.Distance(trail.Vertices[0].Position, trail.Vertices[last].Position);
        Assert.Equal(along / 2, trail.Vertices[0].TexCoord.Y, 2e-2f);
        for (var i = 2; i <= last; i += 2) Assert.True(trail.Vertices[i].TexCoord.Y < trail.Vertices[i - 2].TexCoord.Y);

        trail.MetersPerV = 0; // One texture repeat over the whole trail.
        trail.Build(new Vector3(0, 5, 0));
        Assert.Equal(1f, trail.Vertices[0].TexCoord.Y, 1e-4f);
    }

    [Theory]
    [InlineData(0, 3)]
    [InlineData(2, 7)]
    public void Sharp_corners_subdivide_both_adjacent_segments(int subdivisions, int sections)
    {
        var trail = new TrailEmitter
        {
            MaxAge = 1, MinDistance = 0.1f, Width = 2,
            CornerAngle = MathF.PI / 4, CornerSubdivisions = subdivisions,
            Orientation = TrailOrientation.FixedUp, MetersPerV = 0,
            WidthCurve = AnimationCurve.Linear(0, 1, 1, 0),
            Color = new ColorGradient(new Vector4(2, 1, 0, 1), Vector4.Zero),
        };
        trail.Update(0, Vector3.Zero);
        trail.Update(0.25f, Vector3.UnitX);
        trail.Update(0.5f, Vector3.UnitX + Vector3.UnitZ);

        Assert.Equal(2 * sections, trail.Build(Vector3.UnitY));
        Assert.Equal(6 * (sections - 1), trail.Indices.Count);
        var corner = 2 * (subdivisions + 1);
        var a = trail.Vertices[corner];
        var b = trail.Vertices[corner + 1];
        Assert.Equal(Vector3.UnitX, (a.Position + b.Position) / 2);
        Assert.Equal(1, Vector3.Distance(a.Position, b.Position), 5);
        Assert.Equal(new Vector4(1, 0.5f, 0, 0.5f), a.Color);
        Assert.Equal(1, trail.Vertices[0].TexCoord.Y, 5);
        Assert.Equal(0, trail.Vertices[^1].TexCoord.Y, 5);
        if (subdivisions > 0)
        {
            var inserted = trail.Vertices[corner + 2];
            var insertedAge = 0.5f * (1 - 1f / (subdivisions + 1));
            Assert.Equal(2 * (1 - insertedAge),
                Vector3.Distance(inserted.Position, trail.Vertices[corner + 3].Position), 5);
            Assert.Equal(1 - insertedAge, inserted.Color.W, 5);
            var center = (inserted.Position + trail.Vertices[corner + 3].Position) / 2;
            Assert.True(center.X > 1, "The inserted section follows the cubic rather than the chord.");
        }
    }

    [Fact]
    public void Straight_segments_keep_the_original_sections_and_expired_samples_leave_no_geometry()
    {
        var trail = new TrailEmitter { MinDistance = 1, MaxAge = 0.5f, MaxPoints = 3, CornerSubdivisions = 4 };
        for (var i = 0; i <= 8; i++)
            trail.Update(0.05f, new Vector3(i * 0.5f, 0, 0));
        Assert.Equal(3, trail.SampleCount);
        Assert.Equal(6, trail.Build(Vector3.UnitY));
        Assert.Equal(2, trail.Vertices[0].Position.X);

        trail.Update(0.51f, new Vector3(4.5f, 0, 0));
        Assert.Equal(1, trail.SampleCount);
        Assert.Equal(0, trail.Build(Vector3.UnitY));
        Assert.Empty(trail.Indices);
    }

    [Fact]
    public void Orthographic_ribbon_uses_a_constant_view_normal()
    {
        var trail = new TrailEmitter();
        trail.Update(0, Vector3.UnitZ);
        trail.Update(Frame, Vector3.UnitZ + Vector3.UnitX);
        trail.Build(new Vector3(0, 4, 20), Vector3.UnitY);
        Assert.All(trail.Vertices, vertex => Assert.Equal(0, vertex.Position.Y));
    }

    [Fact]
    public void Clear_forgets_the_trail()
    {
        var trail = new TrailEmitter();
        Run(trail, 3, 1);
        trail.Build(Vector3.UnitY);
        trail.Clear();
        Assert.Equal(0, trail.SampleCount);
        Assert.Empty(trail.Vertices);
        Assert.Equal(0, trail.Build(Vector3.UnitY));
    }

    [Fact]
    public void Colour_gradient_blends_between_stops()
    {
        var gradient = new ColorGradient().Add(0.5f, new Vector4(0, 0, 0, 1)).Add(0, Vector4.One).Add(1, new Vector4(0, 0, 1, 0));
        Assert.Equal(3, gradient.Count);
        Assert.Equal(new Vector4(0.5f, 0.5f, 0.5f, 1), gradient.Evaluate(0.25f));
        Assert.Equal(new Vector4(0, 0, 0.5f, 0.5f), gradient.Evaluate(0.75f));
        Assert.Equal(Vector4.One, gradient.Evaluate(-1));
        Assert.Equal(new Vector4(0, 0, 1, 0), gradient.Evaluate(2));
        Assert.Equal(Vector4.One, new ColorGradient().Evaluate(0.5f));
    }
}
