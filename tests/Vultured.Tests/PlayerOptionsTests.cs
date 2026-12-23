using System.Numerics;
using System.Text.Json;
using Vultured.Editor;
using Vultured.Player;
using Vultured.Ui;

namespace Vultured.Tests;

/// <summary>App.Options: what the player chooses, what the project gives, and what each value does.</summary>
public sealed class PlayerOptionsTests
{
    private const float Frame = 1f / 60;

    /// <summary>The example of a script that changes the options.</summary>
    private sealed class Comfort : Behaviour
    {
        public override void Start()
        {
            App.Options.CameraShake = 0.25f;
            App.Options.TextScale = 1.5f;
            App.Options.ColorFilter = ColorFilter.Deuteranopia;
        }
    }

    [Fact]
    public void A_behaviour_changes_the_options_and_the_next_start_of_the_game_has_them()
    {
        var folder = Directory.CreateTempSubdirectory("vultured-options-");
        try
        {
            var games = new SaveGames(new FileSaveStorage(folder.FullName));
            using (var runtime = Run(games, out var scene))
            {
                runtime.App.AddBehaviour<Comfort>(scene.Root);
                runtime.Update(new Time());
                Assert.Equal(0.25f, runtime.App.ShakeScale);
                Assert.True(runtime.App.SettingsMenu.Find("accessibility.cameraShake") is SettingsRow<float> { Value: 0.25f });
            }
            games.Close();
            using var next = Run(new(new FileSaveStorage(folder.FullName)), out _);
            Assert.Equal((0.25f, 1.5f, ColorFilter.Deuteranopia), (next.App.Options.CameraShake, next.App.Options.TextScale, next.App.Options.ColorFilter));
            next.App.Options.Reset();
            Assert.False(next.App.Settings.Has("vultured.options"));
        }
        finally { folder.Delete(recursive: true); }

        static SceneRuntime Run(SaveGames games, out Scene scene) =>
            new(null!, scene = new Scene(), null, new() { Saves = new(games) }, isolatedWidgets: true, sharedScripts: null);
    }

    [Fact]
    public void The_players_choice_wins_over_the_projects_and_only_choices_are_kept()
    {
        var saved = new SaveSection([]);
        var options = new PlayerOptions();
        options.Start(new() { MotionBlur = 0.5f, TextScale = 1.25f }, () => saved);
        Assert.Equal((0.5f, 1.25f), (options.MotionBlur, options.TextScale));
        Assert.Empty(saved.Keys);
        options.MotionBlur = 0;

        options.Start(new() { MotionBlur = 0.75f, TextScale = 1.5f }, () => saved);
        Assert.Equal((0f, 1.5f), (options.MotionBlur, options.TextScale));
        options.MotionBlur = 0.75f;
        Assert.Empty(saved.Keys);

        options.TextScale = 9;
        Assert.Equal(2, options.TextScale);
        Assert.Throws<ArgumentOutOfRangeException>(() => options.CameraShake = float.NaN);
        Assert.Throws<ArgumentException>(() => options.Current = new() { MouseSensitivity = 0 });
    }

    [Fact]
    public void Sensitivity_inversion_and_toggled_holds_change_only_the_actions_with_the_role()
    {
        using var devices = new ScriptedInput("");
        var options = new PlayerOptions();
        using var input = new InputActions(devices, new([new("Game", true, [
            new("Look", InputActionType.Vector, [new("Pad/RightStick")]) { Role = InputActionRole.Look },
            new("Aim", InputActionType.Vector, [new("Pad/RightStick")]),
            new("Crouch", InputActionType.Button, [new("Key/C")]) { Role = InputActionRole.Hold },
            new("Fire", InputActionType.Button, [new("Key/C")]),
        ])]), null, new InputHost()) { Options = options };
        void Step(string script) { devices.Run(script); input.Update(Frame); }

        Step("stick 0 right 0 -1");
        var plain = input.Vector("Look");
        Assert.NotEqual(0, plain.Y);
        options.GamepadSensitivity = 2;
        options.InvertLookY = true;
        Step("");
        Assert.Equal(-2 * plain.Y, input.Vector("Look").Y, 3);
        Assert.Equal(plain, input.Vector("Aim"));

        options.ToggleHolds = true;
        Step("key C down");
        Step("key C up");
        Assert.True(input.Action("Crouch").Held);
        Assert.False(input.Action("Fire").Held);
        Step("key C down");
        Assert.True(input.Action("Crouch").Released);
        Step("key C up");
        Assert.False(input.Action("Crouch").Held);
        Assert.Throws<ArgumentException>(() => new InputActionMap([new("Game", true, [new("Jump") { Role = InputActionRole.Look }])]).Validate());
    }

    [Fact]
    public void A_colour_filter_keeps_greys_and_separates_the_colours_the_player_confuses()
    {
        Vector3 red = new(0.5f, 0.05f, 0.05f), green = new(0.05f, 0.3f, 0.05f);
        foreach (var kind in new[] { ColorFilter.Protanopia, ColorFilter.Deuteranopia })
        {
            var shift = ColorFilterShift.Create(kind, 1);
            Assert.True(Vector3.Distance(new(0.4f), shift.Apply(new(0.4f))) < 1e-5f);
            float Apart(Vector3 a, Vector3 b) => Vector3.Distance(ColorFilterShift.Simulate(kind, a), ColorFilterShift.Simulate(kind, b));
            Assert.True(Apart(shift.Apply(red), shift.Apply(green)) > Apart(red, green) * 1.2f, $"{kind}");
        }
        Assert.Equal(default, ColorFilterShift.Create(ColorFilter.Tritanopia, 0));
    }

    [Fact]
    public void Quality_and_motion_blur_lower_what_is_drawn_and_leave_the_scene_alone()
    {
        var options = new PlayerOptions();
        var scene = new SceneRendering { SoftShadowQuality = SoftShadowQuality.High, ScreenSpace = new() { AmbientOcclusion = true } };
        var post = new PostProcessSettings { MotionBlur = true, DepthOfField = true };
        Assert.Same(scene, options.Reduce(scene));
        Assert.Same(post, options.Adjust(post));

        options.MotionBlur = 0.5f;
        Assert.Equal((true, post.ShutterAngle / 2), (options.Adjust(post).MotionBlur, options.Adjust(post).ShutterAngle));
        options.MotionBlur = 0;
        Assert.False(options.Adjust(post).MotionBlur);

        options.Quality = QualityTier.Low;
        var drawn = options.Reduce(scene);
        Assert.Equal((SoftShadowQuality.Low, false), (drawn.SoftShadowQuality, drawn.ScreenSpace.AmbientOcclusion));
        Assert.Equal((SoftShadowQuality.High, true), (scene.SoftShadowQuality, scene.ScreenSpace.AmbientOcclusion));
        Assert.False(options.Adjust(post).DepthOfField);
    }

    [Fact]
    public async Task The_project_settings_hold_the_defaults_and_the_tools_change_them()
    {
        var path = Directory.CreateTempSubdirectory("vultured-project-options-").FullName;
        try
        {
            var project = new Workspace(path);
            project.Initialize("Options", demo: false);
            var tools = new EditorTools(project);
            Task<object> Call(string name, object arguments) => tools.Execute(name, JsonSerializer.SerializeToElement(arguments), CancellationToken.None);

            await Call("project_options_set", new { quality = "medium", textScale = 1.25, toggleHolds = true });
            await Call("project_options_set", new { motionBlur = 0 });
            var options = new Workspace(path).Settings.Options!;
            Assert.Equal((QualityTier.Medium, 1.25f, true, 0f), (options.Quality, options.TextScale, options.ToggleHolds, options.MotionBlur));
            await Assert.ThrowsAnyAsync<ArgumentException>(() => Call("project_options_set", new { textScale = 5 }));
            await Call("project_options_set", new { reset = true });
            Assert.Null(new Workspace(path).Settings.Options);

            var file = "Game" + InputActionMap.Extension;
            await Call("input_map_write", new { asset = file });
            await Call("input_action_set", new { asset = file, action = "Crouch", role = "hold" });
            var map = JsonSerializer.SerializeToElement(await Call("input_map_read", new { asset = file }), Workspace.Json).ToString();
            Assert.Contains("hold", map, StringComparison.OrdinalIgnoreCase);
        }
        finally { Directory.Delete(path, recursive: true); }
    }

    [Fact]
    public void A_settings_button_widget_opens_the_menu()
    {
        var gui = new Gui(new MonospaceMetrics());
        var menu = new SettingsMenu(gui, new(), new GameWindow(null), null, new InputActions(new ScriptedInput(""), null, null, new InputHost()));
        var button = (Button)SceneWidgets.Create(new Node("Settings"), new() { Kind = WidgetKind.SettingsButton }, _ => null, menu);
        gui.Root.Add(button);
        gui.Update(new GuiInput(), new(800, 600), 0);
        gui.Update(new GuiInput().Click(button.Bounds.Center), new(800, 600), 0);
        Assert.True(menu.IsOpen);
    }
}
