using System.Numerics;
using Silk.NET.Input;
using Vultured.Ui;
using Xunit;

namespace Vultured.Tests;

public class InputActionsTests
{
    private const float Frame = 1f / 60;

    private static readonly InputActionMap Map = new([
        new("Gameplay", true, [
            new("Move", InputActionType.Vector, [
                new(Up: "Key/W", Down: "Key/S", Left: "Key/A", Right: "Key/D"), new("Pad/LeftStick"), new("Touch/Stick:Move")]),
            new("Steer", InputActionType.Axis, [new(Negative: "Key/Left", Positive: "Key/Right"), new("Pad/RightStickX", DeadZone: 0.5f)]),
            new("Jump", InputActionType.Button, [new("Key/Space"), new("Pad/A"), new("Touch/Button:Jump")]),
            new("Fire", InputActionType.Button, [new("Mouse/Left"), new("Pad/RightTrigger")]),
        ]),
        new("Menu", false, [new("Submit", InputActionType.Button, [new("Key/Space"), new("Pad/A")])]),
    ]);

    /// <summary>Input actions fed by the test input source, one frame per step.</summary>
    private sealed class Rig : IDisposable
    {
        private readonly ScriptedInput _devices = new("");
        public readonly InputActions Input;

        public Rig(InputActionMap? map = null, SaveSection? settings = null, Gui? gui = null)
        {
            Input = new(_devices, map ?? Map, settings is null ? null : () => settings, new InputHost { Gui = gui });
            Step();
        }

        public InputAction this[string action] => Input.Action(action);

        /// <summary>Plays the steps and then one frame.</summary>
        public void Step(string script = "", float seconds = Frame)
        {
            _devices.Run(script);
            Input.Update(seconds);
        }

        public void Dispose() => Input.Dispose();
    }

    private static void Near(Vector2 expected, Vector2 actual) => Assert.True(Vector2.Distance(expected, actual) < 0.001f, $"Expected {expected}, got {actual}.");

    [Fact]
    public void A_button_is_pressed_for_one_frame_held_while_down_and_released_for_one_frame()
    {
        using var rig = new Rig();
        var jump = rig["Jump"];
        rig.Step("key Space down");
        Assert.True(jump is { Pressed: true, Held: true, Released: false, Value: 1, HeldSeconds: 0 });
        rig.Step();
        Assert.True(jump is { Pressed: false, Held: true, Released: false, HeldSeconds: Frame });
        rig.Step("key Space up");
        Assert.True(jump is { Pressed: false, Held: false, Released: true, Value: 0 });
        rig.Step();
        Assert.False(jump.Released);
    }

    [Fact]
    public void A_key_tapped_between_two_frames_still_presses_and_releases()
    {
        using var rig = new Rig();
        rig.Step("key Space down;key Space up");
        Assert.True(rig["Jump"].Pressed);
        rig.Step();
        Assert.True(rig["Jump"].Released);
    }

    [Fact]
    public void A_composite_makes_a_vector_no_longer_than_one_and_an_axis_with_opposites_that_cancel()
    {
        using var rig = new Rig();
        rig.Step("key W down");
        Near(new(0, 1), rig.Input.Vector("Move"));
        rig.Step("key D down");
        Near(Vector2.Normalize(new(1, 1)), rig.Input.Vector("Move"));
        rig.Step("key A down");
        Near(new(0, 1), rig.Input.Vector("Move"));

        rig.Step("key Left down");
        Assert.Equal(-1, rig["Steer"].Value);
        rig.Step("key Right down");
        Assert.Equal(0, rig["Steer"].Value);
    }

    [Fact]
    public void A_dead_zone_hides_small_stick_travel_and_the_rest_still_reaches_one()
    {
        using var rig = new Rig();
        rig.Step("stick left 0.1 -0.1;stick right 0.45 0");
        Assert.Equal(Vector2.Zero, rig.Input.Vector("Move"));
        Assert.Equal(0, rig["Steer"].Value);
        // Half of the travel is left past a dead zone of a half.
        rig.Step("stick right 0.75 0");
        Assert.Equal(0.5f, rig["Steer"].Value, 3);
        // A pad reports down as positive, and an action gives up as positive.
        rig.Step("stick left 0 -1;stick right -1 0");
        Near(new(0, 1), rig.Input.Vector("Move"));
        Assert.Equal(-1, rig["Steer"].Value, 3);
    }

    [Fact]
    public void A_trigger_that_trembles_around_the_press_point_presses_once()
    {
        using var rig = new Rig();
        var presses = 0;
        rig["Fire"].WhenPressed += _ => presses++;
        foreach (var travel in new[] { "0.6", "0.52", "0.6", "0.5", "0.6" }) rig.Step($"trigger right {travel}");
        Assert.Equal(1, presses);
        Assert.InRange(rig["Fire"].Value, 0.5f, 0.6f);
        rig.Step("trigger right 0.2");
        Assert.True(rig["Fire"].Released);
    }

    [Fact]
    public void The_strongest_binding_wins_and_names_its_device()
    {
        using var rig = new Rig();
        rig.Step("stick left 0.5 0");
        Assert.Equal(InputDeviceKind.Gamepad, rig["Move"].Device);
        rig.Step("key W down");
        Near(new(0, 1), rig.Input.Vector("Move"));
        Assert.Equal(InputDeviceKind.KeyboardMouse, rig["Move"].Device);
    }

    [Fact]
    public void Switching_the_action_set_releases_one_and_does_not_press_the_other()
    {
        using var rig = new Rig();
        rig.Step("key Space down");
        rig.Input.UseSet("Menu");
        rig.Step();
        Assert.True(rig["Jump"] is { Released: true, Held: false });
        Assert.False(rig["Submit"].Held);
        rig.Step("key Space up");
        rig.Step("key Space down");
        Assert.True(rig["Submit"].Pressed);
        Assert.False(rig["Jump"].Held);
        Assert.False(rig.Input.IsSetEnabled("Gameplay"));
        Assert.Throws<ArgumentException>(() => rig.Input.EnableSet("Credits"));
    }

    [Fact]
    public void Pads_keep_their_player_and_a_new_one_takes_the_free_number()
    {
        using var rig = new Rig();
        var log = new List<string>();
        rig.Input.GamepadConnected += pad => log.Add($"+{pad.Player} {pad.Name} {pad.Family}");
        rig.Input.GamepadDisconnected += pad => log.Add($"-{pad.Player}");
        rig.Step("connect 1 Sony DualSense");
        rig.Step("pad 1 A down");
        Assert.True(rig.Input.Action("Jump", player: 1).Pressed);
        Assert.False(rig.Input.Action("Jump", player: 0).Pressed);
        Assert.True(rig["Jump"].Pressed);

        rig.Step("disconnect 0;pad 1 A up");
        Assert.Null(rig.Input.Gamepad(0));
        Assert.Equal("Sony DualSense", rig.Input.Gamepad(1)!.Name);
        rig.Step("connect 2 Xbox Wireless Controller");
        Assert.Equal(["+1 Sony DualSense PlayStation", "-0", "+0 Xbox Wireless Controller Xbox"], log);
        // The keyboard belongs to the first player.
        rig.Step("key Space down");
        Assert.True(rig.Input.Action("Jump", player: 0).Pressed);
        Assert.False(rig.Input.Action("Jump", player: 1).Pressed);
    }

    [Fact]
    public void Rumble_runs_both_motors_for_its_time()
    {
        using var rig = new Rig();
        var motors = rig.Input.Gamepad(0)!.Device.VibrationMotors;
        Assert.True(rig.Input.Rumble(0.1f, 0.25f, 2));
        Assert.Equal([0.25f, 1], motors.Select(motor => motor.Speed));
        rig.Step(seconds: 0.06f);
        Assert.Equal(0.25f, motors[0].Speed);
        rig.Step(seconds: 0.06f);
        Assert.Equal([0, 0], motors.Select(motor => motor.Speed));
        Assert.False(rig.Input.Rumble(0.1f, 1, 1, player: 3));
    }

    [Fact]
    public void A_rebind_takes_the_next_input_reports_conflicts_and_survives_a_restart()
    {
        var storage = new SaveSection([]);
        using (var rig = new Rig(settings: storage))
        {
            // The key that asks is still down: it must not become the binding.
            rig.Step("key R down");
            var rebind = rig.Input.Rebind("Jump");
            InputRebind? done = null;
            rebind.Completed += value => done = value;
            rig.Step();
            Assert.Equal(InputRebindState.Listening, rebind.State);
            // A pad does not answer for a keyboard binding.
            rig.Step("key R up;pad A down");
            Assert.Equal(InputRebindState.Listening, rebind.State);
            rig.Step("key W down");
            Assert.Same(rebind, done);
            Assert.Equal((InputRebindState.Bound, "Key/W"), (rebind.State, rebind.Path));
            Assert.Equal([new InputConflict("Move", 0, "up")], rebind.Conflicts);
            // The press that chose the control is no jump.
            Assert.False(rig["Jump"].Held);
            rig.Step("key W up;pad A up");
            rig.Step("key W down");
            Assert.True(rig["Jump"].Pressed);
        }

        using var again = new Rig(settings: storage);
        Assert.Equal("Key/W", again["Jump"].Bindings[0].Path);
        Assert.Equal("Pad/A", again["Jump"].Bindings[1].Path);
        Assert.Equal("Key/Space", again.Input.Map.Find("Jump")!.Bindings[0].Path);
        again.Input.ResetBindings();
        Assert.Equal("Key/Space", again["Jump"].Bindings[0].Path);
        Assert.Empty(storage.Section(InputActions.SettingsSection).Keys);
    }

    [Fact]
    public void A_rebind_can_be_canceled_refused_or_undone_and_can_change_one_part()
    {
        using var rig = new Rig();
        var canceled = rig.Input.Rebind("Jump");
        rig.Step("key Escape down;key Escape up");
        Assert.Equal((InputRebindState.Canceled, "Key/Space"), (canceled.State, rig["Jump"].Bindings[0].Path));
        rig.Step();

        var refused = rig.Input.Rebind("Jump", share: false);
        rig.Step("key W down;key W up");
        Assert.Equal((InputRebindState.Refused, "Key/Space"), (refused.State, rig["Jump"].Bindings[0].Path));
        Assert.Single(refused.Conflicts);
        rig.Step();

        var part = rig.Input.Rebind("Move", 0, "up");
        rig.Step("key I down;key I up");
        Assert.Equal((InputRebindState.Bound, "Key/I", "Key/S"), (part.State, rig["Move"].Bindings[0].Up, rig["Move"].Bindings[0].Down));
        part.Undo();
        Assert.Equal("Key/W", rig["Move"].Bindings[0].Up);

        Assert.Throws<ArgumentException>(() => rig.Input.Rebind("Move", 0));
        Assert.Throws<ArgumentException>(() => rig.Input.Bind("Jump", 0, "Pad/LeftStick"));
    }

    [Fact]
    public void A_saved_binding_that_no_longer_fits_the_map_is_ignored()
    {
        var storage = new SaveSection([]);
        var saved = storage.Section(InputActions.SettingsSection).Section("Jump");
        saved.Set("0", "Key/J");
        saved.Set("1", "Key/NoSuchKey");
        saved.Set("9", "Key/K");
        using var rig = new Rig(settings: storage);
        Assert.Equal(["Key/J", "Pad/A", "Touch/Button:Jump"], rig["Jump"].Bindings.Select(binding => binding.Path));
    }

    [Fact]
    public void Prompts_follow_the_device_and_the_maker_of_the_pad()
    {
        using var rig = new Rig();
        Assert.Null(rig.Input.ActiveDevice);
        Assert.Equal("Space", rig.Input.Prompt("Jump")!.Text);
        Assert.Equal(["key_w", "key_s", "key_a", "key_d"], rig.Input.Prompt("Move")!.Glyphs);

        var changes = new List<InputDeviceKind>();
        rig.Input.ActiveDeviceChanged += changes.Add;
        rig.Step("connect 1 DualSense Wireless Controller;pad 1 B down");
        Assert.Equal([InputDeviceKind.Gamepad], changes);
        var prompt = rig.Input.Prompt("Jump")!;
        Assert.Equal(("Cross", "playstation_cross"), (prompt.Text, prompt.Glyphs[0]));
        Assert.Null(rig.Input.Prompt("Submit", InputDeviceKind.Touch));
    }

    [Fact]
    public void Two_thumbs_work_an_on_screen_stick_and_button_at_once()
    {
        var gui = new Gui(new MonospaceMetrics());
        gui.Root.Add(new TouchStick { Control = "Move", Width = 100, Height = 100, HorizontalAlign = Align.Start, VerticalAlign = Align.Start });
        gui.Root.Add(new TouchButton { Control = "Jump", Width = 80, Height = 80, HorizontalAlign = Align.End, VerticalAlign = Align.Start });
        gui.Update(new GuiInput(), new(800, 600), 0);
        using var rig = new Rig(gui: gui);

        rig.Step("touch 1 down 50 50;touch 2 down 760 40");
        Assert.True(rig["Jump"].Pressed);
        // Past the rim the stick stays at full travel, and the finger keeps it outside its bounds.
        rig.Step("touch 1 move 50 -200");
        Near(new(0, 1), rig.Input.Vector("Move"));
        Assert.Equal(2, rig.Input.Touches.Count);
        Assert.Equal(InputDeviceKind.Touch, rig.Input.ActiveDevice);
        rig.Step("touch 1 up;touch 2 up");
        Assert.Equal(Vector2.Zero, rig.Input.Vector("Move"));
        Assert.True(rig["Jump"].Released);
        // The left mouse button works them too, and does not fire.
        rig.Step("mouse 760 40;button Left down");
        Assert.True(rig["Jump"].Held);
        Assert.False(rig["Fire"].Held);
    }

    [Fact]
    public void Swipes_drags_and_pinches_drive_actions()
    {
        using var rig = new Rig(new([new("Touch", true, [
            new("Dodge", InputActionType.Button, [new("Touch/SwipeLeft")]),
            new("Pan", InputActionType.Vector, [new("Touch/Drag")]),
            new("Zoom", InputActionType.Axis, [new("Touch/Pinch")]),
            new("Pick", InputActionType.Button, [new("Touch/Tap")]),
        ])]));
        rig.Step("touch 1 down 300 300");
        rig.Step("touch 1 move 200 290");
        Near(new(-100, 10), rig.Input.Vector("Pan"));
        rig.Step("touch 1 up");
        Assert.True(rig["Dodge"].Pressed);
        Assert.False(rig["Pick"].Pressed);
        rig.Step();

        rig.Step("touch 1 down 100 100;touch 1 up");
        rig.Step();
        Assert.True(rig["Pick"].Pressed);
        rig.Step();

        rig.Step("touch 1 down 100 100;touch 2 down 200 100");
        rig.Step("touch 2 move 250 100");
        Assert.Equal(0.5f, rig["Zoom"].Value, 3);
        Assert.Equal(Vector2.Zero, rig.Input.Vector("Pan"));
    }

    [Fact]
    public void Keys_typed_into_a_text_field_are_not_actions()
    {
        var typing = true;
        var devices = new ScriptedInput("");
        using var input = new InputActions(devices, Map, null, new InputHost { KeyboardBlocked = () => typing });
        devices.Run("key Space down");
        input.Update(Frame);
        Assert.False(input.Action("Jump").Held);
        // It stays the field's key until it comes up.
        typing = false;
        input.Update(Frame);
        Assert.False(input.Action("Jump").Held);
        devices.Run("key Space up");
        input.Update(Frame);
        devices.Run("key Space down");
        input.Update(Frame);
        Assert.True(input.Action("Jump").Pressed);
    }

    [Theory]
    [InlineData("""{"sets":[{"name":"A","actions":[{"name":"Jump"},{"name":"Jump"}]}]}""")]
    [InlineData("""{"sets":[{"name":"A","actions":[{"name":"Jump","bindings":[{"path":"Key/Nope"}]}]}]}""")]
    [InlineData("""{"sets":[{"name":"A","actions":[{"name":"Move","type":"Vector","bindings":[{"path":"Key/W"}]}]}]}""")]
    [InlineData("""{"sets":[{"name":"A","actions":[{"name":"Jump","bindings":[{"up":"Key/W"}]}]}]}""")]
    [InlineData("""{"sets":[{"name":"A","actions":[{"name":"Jump","bindings":[{"path":"Pad/A","deadZone":1}]}]}]}""")]
    public void A_map_that_breaks_a_rule_does_not_load(string json) => Assert.Throws<ArgumentException>(() => InputActionMap.Parse(json));

    [Fact]
    public void A_map_keeps_its_content_as_json()
    {
        var text = Map.ToJson();
        Assert.Equal(text, InputActionMap.Parse(text).ToJson());
        Assert.Equal(1, InputActionMap.Parse("""{"sets":[{"name":"A","actions":[{"name":"Jump","bindings":[{"path":"key/space"}]}]}]}""").Find("Jump")!.Bindings[0].Scale);
        InputActionMap.Starter().Validate();
    }

    [Fact]
    public void The_escape_that_closes_a_dialog_does_not_also_pause()
    {
        var devices = new ScriptedInput("");
        var gui = new Gui(new MonospaceMetrics());
        var keys = new SilkGuiInput(devices);
        using var input = new InputActions(devices, new([new("Gameplay", true, [new("Pause", InputActionType.Button, [new("Key/Escape")])])]), null,
            new InputHost { Gui = gui, KeyboardBlocked = () => gui.WantsKeyboard });
        gui.ShowModal(new Dialog("Paused"));
        Step();

        Step("key Escape down");
        Assert.Empty(gui.Modals);
        Assert.False(input.Action("Pause").Held);
        Step();
        Assert.False(input.Action("Pause").Held);
        Step("key Escape up");
        Step("key Escape down");
        Assert.True(input.Action("Pause").Pressed);

        void Step(string script = "")
        {
            devices.Run(script);
            var events = new GuiInput();
            keys.Drain(events, pointerBlocked: false, keyboardBlocked: false);
            gui.Update(events, new(800, 600), Frame);
            input.Update(Frame);
        }
    }

    [Fact]
    public void In_the_editors_play_mouse_and_fingers_reach_the_control_under_them()
    {
        var window = new ScriptedInput("");
        var play = new Vultured.Editor.PlayInput(window) { PointerOrigin = new(300, 200) };
        var gui = new Gui(new MonospaceMetrics());
        gui.Root.Add(new TouchButton { Control = "Jump", Width = 80, Height = 80, HorizontalAlign = Align.Start, VerticalAlign = Align.Start });
        gui.Update(new GuiInput(), new(800, 600), 0);
        using var input = new InputActions(play, Map, null, new InputHost { Gui = gui });

        Assert.True(Holds("mouse 340 240;button Left down"));
        Assert.False(Holds("button Left up"));
        Assert.True(Holds("touch 1 down 340 240"));
        Assert.Equal(new Vector2(40, 40), input.Touches[0].Position);

        bool Holds(string script)
        {
            window.Run(script);
            input.Update(Frame);
            return input.Action("Jump").Held;
        }
    }

    [Fact]
    public void A_game_that_keeps_its_own_input_setting_still_starts()
    {
        var storage = new SaveSection([]);
        storage.Set("input", "pad");
        using (var rig = new Rig(settings: storage)) rig.Input.Bind("Jump", 0, "Key/J");
        Assert.Equal("pad", storage.Get("input", ""));

        // Even a value where the bindings belong is no reason not to start.
        var damaged = new SaveSection([]);
        damaged.Set(InputActions.SettingsSection, "pad");
        using var start = new Rig(settings: damaged);
        Assert.Equal("Key/Space", start["Jump"].Bindings[0].Path);
    }

    [Fact]
    public void A_button_held_before_the_first_look_at_one_player_is_held_and_not_pressed()
    {
        using var rig = new Rig();
        rig.Step("key Space down;pad 0 A down");
        rig.Step();
        Assert.True(rig.Input.Action("Jump", player: 0) is { Held: true, Pressed: false });
        rig.Input.UseSet("Menu");
        rig.Step();
        Assert.False(rig.Input.Action("Submit", player: 0).Held);
        rig.Step("pad 0 A up;key Space up");
        rig.Step("pad 0 A down");
        Assert.True(rig.Input.Action("Submit", player: 0).Pressed);
    }

    [Fact]
    public void Resetting_the_bindings_ends_a_rebind_of_one_that_goes_away()
    {
        using var rig = new Rig();
        rig.Input.Bind("Fire", 2, "Key/F");
        var rebind = rig.Input.Rebind("Fire", 3, device: InputDeviceKind.KeyboardMouse);
        rig.Input.ResetBindings();
        Assert.Equal(InputRebindState.Canceled, rebind.State);
        rig.Step("key G down");
        Assert.Equal(2, rig["Fire"].Bindings.Count);
    }

    [Fact]
    public void What_happens_in_a_pause_does_not_arrive_after_it()
    {
        var devices = new ScriptedInput("");
        using var input = new InputActions(devices, new([new("Gameplay", true, [
            new("Jump", InputActionType.Button, [new("Key/Space")]), new("Look", InputActionType.Vector, [new("Mouse/Delta")])])]));
        input.Update(Frame);
        devices.Run("key Space down;key Space up;mouse 900 0;scroll 3");
        input.Skip();
        input.Update(Frame);
        Assert.False(input.Action("Jump").Pressed);
        Assert.Equal(Vector2.Zero, input.Vector("Look"));
    }

    [Fact]
    public void An_idle_frame_makes_no_garbage()
    {
        using var rig = new Rig(InputActionMap.Starter());
        for (var frame = 0; frame < 100; frame++) rig.Input.Update(Frame);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var frame = 0; frame < 100; frame++) rig.Input.Update(Frame);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    /// <summary>Makes its action, moves its node with it and drops the action again.</summary>
    private sealed class Mover : Behaviour
    {
        public static int Presses;
        public static bool Remove;

        public override void Start()
        {
            App.Input.SetAction(new("Go", InputActionType.Vector, [new("Pad/LeftStick")]), "Walk");
            App.Input.SetAction(new("Honk", InputActionType.Button, [new("Pad/B")]), "Walk");
            App.Input.Action("Honk").WhenPressed += _ => Presses++;
        }

        public override void Update(Time time)
        {
            Node.Transform.Position += new Vector3(App.Input.Vector("Go"), 0) * time.Delta;
            if (Remove) App.Input.RemoveAction("Go");
        }
    }

    [Fact]
    public void A_behaviour_makes_uses_and_removes_actions_and_its_handlers_leave_with_it()
    {
        (Mover.Presses, Mover.Remove) = (0, false);
        var devices = new ScriptedInput("");
        using var input = new InputActions(devices);
        var scripts = new ScriptAssembly([typeof(Mover)]);
        var scene = new Scene();
        var node = scene.Root.Add(new Node("Mover"));
        node.Behaviours.Add(typeof(Mover).FullName!);
        var time = new Time();
        var folder = Path.Combine(Path.GetTempPath(), "vultured-input-tests");
        var runtime = new SceneRuntime(null!, scene, null,
            new() { Input = input, Saves = new(new SaveGames(new FileSaveStorage(folder))) }, isolatedWidgets: true, sharedScripts: scripts);
        Step("stick left 1 0;pad B down");
        Assert.InRange(node.Transform.Position.X, 0.9f * Frame, 1.1f * Frame);
        Assert.Equal(1, Mover.Presses);

        var go = input.Action("Go");
        Mover.Remove = true;
        Assert.Throws<ArgumentException>(() => { Step(); Step(); });
        Assert.Null(input.Find("Go"));
        Assert.Equal(Vector2.Zero, go.Vector);

        runtime.Dispose();
        devices.Run("pad B up");
        input.Update(Frame);
        devices.Run("pad B down");
        input.Update(Frame);
        Assert.True(input.Action("Honk").Pressed);
        Assert.Equal(1, Mover.Presses);
        scripts.Unload();

        void Step(string script = "")
        {
            devices.Run(script);
            time.Advance(Frame);
            input.Update(time.UnscaledDelta);
            runtime.Update(time);
        }
    }
}
