using System.Numerics;

namespace Vultured.Editor;

/// <summary>
/// <c>App.Window</c> during the editor's Play. Fullscreen fills the editor window with the App view and Quit ends Play. The
/// rest is remembered and reported, because the window, its VSync and its title belong to the editor.
/// </summary>
internal sealed class PlayWindow(WindowRequest opened, GameFullscreen fullscreen, Func<Vector2> size, IWindowBackend editor, Action<string> report) : IWindowBackend
{
    private WindowRequest _request = opened;
    private int? _display;

    /// <summary>The game asked to end.</summary>
    public bool QuitRequested { get; private set; }

    /// <summary>The settings the game starts with. Play starts in the panel also when the exported game would start fullscreen.</summary>
    public void Begin(WindowRequest settings) => _request = settings with { Mode = WindowMode.Windowed };

    public WindowRequest Request
    {
        // F11 and Stop change the view too.
        get => _request = _request with { Mode = Mode };
        set
        {
            var before = Request;
            _request = value;
            if (value.Mode != before.Mode) fullscreen.Set(value.Mode != WindowMode.Windowed);
            if (value.Display >= 0) _display = value.Display;
            var changes = new List<string>();
            if (value.Resolution != before.Resolution) changes.Add($"a resolution of {value.Resolution}");
            if (value.Display != before.Display && value.Display >= 0) changes.Add($"display {value.Display}");
            if (value.VSync != before.VSync) changes.Add(value.VSync ? "VSync on" : "VSync off");
            if (value.FrameRateCap != before.FrameRateCap)
                changes.Add(value.FrameRateCap > 0 ? $"at most {value.FrameRateCap} frames per second" : "no frame-rate limit");
            if (value.MinimumSize != before.MinimumSize) changes.Add($"a window of at least {value.MinimumSize}");
            if (value.Title != before.Title) changes.Add($"the title \"{value.Title}\"");
            if (changes.Count > 0) report($"The game asked for {string.Join(", ", changes)}. This applies in the exported player.");
        }
    }

    public WindowMode Mode => !fullscreen.Active ? WindowMode.Windowed
        : _request.Mode == WindowMode.Windowed ? WindowMode.Borderless : _request.Mode;
    public Vector2 Size => size();
    public Display Display => _display is { } chosen && chosen < Displays.Count ? Displays[chosen] : editor.Display;
    public IReadOnlyList<Display> Displays => editor.Displays;
    public void Quit() => QuitRequested = true;
}
