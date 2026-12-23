using System.Numerics;
using System.Runtime.InteropServices.JavaScript;

namespace Vultured.Web;

/// <summary>
/// <c>App.Window</c> in the browser: the canvas, the page's title and the browser's fullscreen, which only a click or a key
/// press can start. The page keeps the wish until then and says when fullscreen starts and ends.
/// </summary>
internal sealed partial class BrowserWindow : IWindowBackend
{
    private readonly Display[] _displays;
    private bool _fullscreen;

    internal BrowserWindow(string title)
    {
        Request = new() { Title = title };
        var sizes = Measure();
        var screen = new Resolution(sizes[2], sizes[3]);
        _displays = [new(0, "Browser", screen, [screen])];
    }

    /// <summary>Takes the settings the game starts with and the size they give the canvas, before the scripts start.</summary>
    internal void Begin(WindowRequest settings)
    {
        Request = settings;
        var sizes = Measure();
        Size = new(sizes[0], sizes[1]);
    }

    public WindowRequest Request
    {
        get;
        set
        {
            // The page always waits for the display.
            value = value with { VSync = true };
            if (field is { } before && value == before) return;
            field = value;
            Apply(value.Mode != WindowMode.Windowed, value.Resolution.Width, value.Resolution.Height, value.FrameRateCap, value.Title);
        }
    }

    /// <summary>The page entered or left fullscreen. Leaving with Esc is the player's choice, so the wish ends with it.</summary>
    internal void FullscreenChanged(bool active)
    {
        _fullscreen = active;
        if (!active) Request = Request with { Mode = WindowMode.Windowed };
    }

    public WindowMode Mode => _fullscreen ? WindowMode.Borderless : WindowMode.Windowed;
    public Vector2 Size { get; internal set; } = Vector2.One;
    public Display Display => _displays[0];
    public IReadOnlyList<Display> Displays => _displays;
    public void Quit() => Log.Info("App.Window.Quit does nothing in the browser: the player closes the tab.");

    [JSImport("windowApply", "vulturedWeb")]
    private static partial void Apply(bool fullscreen, int width, int height, int frameRateCap, string title);

    /// <summary>The width and height of the canvas, then of the screen, in physical pixels.</summary>
    [JSImport("windowMeasure", "vulturedWeb")]
    private static partial int[] Measure();
}
