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
