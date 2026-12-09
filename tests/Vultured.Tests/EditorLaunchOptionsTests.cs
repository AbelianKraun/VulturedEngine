using Vultured.Editor;

namespace Vultured.Tests;

public class EditorLaunchOptionsTests
{
    private static ApplicationOptions Editor(params (string Flag, string? Value)[] flags) =>
        LaunchOptions.Create("Editor", flags.ToDictionary(flag => flag.Flag, flag => flag.Value), new ProjectWindow(), maximized: true);

    [Fact]
    public void The_editor_opens_maximized_with_its_project_size_as_the_restored_size()
    {
        var options = Editor();
        Assert.True(options.Maximized);
        Assert.Equal((1440, 880), (options.Width, options.Height));
    }

    [Fact]
    public void An_automated_run_or_an_explicit_size_keeps_the_requested_size()
    {
        var sized = Editor(("--size", "1600x900"));
        Assert.False(sized.Maximized);
        Assert.Equal((1600, 900), (sized.Width, sized.Height));
        Assert.False(Editor(("--frames", "30")).Maximized);
    }

    [Fact]
    public void The_launcher_keeps_its_own_size()
    {
        var launcher = LaunchOptions.Create("Projects", new Dictionary<string, string?>(), new ProjectWindow(1100, 680, 1));
        Assert.False(launcher.Maximized);
        Assert.Equal((1100, 680), (launcher.Width, launcher.Height));
    }

    [Fact]
    public void A_capture_folder_records_every_frame_of_a_deterministic_run_as_numbered_pngs()
    {
        var folder = Path.Combine(Path.GetTempPath(), "frames");
        var options = Editor(("--frames", "120"), ("--capture-dir", folder));
        Assert.True(options.Deterministic);
        Assert.Equal(Path.GetFullPath(folder), options.CaptureDirectory);
        Assert.Equal(Path.Combine(folder, "frame-00001.png"), Application.CaptureFramePath(folder, 1));
        Assert.Equal(Path.Combine(folder, "frame-00120.png"), Application.CaptureFramePath(folder, 120));
    }
}
