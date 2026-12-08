using System.Numerics;

namespace Vultured.Tests;

public class CloudTests
{
    private static readonly CloudView View = new(Matrix4x4.Identity, Vector3.Zero, -Vector3.UnitZ, 1,
        new Vector4(0.5f, 1, 1500, 1500), Vector2.Zero);

    [Theory]
    [InlineData(1u, 1u)]
    [InlineData(720u, 360u)]
    [InlineData(721u, 361u)]
    public void Quarter_resolution_rounds_each_dimension_up(uint input, uint output) =>
        Assert.Equal(output, CloudHistory.HalfExtent(input));

    [Fact]
    public void History_supplies_the_previous_rendered_view_and_ping_pongs_buffers()
    {
        var history = new CloudHistory();
        var first = history.Advance(View);
        var next = View with { ViewProjection = Matrix4x4.CreateScale(2), Position = new Vector3(1, 2, 3) };
        var second = history.Advance(next);

        Assert.False(first.Valid);
        Assert.True(second.Valid);
        Assert.Equal(View, second.Previous);
        Assert.Equal(0, first.WriteIndex);
        Assert.Equal(1, second.WriteIndex);
    }

    [Fact]
    public void Explicit_reset_invalidates_the_next_frame_without_restarting_jitter()
    {
        var history = new CloudHistory();
        history.Advance(View);
        history.Reset();

        var restarted = history.Advance(View);
        Assert.False(restarted.Valid);
        Assert.Equal(1u, restarted.JitterFrame);
        Assert.True(history.Advance(View).Valid);
    }

    [Fact]
    public void Camera_cuts_and_layer_changes_invalidate_history()
    {
        var cuts = new[]
        {
            View with { Position = new Vector3(250, 0, 0) },
            View with { Forward = Vector3.UnitX },
            View with { FieldOfView = 1.4f },
            View with { Shape = View.Shape with { X = 0.8f } },
            View with { Drift = new Vector2(5000, 0) },
        };
        foreach (var cut in cuts)
        {
            var history = new CloudHistory();
            history.Advance(View);
            Assert.False(history.Advance(cut).Valid);
            Assert.True(history.Advance(cut).Valid);
        }
    }

    [Fact]
    public void Jitter_is_a_repeatable_function_of_rendered_frame_count()
    {
        var first = new CloudHistory();
        var second = new CloudHistory();
        for (uint frame = 0; frame < 128; frame++)
        {
            var sample = first.Advance(View).JitterFrame;
            Assert.Equal(frame % 64, sample);
            Assert.Equal(sample, second.Advance(View).JitterFrame);
        }
    }

    [Fact]
    public void Prepare_reprojects_the_previous_view_by_the_wind_drift_since_it()
    {
        // The settings Vesper Lane uses: both renderers march its clouds from these constants.
        var shape = new Vector4(0.9f, 1.2f, 1500, 1500);
        var camera = new Camera { Position = new Vector3(0, 2, 0) };
        var history = new CloudHistory();
        var first = history.Prepare(Matrix4x4.Identity, camera, shape, new Vector4(1.5f, 0.4f, 10, 0), default);
        var second = history.Prepare(Matrix4x4.CreateScale(2), camera, shape, new Vector4(1.5f, 0.4f, 12, 0), default);

        Assert.Equal((0, 0f), (first.WriteIndex, first.Constants.PreviousCamera.W));
        Assert.Equal(1, second.WriteIndex);
        Assert.Equal(Matrix4x4.Identity, second.Constants.PreviousViewProjection);
        Assert.Equal(new Vector4(0, 2, 0, 1), second.Constants.PreviousCamera);
        var delta = second.Constants.WindDeltaAndJitter;
        Assert.Equal(-3f, delta.X, 1e-4f);
        Assert.Equal(-0.8f, delta.Z, 1e-4f);
        Assert.Equal(1f, delta.W);
    }

    [Fact]
    public void Weather_drift_replaces_the_scene_wind()
    {
        Assert.Equal(new Vector2(30, 8), CloudHistory.Drift(new Vector4(3, 0.8f, 10, 0), default));
        Assert.Equal(new Vector2(7, -2), CloudHistory.Drift(new Vector4(3, 0.8f, 10, 0), new Vector4(7, -2, 1.5f, 0.2f)));
        Assert.False(CloudHistory.Visible(new Vector4(0, 1.2f, 1500, 1500)));
        Assert.True(CloudHistory.Visible(new Vector4(0.9f, 1.2f, 1500, 1500)));
    }

    [Fact]
    public void Sun_screen_position_matches_on_both_clip_space_conventions()
    {
        // Looking down -Z with the sun up and to the right of the view centre.
        var view = Matrix4x4.CreateLookAt(Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1.2f, 16 / 9f, 0.1f, 100);
        var vulkan = projection with { M22 = -projection.M22 };
        var towardSun = Vector3.Normalize(new Vector3(0.2f, 0.3f, -1));
        var web = SunScreen.Project(view * projection, towardSun, 1, 16 / 9f, 0.4f, 0.25f, yUp: true);
        var desktop = SunScreen.Project(view * vulkan, towardSun, 1, 16 / 9f, 0.4f, 0.25f, yUp: false);

        Assert.True(web.Uv.X > 0.5f && web.Uv.Y < 0.5f, "The sun sits right of centre and above it, from the top left.");
        Assert.Equal(desktop.Uv.X, web.Uv.X, 1e-5f);
        Assert.Equal(desktop.Uv.Y, web.Uv.Y, 1e-5f);
        Assert.Equal((0.4f, 0.25f), (web.GodRays, web.LensFlare));
        Assert.Equal(default, SunScreen.Project(view * projection, -towardSun, 1, 16 / 9f, 0.4f, 0.25f, yUp: true));
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    [InlineData(64)]
    public void Noise_cells_repeat_on_all_axes_including_negative_coordinates(int period)
    {
        var p = new Vector3(-2.125f, 3.25f, 7.5f);
        foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
        {
            var wrapped = p + axis * period;
            Assert.Equal(CloudNoise.Perlin(p, period), CloudNoise.Perlin(wrapped, period));
            Assert.Equal(CloudNoise.Worley(p, period), CloudNoise.Worley(wrapped, period));
        }
    }
}
