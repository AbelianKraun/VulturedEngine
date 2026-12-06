using Vultured.Editor;
using ImGuiNET;

namespace Vultured.Tests;

public class EditorWorkspaceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PauseAndStepAdvanceOnlyRequestedSimulationFrames(bool deterministic)
    {
        var clock = new PlayClock(deterministic ? PlayClock.StepSeconds : null);
        Assert.True(clock.Advance(.02f));
        clock.CompleteFrame();
        var total = clock.Time.Total;
        clock.Step();
        clock.TogglePause();

        Assert.False(clock.Advance(.09f));
        Assert.Equal(1, clock.Time.FrameCount);
        Assert.Equal(total, clock.Time.Total);
        clock.Step();
        Assert.True(clock.Advance(.09f));
        Assert.Equal(PlayClock.StepSeconds, clock.Time.Delta);
        clock.CompleteFrame();

        Assert.True(clock.Paused);
        Assert.False(clock.Advance(.09f));
        Assert.Equal(2, clock.Time.FrameCount);
        clock.Step();
        clock.TogglePause();
        Assert.True(clock.Advance(.03f));
        Assert.Equal(deterministic ? PlayClock.StepSeconds : .03f, clock.Time.Delta);
    }

    [Fact]
    public void PreferencesRoundTripAndRejectConflictingShortcuts()
    {
        using var sandbox = new EditorTestDirectory();
        var path = Path.Combine(sandbox.Path, EditorPreferences.FileName);
        var preferences = EditorPreferences.Read(path);
        Assert.True(preferences.AutoCompile);
        Assert.False(preferences.Bind(EditorCommand.Save, preferences.Shortcut(EditorCommand.Copy)));
        Assert.False(preferences.Bind(EditorCommand.Save, new(ImGuiKey.LeftCtrl)));
        var binding = new EditorShortcut(ImGuiKey.W, Ctrl: true, Shift: true);
        Assert.True(preferences.Bind(EditorCommand.Save, binding));
        preferences.Theme = EditorTheme.Ocean;
        preferences.AutoCompile = false;
        preferences.SceneFraction = .64f;
        preferences.ProfilerOpen = true;
        preferences.Save(path);

        var restored = EditorPreferences.Read(path);
        Assert.Equal(binding, restored.Shortcut(EditorCommand.Save));
        Assert.True(binding.Matches(ctrl: true, shift: true, alt: false, super: false));
        Assert.False(binding.Matches(ctrl: true, shift: false, alt: false, super: false));
        Assert.Equal(EditorTheme.Ocean, restored.Theme);
        Assert.Equal(.64f, restored.SceneFraction);
        Assert.False(restored.AutoCompile);
        Assert.True(restored.ProfilerOpen);
    }

    [Theory]
    [InlineData("Charcoal", "Charcoal")]
    [InlineData("Dark", "Dark")]
    [InlineData("Ocean", "Ocean")]
    [InlineData("Forest", "Forest")]
    [InlineData("Amethyst", "Amethyst")]
    [InlineData("Midnight", "Midnight")]
    [InlineData("Light", "Charcoal")]
    [InlineData("Classic", "Charcoal")]
    public void ThemePreferencesLoadAndRoundTrip(string saved, string expected)
    {
        using var sandbox = new EditorTestDirectory();
        var path = Path.Combine(sandbox.Path, EditorPreferences.FileName);
        Assert.Equal(EditorTheme.Charcoal, EditorPreferences.Read(path).Theme);
        Workspace.Write(path, $$"""{"theme":"{{saved}}","hierarchyOpen":false}""");
        var preferences = EditorPreferences.Read(path);
        Assert.Equal(expected, preferences.Theme.ToString());
        preferences.Save(path);
        var restored = EditorPreferences.Read(path);
        Assert.Equal(preferences.Theme, restored.Theme);
        Assert.False(restored.HierarchyOpen);
    }

    [Fact]
    public async Task WatcherCoalescesSavesAndDetectsAtomicReplacement()
    {
        using var sandbox = new EditorTestDirectory();
        var source = Path.Combine(sandbox.Path, "Spin.cs");
        File.WriteAllText(source, "class Spin {}");
        using var watcher = new ScriptChangeWatcher(sandbox.Path, TimeSpan.FromMilliseconds(100));
        Assert.False(watcher.TakeReady());

        Workspace.Write(source, "class Spin { int Field; }");
        Workspace.Write(source, "class Spin { float Field; }");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!watcher.TakeReady()) await Task.Delay(20, timeout.Token);
        Assert.False(watcher.TakeReady());

        File.Delete(source);
        while (!watcher.TakeReady()) await Task.Delay(20, timeout.Token);
    }

    private sealed class EditorTestDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("vultured-editor-tests-").FullName;
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
