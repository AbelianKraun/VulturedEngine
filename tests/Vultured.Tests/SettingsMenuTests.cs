using System.Numerics;
using Vultured.Ui;
using Button = Vultured.Ui.Button;

namespace Vultured.Tests;

/// <summary>The ready-made settings screen, worked as a player does: with the pointer, the keyboard and a gamepad.</summary>
public sealed class SettingsMenuTests
{
    private const float Frame = 1f / 60;
    private static readonly Vector2 Screen = new(1280, 720);

    private static readonly InputActionMap Actions = new([
        new("Game", true, [
            new("Move", InputActionType.Vector, [new(Up: "Key/W", Down: "Key/S", Left: "Key/A", Right: "Key/D")]),
            new("Look", InputActionType.Vector, [new("Mouse/Delta"), new("Pad/RightStick")]) { Role = InputActionRole.Look },
            new("Jump", InputActionType.Button, [new("Key/Space"), new("Pad/A")]),
            new("Use", InputActionType.Button, [new("Key/E")]),
            new("Crouch", InputActionType.Button, [new("Key/C")]) { Role = InputActionRole.Hold },
        ]),
    ]);

    /// <summary>One session of a game. Passing the settings of an earlier one starts it again.</summary>
    private sealed class Game : IDisposable
    {
        private readonly ScriptedInput _devices = new("");
        private readonly GuiGamepads _pads = new();
        public readonly Gui Gui = new(new MonospaceMetrics());
        public readonly PlayerOptions Options = new();
        public readonly AudioMixer Mixer = new();
        public readonly InputActions Input;
        public readonly GameWindow Window;
        public readonly SettingsMenu Menu;
        public readonly SaveSection Settings;

        public Game(SaveSection? settings = null, PlayerOptionSettings? defaults = null, bool browser = false, InputActionMap? actions = null)
        {
            Settings = settings ?? new SaveSection([]);
            var backend = new DetachedWindow();
            Window = new(backend, null, () => Settings);
            backend.Request = Window.Saved;
            Input = new(_devices, actions ?? Actions, () => Settings, new InputHost { Gui = Gui, GamepadBlocked = () => Gui.WantsGamepad }) { Options = Options };
            Options.Attach(Gui);
            Options.Start(defaults, () => Settings);
            Mixer.Start(null, () => Settings);
            Menu = new(Gui, Options, Window, Mixer, Input, () => Settings, browser);
            Step();
        }

        public void Step(string devices = "", GuiInput? gui = null, float seconds = Frame)
        {
            _devices.Run(devices);
            gui ??= new();
            _pads.Poll(_devices, Gui.WantsGamepad ? gui : null, seconds);
            // The players update the GUI first.
            Gui.Update(gui, Screen, seconds);
            Input.Update(seconds);
        }

        public void Press(params GuiKey[] keys)
        {
            foreach (var key in keys) Step(gui: new GuiInput().Key(key));
        }

        public void Click(Widget widget, float along = 0.5f)
        {
            if (widget.Parent is not null) Gui.SetFocus(widget);
            Step();
            var at = widget.Bounds.Position + widget.Bounds.Size * new Vector2(along, 0.5f);
            Step(gui: new GuiInput().Click(at));
            Step();
        }

        public Button Button(string text) => Widgets(Gui.Modals[^1]).OfType<Button>().First(button => button.Text == text);
        public SettingsRowView Row(string key) => Widgets(Gui.Modals[0]).OfType<SettingsRowView>().Single(view => view.Row.Key == key);
        public T Control<T>(string key) where T : Widget => Widgets(Row(key)).OfType<T>().First();
        public Button Binding(string key, bool pad = false) => Widgets(Row(key).Control.Children[pad ? 1 : 0]).OfType<Button>().First();

        private static IEnumerable<Widget> Widgets(Widget root) => root.Children.SelectMany(Widgets).Prepend(root);
        public void Dispose() => Input.Dispose();
    }

    [Fact]
    public void One_call_opens_it_and_what_the_player_changes_takes_effect_and_is_there_at_the_next_start()
    {
        using var game = new Game();
        game.Menu.Open(SettingsMenu.Audio);
        game.Step();
        game.Click(game.Control<Slider>("audio.Music"), 0);
        Assert.Equal(0, game.Mixer.Find("Music")!.UserVolume);

        game.Click(game.Button(SettingsMenu.Display));
        game.Click(game.Control<Toggle>("display.vsync"));
        Assert.False(game.Window.VSync);

        game.Click(game.Button(SettingsMenu.Controls));
        game.Click(game.Binding("controls.bind.Jump"));
        game.Step("key J down");
        game.Step("key J up");
        Assert.Equal("Key/J", game.Input.Action("Jump").Bindings[0].Path);
        Assert.Equal("J", game.Binding("controls.bind.Jump").Text);

        game.Click(game.Button("Close"));
        Assert.False(game.Menu.IsOpen);
        game.Step("key J down");
        Assert.True(game.Input.Action("Jump").Pressed);

        using var next = new Game(game.Settings);
        Assert.Equal(0, next.Mixer.Find("Music")!.UserVolume);
        Assert.False(next.Window.VSync);
        Assert.Equal("Key/J", next.Input.Action("Jump").Bindings[0].Path);
    }

    [Fact]
    public void A_gamepad_reaches_every_page_changes_a_value_and_does_not_play_the_game_meanwhile()
    {
        using var game = new Game();
        var opened = new List<bool>();
        game.Menu.OpenChanged += opened.Add;
        game.Menu.Open(SettingsMenu.Display);
        game.Step();

        void Tap(string button)
        {
            game.Step($"pad {button} down");
            Assert.False(game.Input.Action("Jump").Held);
            game.Step($"pad {button} up");
        }
        Assert.Same(game.Button(SettingsMenu.Display), game.Gui.Focused);
        for (var page = 0; page < 3; page++) Tap("DPadRight");
        Tap("A");
        Assert.Equal(SettingsMenu.Accessibility, game.Menu.Shown);
        // Down to the first switch of the page.
        for (var presses = 0; game.Gui.Focused is not Toggle && presses < 10; presses++) Tap("DPadDown");
        Tap("A");
        Assert.True(game.Options.HighContrast);

        game.Step("pad B down");
        Assert.False(game.Menu.IsOpen);
        // The button that closed the menu must come up before it plays.
        game.Step("pad A down;pad B up");
        Assert.False(game.Input.Action("Jump").Held);
        game.Step("pad A up");
        game.Step("pad A down");
        Assert.True(game.Input.Action("Jump").Pressed);
        Assert.Equal([true, false], opened);
    }

    [Fact]
    public void The_keyboard_moves_the_focus_and_changes_values_and_escape_closes()
    {
        using var game = new Game();
        game.Menu.Open(SettingsMenu.Accessibility);
        game.Step();
        for (var presses = 0; game.Gui.Focused is not Slider && presses < 20; presses++) game.Press(GuiKey.Down);
        Assert.Same(game.Control<Slider>("accessibility.cameraShake"), game.Gui.Focused);
        game.Press(GuiKey.Left, GuiKey.Left);
        Assert.Equal(0.9f, game.Options.CameraShake, 3);
        game.Press(GuiKey.Cancel);
        Assert.False(game.Menu.IsOpen);
    }

    [Theory]
    [InlineData("Swap them", "Key/E", "Key/Space")]
    [InlineData("Use it for both", "Key/E", "Key/E")]
    [InlineData("Cancel", "Key/Space", "Key/E")]
    public void A_control_in_use_asks_what_to_do(string answer, string jump, string use)
    {
        using var game = new Game();
        game.Menu.Open(SettingsMenu.Controls);
        game.Step();
        game.Click(game.Binding("controls.bind.Jump"));
        game.Step("key E down");
        game.Step("key E up");
        Assert.Contains("Use", game.Gui.Modals[^1].Title.Text);
        game.Click(game.Button(answer));
        Assert.Equal((jump, use), (game.Input.Action("Jump").Bindings[0].Path, game.Input.Action("Use").Bindings[0].Path));
        Assert.True(game.Menu.IsOpen);
        Assert.Single(game.Gui.Modals);
    }

    [Fact]
    public void Waiting_for_a_control_ends_by_itself_and_takes_a_part_of_a_direction_or_a_new_gamepad_button()
    {
        using var game = new Game();
        game.Menu.Open(SettingsMenu.Controls);
        game.Step();
        game.Click(game.Binding("controls.bind.Use", pad: true));
        Assert.Equal(2, game.Gui.Modals.Count);
        game.Step(seconds: 11);
        Assert.Single(game.Gui.Modals);
        Assert.Single(game.Input.Action("Use").Bindings);

        game.Click(game.Binding("controls.bind.Use", pad: true));
        // The key that a rebind takes must not also close the menu or press a button of it.
        game.Step("pad B down", new GuiInput().Key(GuiKey.Cancel));
        game.Step("pad B up");
        Assert.True(game.Menu.IsOpen);
        Assert.Equal("Pad/B", game.Input.Action("Use").Bindings[1].Path);

        game.Click(game.Binding("controls.bind.Move.up"));
        game.Step("key Up down");
        game.Step("key Up up");
        Assert.Equal("Key/Up", game.Input.Action("Move").Bindings[0].Up);
        game.Click(game.Button("Reset page"));
        Assert.Equal("Key/W", game.Input.Action("Move").Bindings[0].Up);
        Assert.Single(game.Input.Action("Use").Bindings);
    }

    [Fact]
    public void Only_actions_with_the_roles_show_sensitivity_and_toggles_and_a_game_hides_actions()
    {
        using var plain = new Game(actions: new([new("Game", true, [new("Jump", InputActionType.Button, [new("Key/Space")])])]));
        plain.Menu.Open(SettingsMenu.Controls);
        plain.Step();
        Assert.False(plain.Menu.Find("controls.mouseSensitivity")!.Visible);
        Assert.False(plain.Menu.Find("controls.toggleHolds")!.Visible);

        using var game = new Game();
        game.Menu.HiddenActions.Add("Use");
        game.Menu.Open(SettingsMenu.Controls);
        game.Step();
        Assert.True(game.Menu.Find("controls.mouseSensitivity")!.Visible);
        Assert.True(game.Menu.Find("controls.toggleHolds")!.Visible);
        Assert.Null(game.Menu.Find("controls.bind.Use"));
        Assert.NotNull(game.Menu.Find("controls.bind.Move.left"));
        // The movement of the mouse is not something to press.
        Assert.False(game.Binding("controls.bind.Look").Enabled);
    }

    /// <summary>The example of a game that adds to the menu: a subtitles switch and a page of its own.</summary>
    private static void AddRows(SettingsMenu menu, List<string> log)
    {
        menu.Section(SettingsMenu.Accessibility).AddToggle("subtitles", "Subtitles", value: true).Changed += on => log.Add($"subtitles {on}");
        var gameplay = menu.Section("Gameplay");
        gameplay.AddChoice("difficulty", "Difficulty", ["Easy", "Normal", "Hard"], value: 1);
        gameplay.AddSlider("fov", "Field of view", 60, 110, 75, step: 5).Format = value => $"{value}°";
        gameplay.AddButton("credits", "Credits", "Show", () => log.Add("credits"));
    }

    [Fact]
    public void A_game_adds_rows_whose_values_any_scene_reads_and_the_next_start_keeps()
    {
        var log = new List<string>();
        using var game = new Game();
        AddRows(game.Menu, log);
        Assert.True(game.Menu.Get("subtitles", true));
        game.Menu.Open(SettingsMenu.Accessibility);
        game.Step();
        game.Click(game.Control<Toggle>("subtitles"));
        game.Click(game.Button("Gameplay"));
        game.Click(game.Control<Button>("credits"));
        ((SettingsRow<int>)game.Menu.Find("difficulty")!).Value = 2;
        ((SettingsRow<float>)game.Menu.Find("fov")!).Value = 90;
        Assert.Equal(["subtitles False", "credits"], log);
        Assert.Equal(90, game.Control<Slider>("fov").Value);

        using var next = new Game(game.Settings);
        Assert.Equal((false, 2, 90f), (next.Menu.Get("subtitles", true), next.Menu.Get("difficulty", 1), next.Menu.Get("fov", 75f)));
        AddRows(next.Menu, log);
        AddRows(next.Menu, log);
        Assert.Equal(3, next.Menu.Section("Gameplay").Rows.Count);
        next.Menu.Section("Gameplay").Reset();
        Assert.Equal(1, next.Menu.Get("difficulty", 1));

        Assert.True(next.Menu.Section(SettingsMenu.Display).Remove("display.quality"));
        next.Menu.RemoveSection(SettingsMenu.Audio);
        next.Menu.Open();
        next.Step();
        Assert.Null(next.Menu.Find("display.quality"));
        Assert.Equal([SettingsMenu.Display, SettingsMenu.Controls, SettingsMenu.Accessibility, SettingsMenu.Language, "Gameplay"], next.Menu.Sections.Select(section => section.Name));
    }

    [Fact]
    public void Rows_that_do_nothing_say_why_and_a_browser_has_more_of_them()
    {
        static IEnumerable<string?> Reasons(Game game) => new[] { "display.resolution", "display.monitor", "display.vsync", "display.frameRateCap" }
            .Select(key => game.Menu.Find(key)!.Unavailable?.Invoke());

        using var desktop = new Game();
        Assert.Equal((string?[])[null, "Only one monitor is connected", null, null], Reasons(desktop));
        desktop.Window.Mode = WindowMode.Borderless;
        Assert.StartsWith("Borderless", Reasons(desktop).First());

        using var browser = new Game(browser: true);
        Assert.Equal((string?[])["The game fills its page in the browser", "The browser decides the monitor", "Always on in the browser", null], Reasons(browser));
        browser.Menu.Open(SettingsMenu.Display);
        browser.Step();
        Assert.NotNull(browser.Menu.Find("accessibility.motionBlur")!.Unavailable);
        Assert.False(browser.Control<Toggle>("display.vsync").IsEnabled);
        Assert.Equal(["In the page", "Fullscreen"], browser.Control<Select>("display.mode").Options);
    }

    [Fact]
    public void Text_size_and_contrast_change_the_open_menu_and_it_stays_inside_a_small_window()
    {
        using var game = new Game();
        Dialog? built = null;
        game.Menu.Built += dialog => built = dialog;
        game.Menu.Open(SettingsMenu.Accessibility);
        game.Step();
        var height = game.Button("Close").Bounds.Height;
        game.Options.TextScale = 2;
        game.Options.HighContrast = true;
        game.Step();
        Assert.Equal(height * 2, game.Button("Close").Bounds.Height, 1);
        Assert.Equal(new Vector4(0, 0, 0, 1), game.Gui.ActiveTheme.Panel);
        Assert.NotNull(built);
        game.Step();
        Assert.True(built.Bounds.Height <= Screen.Y && built.Bounds.Y >= 0, $"{built.Bounds}");
    }

    [Fact]
    public void A_direction_that_gives_its_key_away_keeps_its_row()
    {
        using var game = new Game();
        game.Menu.Open(SettingsMenu.Controls);
        game.Step();
        // Nothing was on the pad, so there is nothing to give back for the control taken.
        game.Input.Bind("Jump", 0, null);
        game.Step();
        game.Click(game.Binding("controls.bind.Jump"));
        game.Step("key W down");
        game.Step("key W up");
        game.Click(game.Button("Swap them"));
        Assert.Equal("Key/W", game.Input.Action("Jump").Bindings[0].Path);
        Assert.NotNull(game.Menu.Find("controls.bind.Move.up"));
        Assert.Equal("-", game.Binding("controls.bind.Move.up").Text);

        game.Click(game.Binding("controls.bind.Move.up"));
        game.Step("key Up down");
        game.Step("key Up up");
        Assert.Equal("Key/Up", game.Input.Action("Move").Bindings[0].Up);
    }

    [Fact]
    public void Scenes_that_ended_leave_nothing_on_the_options()
    {
        var options = new PlayerOptions();
        var menu = Session(options);
        for (var i = 0; i < 3 && menu.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Assert.False(menu.IsAlive);
        GC.KeepAlive(options);

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static WeakReference Session(PlayerOptions options)
        {
            var saves = new SaveGames(new FileSaveStorage(Path.Combine(Path.GetTempPath(), "vultured-menu-tests")));
            var scripts = new ScriptAssembly(Type.EmptyTypes);
            using var runtime = new SceneRuntime(null!, new Scene(), null, new() { Saves = new(saves), Options = options }, isolatedWidgets: true, scripts);
            return new(runtime.App.SettingsMenu);
        }
    }

    [Fact]
    public void The_quality_row_offers_the_games_tiers_and_the_target_waits_for_the_automatic_mode()
    {
        using var game = new Game(browser: true, defaults: new() { Quality = "medium" });
        game.Menu.Open(SettingsMenu.Display);
        game.Step();
        var quality = game.Control<Select>("display.quality");
        Assert.Equal(["Low", "Medium", "High", "Ultra"], quality.Options);
        Assert.Equal(1, quality.SelectedIndex);
        ((SettingsRow<int>)game.Menu.Find("display.quality")!).Value = 0;
        Assert.Equal("Low", game.Options.Quality);

        var target = (SettingsRow<int>)game.Menu.Find("display.targetFrameRate")!;
        Assert.NotNull(target.Unavailable!());
        ((SettingsRow<bool>)game.Menu.Find("display.autoQuality")!).Value = true;
        Assert.Null(target.Unavailable!());
        target.Value = 0;
        Assert.Equal((true, 30), (game.Options.AutoQuality, game.Options.TargetFrameRate));

        // A game with tiers of its own offers those.
        game.Options.Graphics.Tiers = [new("Handheld") { ResolutionScale = 0.5f }, new("Docked")];
        game.Step();
        Assert.Equal(["Handheld", "Docked"], game.Control<Select>("display.quality").Options);
    }
}
