namespace Vultured.Editor;

/// <summary>The window of the launcher, the editor or the player, read from the command-line flags.</summary>
internal static class LaunchOptions
{
    /// <summary>
    /// <paramref name="maximized"/> opens the window maximized, unless the run is automated (<c>--frames</c>) or asks for
    /// a <c>--size</c>: those keep the requested size, so screenshots stay the same on every monitor.
    /// </summary>
    internal static ApplicationOptions Create(string title, IReadOnlyDictionary<string, string?> flags, ProjectWindow? window,
        bool maximized = false)
    {
        var frames = flags.GetValueOrDefault("--frames");
        if (frames is not null && (!int.TryParse(frames, out var count) || count <= 0))
            throw new ArgumentException("--frames requires a positive integer.");
        window ??= new();
        var size = flags.GetValueOrDefault("--size");
        if (size is not null)
        {
            if (size.Split('x') is not [var horizontal, var vertical] ||
                !int.TryParse(horizontal, out var width) || !int.TryParse(vertical, out var height) ||
                width <= 0 || height <= 0)
                throw new ArgumentException("--size requires WIDTHxHEIGHT in pixels.");
            window = window with { Width = width, Height = height };
        }
        var script = flags.GetValueOrDefault("--input-script");
        return new ApplicationOptions
        {
            Title = title, Width = window.Width, Height = window.Height, Samples = window.Samples, VSync = window.VSync,
            Maximized = maximized && frames is null && size is null,
            Validation = flags.ContainsKey("--validation"),
            FrameLimit = frames is null ? null : int.Parse(frames),
            Deterministic = frames is not null, ScreenshotPath = flags.GetValueOrDefault("--screenshot"),
            CaptureDirectory = flags.GetValueOrDefault("--capture-dir") is { } capture ? Path.GetFullPath(capture) : null,
            DebugView = flags.GetValueOrDefault("--debug-view") is { } debugView ? DebugViews.Parse(debugView) : null,
            InputScript = script is not null && File.Exists(script) ? File.ReadAllText(script) : script,
        };
    }
}
