using ImGuiNET;
using Silk.NET.Input;
using Vultured.Editor;

namespace Vultured.Tests;

// ImGui keeps one current context per process: tests that create one must not run in parallel.
[Collection("ImGui context")]
public class EditorPlayInputTests
{
    [Fact]
    public void Stopping_play_gives_the_cursor_back_whatever_the_game_asked()
    {
        var window = new ScriptedInput("");
        var play = new PlayInput(window);
        play.Click(onGame: true);
        play.Mice[0].Cursor.CursorMode = CursorMode.Raw;
        Assert.Equal(CursorMode.Raw, window.Mice[0].Cursor.CursorMode);

        play.Dispose();

        Assert.Equal(CursorMode.Normal, window.Mice[0].Cursor.CursorMode);
    }

    [Fact]
    public void The_game_cannot_capture_the_cursor_before_the_app_view_has_focus()
    {
        var window = new ScriptedInput("");
        var play = new PlayInput(window);

        play.Mice[0].Cursor.CursorMode = CursorMode.Raw;

        Assert.Equal(CursorMode.Normal, window.Mice[0].Cursor.CursorMode);
        play.Click(onGame: true);
        Assert.Equal(CursorMode.Raw, window.Mice[0].Cursor.CursorMode);
        Assert.True(play.Captured);
    }

    [Fact]
    public void A_captured_cursor_ignores_clicks_outside_the_app_view()
    {
        var window = new ScriptedInput("");
        var play = new PlayInput(window);
        play.Click(onGame: true);
        play.Mice[0].Cursor.CursorMode = CursorMode.Raw;

        play.Click(onGame: false);

        Assert.True(play.GameFocused);
        Assert.Equal(CursorMode.Raw, window.Mice[0].Cursor.CursorMode);
    }

    [Fact]
    public void The_release_hotkey_frees_the_cursor_even_when_the_game_asks_for_it_every_frame()
    {
        var preferences = new EditorPreferences();
        var release = preferences.Shortcut(EditorCommand.ReleaseCursor);
        Assert.Equal(new EditorShortcut(ImGuiKey.F1, Shift: true), release);
        Assert.DoesNotContain(Enum.GetValues<EditorCommand>(), command =>
            command != EditorCommand.ReleaseCursor && preferences.Shortcut(command) == release);

        var window = new ScriptedInput("");
        var play = new PlayInput(window);
        var cursor = play.Mice[0].Cursor;
        play.Click(onGame: true);
        cursor.CursorMode = CursorMode.Raw;

        var context = ImGui.CreateContext();
        ImGui.SetCurrentContext(context);
        try
        {
            var io = ImGui.GetIO();
            io.DisplaySize = new(800, 600);
            io.Fonts.GetTexDataAsRGBA32(out IntPtr _, out _, out _);
            io.AddKeyEvent(ImGuiKey.ModShift, true);
            io.AddKeyEvent(ImGuiKey.LeftShift, true);
            io.AddKeyEvent(ImGuiKey.F1, true);
            ImGui.NewFrame();
            Assert.True(play.ReleaseOnHotkey(release));
            ImGui.EndFrame();
        }
        finally { ImGui.DestroyContext(context); }

        Assert.Equal(CursorMode.Normal, window.Mice[0].Cursor.CursorMode);
        Assert.False(play.GameFocused);
        cursor.CursorMode = CursorMode.Raw;
        Assert.Equal(CursorMode.Normal, window.Mice[0].Cursor.CursorMode);
        Assert.Equal(CursorMode.Normal, cursor.CursorMode);

        play.Click(onGame: true);
        Assert.Equal(CursorMode.Raw, window.Mice[0].Cursor.CursorMode);
    }

    [Fact]
    public void Fullscreen_toggles_only_while_playing_and_ends_with_play()
    {
        var fullscreen = new GameFullscreen();

        fullscreen.Toggle(playing: false);
        Assert.False(fullscreen.Active);

        fullscreen.Toggle(playing: true);
        Assert.True(fullscreen.Active);
        fullscreen.Sync(playing: true);
        Assert.True(fullscreen.Active);
        fullscreen.Toggle(playing: true);
        Assert.False(fullscreen.Active);

        fullscreen.Toggle(playing: true);
        fullscreen.Sync(playing: false);
        Assert.False(fullscreen.Active);
        // The next Play starts with the normal layout.
        fullscreen.Sync(playing: true);
        Assert.False(fullscreen.Active);
    }

    [Fact]
    public void F11_toggles_fullscreen_everywhere_and_takes_its_key_back_from_older_custom_bindings()
    {
        var preferences = new EditorPreferences();
        Assert.Equal(new EditorShortcut(ImGuiKey.F11), preferences.Shortcut(EditorCommand.GameFullscreen));
        Assert.Equal(CommandScope.Global, EditorCommands.Info(EditorCommand.GameFullscreen).Scope);

        var directory = Directory.CreateTempSubdirectory("vultured-fullscreen-").FullName;
        try
        {
            var path = Path.Combine(directory, EditorPreferences.FileName);
            new EditorPreferences { ShortcutsVersion = 1, Shortcuts = { [EditorCommand.Grid] = new(ImGuiKey.F11) } }.Save(path);

            var read = EditorPreferences.Read(path);

            Assert.Equal(new EditorShortcut(ImGuiKey.F11), read.Shortcut(EditorCommand.GameFullscreen));
            Assert.Equal(new EditorShortcut(ImGuiKey.G), read.Shortcut(EditorCommand.Grid));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
