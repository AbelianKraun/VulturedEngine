using System.Numerics;
using Xunit;

namespace Vultured.Tests;

public class GamepadActionsTests
{
    private const float Zone = GamepadActions.StickDeadZone;

    [Fact]
    public void A_stick_inside_the_dead_zone_reads_as_centred() =>
        Assert.Equal(Vector2.Zero, GamepadActions.RadialDeadZone(new Vector2(0.12f, -0.12f), Zone));

    [Fact]
    public void Output_rises_from_zero_at_the_zone_edge_to_one_at_full_deflection()
    {
        Assert.Equal(0f, GamepadActions.RadialDeadZone(new Vector2(Zone + 1e-4f, 0), Zone).X, 3);
        Assert.Equal(0.5f, GamepadActions.RadialDeadZone(new Vector2((1 + Zone) / 2, 0), Zone).X, 4);
        Assert.Equal(1f, GamepadActions.RadialDeadZone(new Vector2(1, 0), Zone).X, 4);
    }

    [Fact]
    public void The_zone_keeps_direction_and_does_not_snap_diagonals_to_an_axis()
    {
        // 0.15 on Y alone is inside the zone; a per-axis zone would drop it and turn this into pure X.
        var input = new Vector2(0.6f, 0.15f);
        var output = GamepadActions.RadialDeadZone(input, Zone);
        Assert.Equal(MathF.Atan2(input.Y, input.X), MathF.Atan2(output.Y, output.X), 4);
        Assert.True(output.Y > 0);
    }

    [Fact]
    public void Corners_beyond_the_unit_circle_are_clamped_to_length_one() =>
        Assert.Equal(1f, GamepadActions.RadialDeadZone(new Vector2(1, 1), Zone).Length(), 4);

    [Theory]
    [InlineData(0.05f, 0f)]
    [InlineData(0.55f, 0.5f)]
    [InlineData(1f, 1f)]
    public void Triggers_get_a_one_axis_zone(float value, float expected) =>
        Assert.Equal(expected, GamepadActions.ApplyDeadZone(value, GamepadActions.TriggerDeadZone), 4);

    [Fact]
    public void Sticks_triggers_and_buttons_map_to_camera_actions()
    {
        // Left stick pushed away (pads report up as -Y), right stick right, right trigger pulled, left stick clicked.
        using var input = new ScriptedInput("stick left 0 -1; stick right 1 0; trigger right 1; pad LeftStick down");
        input.Advance(0.016);
        var actions = GamepadActions.Read(GamepadActions.FirstConnected(input)!);
        Assert.Equal(new Vector2(0, 1), actions.Move);
        Assert.Equal(new Vector2(1, 0), actions.Look);
        Assert.Equal(1f, actions.Vertical);
        Assert.True(actions.Fast);
    }

    [Fact]
    public void A_resting_pad_asks_for_nothing()
    {
        using var input = new ScriptedInput("wait 0");
        Assert.Equal(default, GamepadActions.Read(GamepadActions.FirstConnected(input)!));
    }

    [Fact]
    public void The_left_bumper_goes_down_at_full_speed()
    {
        using var input = new ScriptedInput("pad LeftBumper down");
        input.Advance(0.016);
        Assert.Equal(-1f, GamepadActions.Read(GamepadActions.FirstConnected(input)!).Vertical);
    }
}
