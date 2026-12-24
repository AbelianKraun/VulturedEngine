using System.Numerics;
using System.Text.Json;
using Vultured.Editor;
using Vultured.Player;
using Vultured.Ui;

namespace Vultured.Tests;

/// <summary>What games see of a phone: the safe area, fingers in place of a mouse, and the settings of a web export.</summary>
public sealed class PhoneTests
{
    private static readonly Vector2 Screen = new(800, 400);

    /// <summary>A phone's page: the browser turns the screen and moves the safe area.</summary>
    private sealed class Phone : IWindowBackend
    {
        public WindowRequest Request { get; set; } = new();
        public WindowMode Mode => WindowMode.Windowed;
        public Vector2 Size { get; set; } = Screen;
        public Thickness SafeArea { get; set; }
        public bool IsHandheld => true;
        public Display Display { get; } = new(0, "Browser", new(800, 400), []);
        public IReadOnlyList<Display> Displays => [Display];
        public void Quit() { }
    }

    /// <summary>The example of a script that sets a game up for a phone.</summary>
    private sealed class PhoneSetup : Behaviour
    {
        public List<Thickness> Areas { get; } = [];

        public override void Start()
        {
            if (!App.Window.IsHandheld) return;
            App.Window.Orientation = ScreenOrientation.Landscape;
            App.Window.MaxPixelRatio = 1.5f;
            App.Window.Changed += window => Areas.Add(window.SafeArea);
        }
    }

    [Fact]
    public void A_script_sets_the_orientation_and_the_sharpness_and_hears_of_the_safe_area()
    {
        var backend = new Phone();
        var window = new GameWindow(backend, null, null);
        window.Settle();
        var scene = new Scene();
        ScriptSession session = null!;
        var app = new AppServices(null!, scene, null!, () => null!, _ => null, _ => null, _ => null, _ => null, _ => null,
            _ => { }, key => key, () => session, null!, _ => null) { Time = new(), Window = window };
        session = ScriptSession.FromCompiled(scene, null!, app, _ => throw new NotSupportedException());
        var setup = session.Add(scene.Root, new PhoneSetup());
        session.Start();
        window.Update();
        Assert.Equal((ScreenOrientation.Landscape, 1.5f), (backend.Request.Orientation, backend.Request.MaxPixelRatio));
        Assert.Empty(setup.Areas);

        backend.SafeArea = new(47, 0, 47, 21);
        window.Update();
        window.Update();
        Assert.Equal([new(47, 0, 47, 21)], setup.Areas);

        // The settings menu's reset is the player's, and these two are the game's.
        window.Reset();
        Assert.Equal((ScreenOrientation.Landscape, 1.5f), (window.Orientation, window.MaxPixelRatio));
        Assert.Throws<ArgumentOutOfRangeException>(() => window.MaxPixelRatio = float.NaN);
        Assert.Throws<ArgumentOutOfRangeException>(() => window.Orientation = (ScreenOrientation)9);
    }

    [Fact]
    public void A_desktop_window_has_no_safe_area_and_is_not_handheld()
    {
        var window = new GameWindow(null);
        Assert.False(window.IsHandheld);
        Assert.Equal(default, window.SafeArea);
    }

    [Fact]
    public void Widgets_and_dialogs_keep_clear_of_the_safe_area_and_the_canvas_does_not()
    {
        var gui = new Gui(new MonospaceMetrics()) { SafeArea = new(50, 10, 30, 20) };
        var corner = gui.Root.Add(new Button("Fire") { Width = 60, Height = 40, HorizontalAlign = Align.End, VerticalAlign = Align.End });
        gui.Update(new GuiInput(), Screen, 0);
        Assert.Equal(new Rect(800 - 30 - 60, 400 - 20 - 40, 60, 40), corner.Bounds);
        Assert.Equal(Screen, gui.ScreenSize);

        gui.SafeArea = default;
        gui.Update(new GuiInput(), Screen, 0);
        Assert.Equal(new Rect(740, 360, 60, 40), corner.Bounds);
    }

    [Fact]
    public void The_settings_menu_fits_beside_the_notch_of_a_small_phone()
    {
        var gui = new Gui(new MonospaceMetrics()) { SafeArea = new(50, 0, 50, 21) };
        var menu = new SettingsMenu(gui, new(), new GameWindow(null), null, new InputActions(new ScriptedInput(""), null, null, new InputHost()));
        menu.Open();
        gui.Update(new GuiInput(), new(640, 330), 0);
        var dialogs = Inside(gui.Modals[^1]).OfType<Dialog>().ToArray();
        Assert.NotEmpty(dialogs);
        Assert.All(dialogs, dialog => Assert.True(dialog.Bounds.X >= 50 && dialog.Bounds.X + dialog.Bounds.Width <= 590
            && dialog.Bounds.Y >= 0 && dialog.Bounds.Y + dialog.Bounds.Height <= 309, $"{dialog.Bounds}"));

        static IEnumerable<Widget> Inside(Widget widget) => widget is Container container
            ? container.Children.SelectMany(Inside).Prepend(widget) : [widget];
    }

    [Fact]
    public void A_finger_drags_a_scroll_view_and_does_not_press_what_it_came_down_on()
    {
        var pressed = 0;
        var scroll = new ScrollView { Width = 200, Height = 100, HorizontalAlign = Align.Start, VerticalAlign = Align.Start };
        var list = scroll.Add(new Stack { Spacing = 0 });
        for (var i = 0; i < 10; i++) list.Add(new Button($"B{i}") { Height = 50 }).Clicked += () => pressed++;
        var gui = new Gui(new MonospaceMetrics()) { PointerIsFinger = true };
        gui.Root.Add(scroll);
        gui.Update(new GuiInput(), Screen, 0);

        gui.Update(new GuiInput().PointerMove(new(50, 80)).PointerDown(new(50, 80)).PointerMove(new(52, 74)), Screen, 0);
        Assert.Equal(0, scroll.Offset);
        gui.Update(new GuiInput().PointerMove(new(50, 40)), Screen, 0);
        Assert.Equal(40, scroll.Offset);
        gui.Update(new GuiInput().PointerMove(new(50, 20)).PointerUp(new(50, 20)), Screen, 0);
        Assert.Equal((60, 0), (scroll.Offset, pressed));

        // A tap still presses, and a mouse still drags nothing.
        gui.Update(new GuiInput().Click(new(50, 60)), Screen, 0);
        Assert.Equal((60, 1), (scroll.Offset, pressed));
        gui.PointerIsFinger = false;
        gui.Update(new GuiInput().PointerDown(new(50, 80)).PointerMove(new(50, 20)).PointerUp(new(50, 20)), Screen, 0);
        Assert.Equal(60, scroll.Offset);
    }

    [Fact]
    public void A_dragged_finger_looks_around_where_the_map_only_knows_the_mouse()
    {
        using var devices = new ScriptedInput("");
        using var input = new InputActions(devices, new([new("Game", true, [
            new("Look", InputActionType.Vector, [new("Mouse/Delta", Scale: 0.5f)]) { Role = InputActionRole.Look },
            new("Turn", InputActionType.Axis, [new("Mouse/DeltaX")]) { Role = InputActionRole.Look },
            new("Own", InputActionType.Vector, [new("Mouse/Delta"), new("Touch/Stick:Look")]) { Role = InputActionRole.Look },
            new("Aim", InputActionType.Vector, [new("Mouse/Delta")]),
        ])]));
        input.Update(0.02f);
        devices.Run("touch 1 down 300 300");
        input.Update(0.02f);
        devices.Run("touch 1 move 320 290");
        input.Update(0.02f);
        Assert.Equal(new Vector2(10, 5), input.Vector("Look"));
        Assert.Equal(20, input.Action("Turn").Value);
        Assert.Equal(Vector2.Zero, input.Vector("Own"));
        Assert.Equal(Vector2.Zero, input.Vector("Aim"));
        // The extra binding is not one of the player's to change.
        Assert.Single(input.Action("Look").Bindings);
        input.Update(0.02f);
        Assert.Equal(Vector2.Zero, input.Vector("Look"));
    }

    [Fact]
    public void The_mobile_preset_replaces_the_sharpness_and_the_quality_only_where_it_applies()
    {
        var web = new WebSettings(Orientation: ScreenOrientation.Landscape);
        var phone = web.Over(new WindowRequest(), handheld: true, mobile: true);
        Assert.Equal((WindowMode.Borderless, 1.5f, ScreenOrientation.Landscape), (phone.Mode, phone.MaxPixelRatio, phone.Orientation));
        var desktop = web.Over(new WindowRequest(), handheld: false, mobile: false);
        Assert.Equal((WindowMode.Windowed, 2f), (desktop.Mode, desktop.MaxPixelRatio));
        Assert.Equal(WindowMode.Windowed, (web with { FullscreenOnTap = false }).Over(new WindowRequest(), true, true).Mode);

        var project = new PlayerOptionSettings { TextScale = 1.5f };
        Assert.Equal(project, web.Over(project, tiers: null, mobile: false));
        var options = web.Over(project, tiers: null, mobile: true);
        Assert.Equal(("Low", 1.5f), (options.Quality, options.TextScale));
        // A project with tiers of its own and none called Low keeps what it chose.
        Assert.Equal(project, web.Over(project, [new QualityTier("Tiny"), new QualityTier("High")], mobile: true));
    }

    [Theory]
    [InlineData(-1, 1.5f, "Low")]
    [InlineData(2, 20, "Low")]
    [InlineData(2, float.NaN, "Low")]
    [InlineData(2, 1.5f, " ")]
    public void Settings_out_of_range_are_refused(float ratio, float mobileRatio, string quality) =>
        Assert.Throws<ArgumentException>(new WebSettings(ratio) { Mobile = new(MaxPixelRatio: mobileRatio, Quality: quality) }.Validate);

    [Fact]
    public void An_installable_export_has_a_manifest_and_icons_of_its_sizes()
    {
        var folder = Directory.CreateTempSubdirectory("vultured-install-").FullName;
        try
        {
            WebInstall.Write(folder, "Bubble game", "Pop them.", ScreenOrientation.Portrait, icon: null);
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, WebInstall.Manifest)));
            var root = manifest.RootElement;
            Assert.Equal(("Bubble game", "Pop them.", "portrait", "fullscreen"), (root.GetProperty("name").GetString(), root.GetProperty("description").GetString(),
                root.GetProperty("orientation").GetString(), root.GetProperty("display").GetString()));
            Assert.Equal(2, root.GetProperty("icons").GetArrayLength());
            foreach (var icon in root.GetProperty("icons").EnumerateArray())
            {
                var image = StbImageSharp.ImageResult.FromMemory(File.ReadAllBytes(Path.Combine(folder, icon.GetProperty("src").GetString()!)));
                Assert.Equal(icon.GetProperty("sizes").GetString(), $"{image.Width}x{image.Height}");
            }
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
