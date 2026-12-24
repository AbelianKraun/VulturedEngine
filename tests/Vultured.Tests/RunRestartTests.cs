using System.Numerics;
using Silk.NET.Input;
using Vultured.Ui;
using Xunit;

namespace Vultured.Tests;

/// <summary>A process that plays several runs starts each of them as a new process would.</summary>
public class RunRestartTests
{
    [Fact]
    public void The_input_plays_another_script_from_its_start_with_nothing_held()
    {
        using var input = new ScriptedInput("key W down; mouse 100 60; button Left down; pad A down; connect 1; wait 9; key X down") { FixedStep = 0.1 };
        input.Advance(0);
        var keyboard = input.Keyboards[0];
        var pressed = new List<Key>();
        keyboard.KeyDown += (_, key, _) => pressed.Add(key);

        input.Restart("wait 0.15; key D down");

        Assert.False(keyboard.IsKeyPressed(Key.W));
        Assert.False(input.Mice[0].IsButtonPressed(MouseButton.Left));
        Assert.Equal(Vector2.Zero, input.Mice[0].Position);
        var pad = Assert.Single(input.Gamepads);
        Assert.DoesNotContain(pad.Buttons, button => button.Pressed);

        input.Advance(0);
        input.Advance(0);
        Assert.Empty(pressed);
        input.Advance(0);
        Assert.Equal([Key.D], pressed); // Whoever listened before still does.
    }

    [Fact]
    public void The_clock_counts_from_zero_at_normal_speed()
    {
        var time = new Time { FixedStep = 0.1f };
        time.Scale = 0.5f;
        for (var frame = 0; frame < 3; frame++) Frame(time);

        time.Restart();

        Assert.Equal((0, 0d, 0d, 1f), ((int)time.FrameCount, time.Total, time.UnscaledTotal, time.Scale));
        var fresh = new Time { FixedStep = 0.1f };
        for (var frame = 0; frame < 3; frame++) Frame(time);
        for (var frame = 0; frame < 3; frame++) Frame(fresh);
        Assert.Equal(fresh.Total, time.Total);
        Assert.Equal(fresh.Delta, time.Delta);

        static void Frame(Time time)
        {
            time.Advance(1);
            time.CountFrame();
        }
    }

    [Fact]
    public void The_fog_of_the_next_scene_starts_with_the_noise_where_its_own_wind_has_it()
    {
        var (scene, next) = (new Scene(), new Scene());
        (scene.Rendering.Fog.Enabled, next.Rendering.Fog.Enabled) = (true, true);
        scene.Rendering.Fog.Wind = new(9, 0, 0);
        next.Rendering.Fog.Wind = new(1, 0, 2);
        var history = new FogHistory();
        for (var frame = 0; frame < 5; frame++) Prepare(history, scene, frame);

        history.Restart();

        var fresh = new FogHistory();
        for (var frame = 0; frame < 3; frame++) Assert.Equal(Prepare(fresh, next, frame), Prepare(history, next, frame));

        static (Vector4 Drift, Vector4 Jitter, float Reuse) Prepare(FogHistory history, Scene scene, float time)
        {
            history.Prepare(scene.Rendering.Fog, Matrix4x4.Identity, 0.1f, 100, time, null, out var uniforms);
            return (uniforms.Drift, uniforms.Jitter, uniforms.PreviousGrid.Z);
        }
    }

    [Fact]
    public void The_clouds_of_the_next_scene_start_with_the_first_sample()
    {
        var history = new CloudHistory();
        var view = new CloudView(Matrix4x4.Identity, Vector3.Zero, -Vector3.UnitZ, 1, Vector4.One, Vector2.Zero);
        for (var frame = 0; frame < 3; frame++) history.Advance(view);

        history.Restart();

        Assert.Equal(new CloudHistory().Advance(view), history.Advance(view));
    }

    [Fact]
    public void A_cleared_scene_starts_its_animated_tiles_over()
    {
        var scene = new Scene { TileSeconds = 4 };
        scene.Clear();
        Assert.Equal(0, scene.TileSeconds);
    }

    [Fact]
    public void The_gui_forgets_the_pointer_the_focus_and_what_was_open()
    {
        var gui = new Gui(new MonospaceMetrics());
        var button = new Vultured.Ui.Button("Play") { Tooltip = "Starts" };
        gui.Root.Add(button);
        gui.ShowModal(new Dialog("Quit?"));
        var input = new GuiInput();
        input.PointerMove(new Vector2(400, 300));
        gui.Update(input, new Vector2(800, 600), 1);
        Assert.True(gui.WantsPointer);

        gui.Restart();
        gui.Update(new GuiInput(), new Vector2(800, 600), 0);

        Assert.False(gui.WantsPointer);
        Assert.Empty(gui.Modals);
        Assert.Null(gui.Hovered);
        Assert.Null(gui.Focused);
        Assert.Equal(0, gui.Time);
        Assert.Contains(button, gui.Root.Children);
    }
}
