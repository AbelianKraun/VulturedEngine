using System.Numerics;
using Vultured.Ui;

namespace Vultured;

/// <summary>Everything a game can ask of its window.</summary>
internal sealed record WindowRequest
{
    /// <summary>The value of <see cref="Display"/> that leaves the window on the display it is on.</summary>
    public const int CurrentDisplay = -1;

    public WindowMode Mode { get; init; }
    /// <summary>The size of the window and the mode of an exclusive display. In the browser, <c>default</c> fills the page.</summary>
    public Resolution Resolution { get; init; }
    public int Display { get; init; } = CurrentDisplay;
    public bool VSync { get; init; } = true;
    public int FrameRateCap { get; init; }
    public Resolution MinimumSize { get; init; }
    public string Title { get; init; } = "";
    public ScreenOrientation Orientation { get; init; }
    public float MaxPixelRatio { get; init; }
}

/// <summary>The window behind <see cref="GameWindow"/>: the desktop's, the editor's App view or the browser's canvas.</summary>
internal interface IWindowBackend
{
    /// <summary>
    /// The last request, updated with what the player does to the window. A new one may wait for the end of the frame, or for
    /// the player in the browser; only what differs from the request in force is applied.
    /// </summary>
    WindowRequest Request { get; set; }
    WindowMode Mode { get; }
    /// <summary>The picture in pixels.</summary>
    Vector2 Size { get; }
    Display Display { get; }
    IReadOnlyList<Display> Displays { get; }
    /// <summary>What notches and system bars cover, in logical units. Only the browser reports any.</summary>
    Thickness SafeArea => default;
    bool IsHandheld => false;
    void Quit();
}

/// <summary>Stands in for a window where there is none, and takes every request as done.</summary>
internal sealed class DetachedWindow : IWindowBackend
{
    public WindowRequest Request { get; set; } = new() { Resolution = new(1280, 720) };
    public WindowMode Mode => Request.Mode;
    public Vector2 Size => new(Request.Resolution.Width, Request.Resolution.Height);
    public Display Display => Displays[0];
    public IReadOnlyList<Display> Displays { get; } = [new(0, "None", new(1280, 720), [new(1280, 720)])];
    public void Quit() { }
}
