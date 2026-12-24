using System.Numerics;
using System.Runtime.InteropServices.JavaScript;
using Vultured.Ui;

namespace Vultured.Web;

/// <summary>
/// <c>App.Window</c> in the browser: the canvas, the page's title and the browser's fullscreen, which only a click or a key
/// press can start. The page keeps the wish until then and says when fullscreen starts and ends.
/// </summary>
internal sealed partial class BrowserWindow : IWindowBackend
{
    private readonly Display[] _displays;
    private readonly Gui _gui;
    private bool _fullscreen;

    /// <param name="gui">Keeps clear of the safe area.</param>
    internal BrowserWindow(string title, bool handheld, Gui gui)
    {
        IsHandheld = handheld;
        _gui = gui;
        Request = new() { Title = title };
        var sizes = Measure();
        var screen = new Resolution((int)sizes[2], (int)sizes[3]);
        _displays = [new(0, "Browser", screen, [screen])];
    }

    /// <summary>Takes the settings the game starts with and the size they give the canvas, before the scripts start.</summary>
    internal void Begin(WindowRequest settings)
    {
        Request = settings;
        var sizes = Measure();
        Size = new((float)sizes[0], (float)sizes[1]);
        SafeArea = new((float)sizes[4], (float)sizes[5], (float)sizes[6], (float)sizes[7]);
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
            Apply(value.Mode != WindowMode.Windowed, value.Resolution.Width, value.Resolution.Height, value.FrameRateCap, value.Title,
                value.MaxPixelRatio, value.Orientation switch
                {
                    ScreenOrientation.Landscape => "landscape", ScreenOrientation.Portrait => "portrait", _ => "any",
                });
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
    public Thickness SafeArea
    {
        get;
        internal set
        {
            // The page measures it on every change of size. Only a new one takes the place of what a script gave the GUI.
            if (value != field) _gui.SafeArea = field = value;
        }
    }
    public bool IsHandheld { get; }
    public Display Display => _displays[0];
    public IReadOnlyList<Display> Displays => _displays;
    public void Quit() => Log.Info("App.Window.Quit does nothing in the browser: the player closes the tab.");

    [JSImport("windowApply", "vulturedWeb")]
    private static partial void Apply(bool fullscreen, int width, int height, int frameRateCap, string title,
        float maxPixelRatio, string orientation);

    /// <summary>
    /// The width and height of the canvas, then of the screen, in physical pixels, and the safe area from the left clockwise
    /// in CSS pixels, which are the logical units of the GUI.
    /// </summary>
    [JSImport("windowMeasure", "vulturedWeb")]
    private static partial double[] Measure();
}
