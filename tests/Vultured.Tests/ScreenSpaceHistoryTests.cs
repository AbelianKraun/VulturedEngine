using System.Numerics;

namespace Vultured.Tests;

public sealed class ScreenSpaceHistoryTests
{
    private static readonly Matrix4x4 Projection = Matrix4x4.CreatePerspectiveFieldOfView(1f, 16f / 9f, 0.1f, 100f);
    private static readonly Vector4 Settings = new(1.2f, 1f, 22f, 0.2f);

    [Fact]
    public void The_second_frame_reprojects_the_first()
    {
        var history = new ScreenSpaceHistory();
        var first = history.Next(Projection, Matrix4x4.Identity, 0.1f, true, true, Settings);
        var second = history.Next(Projection, Matrix4x4.Identity, 0.1f, true, true, Settings);

        Assert.Equal(new Vector2(0, 0), new Vector2(first.Temporal.X, first.Temporal.Y));
        Assert.Equal(new Vector2(1, 1), new Vector2(second.Temporal.X, second.Temporal.Y));
        Assert.Equal(1f, second.Temporal.Z);
        Assert.Equal(Projection, second.PreviousClipFromView);
    }

    [Fact]
    public void A_new_projection_or_new_settings_discard_the_history()
    {
        var history = new ScreenSpaceHistory();
        history.Next(Projection, Matrix4x4.Identity, 0.1f, true, true, Settings);
        var zoomed = Matrix4x4.CreatePerspectiveFieldOfView(0.5f, 16f / 9f, 0.1f, 100f);
        Assert.Equal(0f, history.Next(zoomed, Matrix4x4.Identity, 0.1f, true, true, Settings).Temporal.X);
        Assert.Equal(0f, history.Next(zoomed, Matrix4x4.Identity, 0.1f, true, true, Settings with { X = 2f }).Temporal.X);
    }

    [Fact]
    public void An_effect_turned_back_on_starts_without_history()
    {
        var history = new ScreenSpaceHistory();
        history.Next(Projection, Matrix4x4.Identity, 0.1f, true, true, Settings);
        history.Next(Projection, Matrix4x4.Identity, 0.1f, false, true, Settings);
        var back = history.Next(Projection, Matrix4x4.Identity, 0.1f, true, true, Settings);

        Assert.Equal(0f, back.Temporal.X);
        Assert.Equal(1f, back.Temporal.Y);
    }
}
