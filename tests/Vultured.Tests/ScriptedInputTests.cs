using System.Numerics;
using Silk.NET.Input;
using Xunit;

namespace Vultured.Tests;

public class ScriptedInputTests
{
    [Fact]
    public void A_key_stays_down_for_every_frame_of_its_wait()
    {
        using var input = new ScriptedInput("key W down; wait 0.5; key W up");
        var keyboard = input.Keyboards[0];
        var framesDown = 0;
        for (var frame = 0; frame < 60; frame++)
        {
            input.Advance(0.1);
            if (keyboard.IsKeyPressed(Key.W)) framesDown++;
        }
        Assert.Equal(5, framesDown);
        Assert.True(input.Finished);
    }

    [Fact]
    public void A_fixed_step_counts_frames_instead_of_measured_time()
    {
        // A deterministic run's first frames can take seconds of wall time; the script must not run ahead of them.
        using var input = new ScriptedInput("wait 0.5; key W down") { FixedStep = 0.1 };
        var keyboard = input.Keyboards[0];
        for (var frame = 0; frame < 5; frame++)
        {
            input.Advance(3);
            Assert.False(keyboard.IsKeyPressed(Key.W));
        }
        input.Advance(3);
        Assert.True(keyboard.IsKeyPressed(Key.W));
    }

    [Fact]
    public void A_wait_of_zero_gives_the_next_steps_their_own_frame()
    {
        using var input = new ScriptedInput("button Right down; wait 0; mouseby 20 5");
        var mouse = input.Mice[0];
        input.Advance(0.016);
        Assert.True(mouse.IsButtonPressed(MouseButton.Right));
        Assert.Equal(Vector2.Zero, mouse.Position);
        input.Advance(0.016);
        Assert.Equal(new Vector2(20, 5), mouse.Position);
    }

    [Fact]
    public void Mouse_steps_raise_the_events_the_ui_listens_to()
    {
        using var input = new ScriptedInput("mouse 100 60\nbutton Left down # press");
        var mouse = input.Mice[0];
        var events = new List<string>();
        mouse.MouseMove += (_, position) => events.Add($"move {position}");
        mouse.MouseDown += (_, button) => events.Add($"down {button}");
        input.Advance(0.016);
        Assert.Equal([$"move {new Vector2(100, 60)}", "down Left"], events);
    }

    [Fact]
    public void Type_and_scroll_steps_reach_the_text_and_wheel_events()
    {
        using var input = new ScriptedInput("type Cloth 2; scroll -3");
        var typed = "";
        var wheel = 0f;
        input.Keyboards[0].KeyChar += (_, character) => typed += character;
        input.Mice[0].Scroll += (_, scroll) => wheel += scroll.Y;
        input.Advance(0.016);
        Assert.Equal("Cloth 2", typed);
        Assert.Equal(-3, wheel);
    }

    [Theory]
    [InlineData("jump")]
    [InlineData("key W sideways")]
    [InlineData("wait")]
    public void Malformed_steps_are_rejected(string script) =>
        Assert.ThrowsAny<Exception>(() => new ScriptedInput(script));
}
