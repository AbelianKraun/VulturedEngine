using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Vultured.Editor;
using Vultured.Player;

namespace Vultured.Tests;

/// <summary>App.Window driven by scripts over a window that applies requests between frames, as the desktop's does.</summary>
public sealed class GameWindowTests
{
    private static readonly Display Main = new(0, "Main", new(1920, 1080, 60), [new(1280, 720, 60), new(1920, 1080, 60), new(1920, 1080, 144)]);
    private static readonly Display Side = new(1, "Side", new(2560, 1440, 75), [new(1280, 720, 75), new(2560, 1440, 75)]);

    private sealed class FakeWindow : IWindowBackend
    {
        private WindowRequest _shown = new() { Resolution = new(1280, 720), Title = "Game" };
        public FakeWindow() => Request = _shown;
        public WindowRequest Request { get; set; }
        public WindowMode Mode => _shown.Mode;
        public Display Display { get; private set; } = Main;
        public IReadOnlyList<Display> Displays { get; set; } = [Main, Side];
        public bool Closed { get; private set; }
        public Vector2 Size => _shown.Mode == WindowMode.Borderless ? new(Display.Desktop.Width, Display.Desktop.Height)
            : new(_shown.Resolution.Width, _shown.Resolution.Height);
        public void Quit() => Closed = true;

        public void Flush()
        {
            if (Request.Display >= 0) Display = Displays[Request.Display];
            Request = _shown = Request with { Display = WindowRequest.CurrentDisplay };
        }

        /// <summary>The player drags the border.</summary>
        public void Drag(int width, int height) => Request = _shown = _shown with { Resolution = new(width, height) };
    }

    /// <summary>The example of an options menu: it changes the window from a script and keeps a log of what happened to it.</summary>
    private sealed class OptionsMenu : Behaviour
    {
        public List<string> Seen { get; } = [];
        public Action<GameWindow>? Next { get; set; }

        public override void Start() =>
            App.Window.Changed += window => Seen.Add($"{window.Mode} {window.Size.X}x{window.Size.Y} {window.Display.Name}");

        public override void Update(Time time)
        {
            Next?.Invoke(App.Window);
            Next = null;
        }
    }

    private sealed class Game : IDisposable
    {
        private readonly Scene _scene = new();
        private readonly Time _time = new();
        private readonly ScriptSession _session;
        public FakeWindow Backend { get; } = new();
        public GameWindow Window { get; }
        public OptionsMenu Menu { get; }

        public Game(SaveSection? settings = null, ProjectWindow? project = null)
        {
            Window = new(Backend, project?.Over(Backend.Request), settings is null ? null : () => settings);
            if (project is not null) Backend.Request = Window.Saved;
            Backend.Flush();
            Window.Settle();
            var app = new AppServices(null!, _scene, null!, () => null!, _ => null, _ => null, _ => null, _ => null, _ => null,
                _ => { }, key => key, () => _session!, null!, _ => null) { Time = _time, Window = Window };
            _session = ScriptSession.FromCompiled(_scene, null!, app, _ => throw new NotSupportedException());
            Menu = _session.Add(_scene.Root, new OptionsMenu());
        }

        public void Frame(Action<GameWindow>? script = null)
        {
            Menu.Next = script;
            Backend.Flush();
            _time.Advance(1f / 60);
            Window.Update();
            _session.Update(_time);
        }

        public void StopMenu() => _session.Remove(Menu);
        public void Dispose() => _session.Dispose();
    }

    [Fact]
    public void A_script_changes_the_window_before_the_next_frame_and_hears_about_it_once()
    {
        using var game = new Game();
        game.Frame(window =>
        {
            window.Resolution = new(1600, 900);
            window.Mode = WindowMode.Borderless;
            Assert.Equal(WindowMode.Windowed, window.Mode);
            Assert.Equal(new Vector2(1280, 720), window.Size);
        });
        Assert.Empty(game.Menu.Seen);
        game.Frame();
        game.Frame();
        Assert.Equal(["Borderless 1920x1080 Main"], game.Menu.Seen);

        game.Frame(window => window.Mode = WindowMode.Windowed);
        game.Frame();
        Assert.Equal("Windowed 1600x900 Main", game.Menu.Seen[^1]);
    }

    [Fact]
    public void A_script_picks_a_monitor_from_the_list()
    {
        using var game = new Game();
        game.Frame(window =>
        {
            window.Display = window.Displays[1];
            window.Mode = WindowMode.Borderless;
        });
        game.Frame();
        Assert.Equal(["Borderless 2560x1440 Side"], game.Menu.Seen);
        // A later change must not pull the window back to a display it was asked for earlier.
        game.Frame(window => window.VSync = false);
        game.Frame();
        Assert.Equal(Side, game.Window.Display);
        Assert.Throws<ArgumentException>(() => game.Window.Display = new(2, "Gone", default, []));
    }

    [Fact]
    public void The_player_resizing_the_window_changes_its_resolution_and_raises_the_event()
    {
        using var game = new Game();
        game.Backend.Drag(1000, 600);
        game.Frame();
        Assert.Equal(["Windowed 1000x600 Main"], game.Menu.Seen);
        Assert.Equal(new Resolution(1000, 600), game.Window.Resolution);
    }

    [Fact]
    public void A_stopped_behaviour_hears_nothing_more()
    {
        using var game = new Game();
        game.StopMenu();
        game.Backend.Drag(1000, 600);
        game.Frame();
        Assert.Empty(game.Menu.Seen);
    }

    [Fact]
    public void What_a_script_sets_comes_back_at_the_next_start_over_the_project_settings()
    {
        var settings = new SaveSection([]);
        var project = new ProjectWindow { FrameRateCap = 60, MinimumWidth = 640, MinimumHeight = 360 };
        using (var first = new Game(settings, project))
        {
            Assert.Equal((60, new Resolution(640, 360)), (first.Window.FrameRateCap, first.Window.MinimumSize));
            first.Frame(window =>
            {
                window.Mode = WindowMode.Exclusive;
                window.Resolution = new(2560, 1440, 75);
                window.Display = Side;
                window.VSync = false;
                window.Title = "Chapter 2";
            });
        }

        using var second = new Game(settings, project);
        Assert.Equal(WindowMode.Exclusive, second.Window.Mode);
        Assert.Equal(new Resolution(2560, 1440, 75), second.Window.Resolution);
        Assert.Equal(Side, second.Window.Display);
        Assert.False(second.Window.VSync);
        // Not set by the script, so a later version of the project can still change it.
        Assert.Equal(60, second.Window.FrameRateCap);
        Assert.Equal("Game", second.Window.Title);

        second.Window.Reset();
        second.Frame();
        Assert.Equal(WindowMode.Windowed, second.Window.Mode);
        Assert.Equal(new Resolution(1280, 720), second.Window.Resolution);
        using var third = new Game(settings, project);
        Assert.Equal((WindowMode.Windowed, true), (third.Window.Mode, third.Window.VSync));
    }

    [Fact]
    public void The_chosen_one_of_two_monitors_with_the_same_name_comes_back()
    {
        var settings = new SaveSection([]);
        Display[] twins = [Main with { Name = "Generic PnP Monitor" }, Side with { Name = "Generic PnP Monitor" }];
        var backend = new FakeWindow { Displays = twins };
        new GameWindow(backend, null, () => settings).Display = twins[1];
        Assert.Equal(1, new GameWindow(new FakeWindow { Displays = twins }, null, () => settings).Saved.Display);
        // Plugged in elsewhere, the name still finds it.
        Assert.Equal(0, new GameWindow(new FakeWindow { Displays = [twins[1] with { Index = 0 }] }, null, () => settings).Saved.Display);
    }

    [Fact]
    public void A_minimum_size_can_limit_one_dimension()
    {
        using var game = new Game(new SaveSection([]), new ProjectWindow { MinimumWidth = 640 });
        Assert.Equal(new Resolution(640, 0), game.Window.MinimumSize);
        game.Window.MinimumSize = game.Window.MinimumSize;
        // GLFW on Windows ignores a limit whose other half is "don't care".
        Assert.Equal((640, 0), DesktopWindow.Limits(new(640, 0)));
        Assert.Equal((-1, -1), DesktopWindow.Limits(default));
    }

    [Fact]
    public void Damaged_settings_and_an_unplugged_display_fall_back()
    {
        var settings = new SaveSection([]);
        var saved = settings.Section(GameWindow.SettingsSection);
        saved.Set("mode", "Sideways");
        saved.Set("width", -5);
        saved.Set("height", 720);
        saved.Set("display", "Projector");
        saved.Set("frameRateCap", -30);
        using var game = new Game(settings, new ProjectWindow());
        Assert.Equal((WindowMode.Windowed, new Resolution(1280, 720), Main, 0),
            (game.Window.Mode, game.Window.Resolution, game.Window.Display, game.Window.FrameRateCap));

        settings.Set(GameWindow.SettingsSection, 3);
        // The key held a section; a value there must not stop the game from starting.
        using var other = new Game(settings, new ProjectWindow { Mode = WindowMode.Borderless });
        Assert.Equal(WindowMode.Borderless, other.Window.Mode);
        other.Window.VSync = false;
        Assert.False(other.Window.Saved.VSync);
    }

    [Fact]
    public void Values_no_window_can_have_are_refused()
    {
        using var game = new Game();
        Assert.Throws<ArgumentOutOfRangeException>(() => game.Window.Resolution = new(0, 720));
        Assert.Throws<ArgumentOutOfRangeException>(() => game.Window.FrameRateCap = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => game.Window.Mode = (WindowMode)9);
        Assert.Throws<ArgumentOutOfRangeException>(() => game.Window.MinimumSize = new(-1, 2));
        Assert.Equal(new Resolution(1280, 720), game.Window.Resolution);
    }

    [Fact]
    public void Quit_reaches_the_window()
    {
        using var game = new Game();
        game.Frame(window => window.Quit());
        Assert.True(game.Backend.Closed);
    }

    [Fact]
    public void An_exclusive_resolution_takes_the_nearest_mode_and_the_desktop_rate()
    {
        Assert.Equal(new Resolution(1920, 1080, 60), DesktopWindow.Nearest(Main, new(1900, 1000)));
        Assert.Equal(new Resolution(1920, 1080, 144), DesktopWindow.Nearest(Main, new(1920, 1080, 120)));
        Assert.Equal(new Resolution(1920, 1080, 60), DesktopWindow.Nearest(Main with { Resolutions = [] }, new(800, 600)));
    }

    [Fact]
    public void A_display_that_does_not_answer_while_it_sleeps_does_not_stop_the_game()
    {
        var size = new Resolution(1280, 720);
        var asleep = DesktopWindow.Read(1, "Left", Fails<Resolution>, Fails<Resolution[]>, size, out var answered);
        Assert.False(answered);
        Assert.Equal((1, "Left", size, 0), (asleep.Index, asleep.Name, asleep.Desktop, asleep.Resolutions.Count));
        Assert.Equal(size, DesktopWindow.Nearest(asleep, new(800, 600)));

        var awake = DesktopWindow.Read(1, "Left", () => new(1920, 1080, 60), () => [new(1920, 1080, 60), size, size], size, out answered);
        Assert.True(answered);
        Assert.Equal(new Resolution(1920, 1080, 60), awake.Desktop);
        Assert.Equal([size, new(1920, 1080, 60)], awake.Resolutions);

        // What Windows and GLFW say about a display in that moment.
        static T Fails<T>() => throw new Silk.NET.GLFW.GlfwException("PlatformError: Win32: Failed to query display settings");
    }

    [Fact]
    public void In_the_editor_the_game_fills_the_App_view_and_the_rest_is_reported()
    {
        var fullscreen = new GameFullscreen();
        var reports = new List<string>();
        var editor = new FakeWindow();
        var play = new PlayWindow(new() { Title = "Game", Resolution = new(1440, 880) }, fullscreen, () => new(700, 400), editor, reports.Add);
        var window = new GameWindow(play, new ProjectWindow { Mode = WindowMode.Borderless }.Over(play.Request));
        play.Begin(window.Saved);
        Assert.Equal((WindowMode.Windowed, new Vector2(700, 400)), (window.Mode, window.Size));
        Assert.Empty(reports);

        window.Mode = WindowMode.Exclusive;
        Assert.True(fullscreen.Active);
        Assert.Equal(WindowMode.Exclusive, window.Mode);
        window.Resolution = new(1600, 900);
        Assert.Contains("1600 × 900", Assert.Single(reports));
        Assert.True(fullscreen.Active);

        // F11 in the editor leaves fullscreen, and the next request does not bring it back.
        fullscreen.Set(false);
        window.VSync = false;
        Assert.Equal(WindowMode.Windowed, window.Mode);
        Assert.False(fullscreen.Active);

        window.Quit();
        Assert.True(play.QuitRequested);
        Assert.False(editor.Closed);
        Assert.Equal(new Resolution(1280, 720), editor.Request.Resolution);
    }

    [Fact]
    public void A_late_frame_starts_now_and_is_not_made_up_for()
    {
        Assert.Equal(100, FramePacer.Due(due: 100, now: 95, period: 10));
        Assert.Equal(100, FramePacer.Due(due: 100, now: 104, period: 10));
        Assert.Equal(140, FramePacer.Due(due: 100, now: 140, period: 10));
    }

    [Fact]
    public void A_capped_loop_takes_at_least_its_time()
    {
        using var pacer = new FramePacer();
        var start = Stopwatch.GetTimestamp();
        for (var frame = 0; frame < 11; frame++) pacer.Wait(100);
        // The first frame starts at once and ten more follow 10 ms apart.
        Assert.True(Stopwatch.GetElapsedTime(start) >= TimeSpan.FromMilliseconds(99));
    }

    [Fact]
    public void The_project_keeps_the_window_defaults_and_refuses_impossible_ones()
    {
        var directory = Directory.CreateTempSubdirectory("vultured-window-").FullName;
        try
        {
            var project = new Workspace(directory);
            project.Initialize("Window");
            project.UpdateWindow(window => window with { Mode = WindowMode.Borderless, FrameRateCap = 120, MinimumWidth = 640 });
            var window = new Workspace(directory).Settings.Window!;
            Assert.Equal((WindowMode.Borderless, 120, 640, 0), (window.Mode, window.FrameRateCap, window.MinimumWidth, window.MinimumHeight));
            Assert.Throws<ArgumentException>(() => project.UpdateWindow(current => current with { FrameRateCap = -1 }));
            Assert.Throws<ArgumentException>(() => project.UpdateWindow(current => current with { MinimumWidth = current.Width + 1 }));
            // Projects that keep the defaults do not gain settings.
            Assert.DoesNotContain("frameRateCap", JsonSerializer.Serialize(new ProjectWindow(), Workspace.Json));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
