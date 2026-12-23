using System.Numerics;
using Silk.NET.Input;
using Vultured;

/// <summary>
/// A model of a monitor whose picture is the game's window. F covers the display without a border and X switches the display
/// to an exclusive mode; the same key goes back. Y steps through three window sizes, U moves to the next display, C
/// switches VSync and O caps the frame rate at 30.
/// </summary>
internal sealed class WindowStation : KeyScript
{
    private static readonly Resolution[] Sizes = [new(1280, 720), new(1600, 900), new(960, 540)];

    /// <summary>The model's bezel is this wide and high.</summary>
    private static readonly Vector2 Bezel = new(1.6f, 0.9f);

    /// <summary>The node that stands for the window on the model.</summary>
    public Node? Picture { get; set; }

    public int Changes { get; private set; }
    private Resolution _opened;

    public string Status => $"{App.Window.Mode} {App.Window.Size.X:0} × {App.Window.Size.Y:0} on display {App.Window.Display.Index}, " +
        $"VSync {(App.Window.VSync ? "on" : "off")}, {(App.Window.FrameRateCap is > 0 and var cap ? $"{cap} fps at most" : "no frame cap")}";

    public override void Start()
    {
        _opened = App.Window.Resolution;
        App.Window.Changed += window =>
        {
            Changes++;
            ShowPicture();
            Log.Info($"Window station: change {Changes}, {Status}.");
        };
        ShowPicture();
    }

    public override void Update(Time time)
    {
        var window = App.Window;
        if (Pressed(Key.F)) Toggle(WindowMode.Borderless);
        if (Pressed(Key.X))
        {
            // The mode the desktop already uses, so the monitor does not have to switch.
            if (window.Mode == WindowMode.Windowed) window.Resolution = window.Display.Desktop;
            Toggle(WindowMode.Exclusive);
        }
        if (Pressed(Key.Y) && window.Mode == WindowMode.Windowed)
            window.Resolution = Sizes[(Array.IndexOf(Sizes, window.Resolution) + 1) % Sizes.Length];
        if (Pressed(Key.U)) window.Display = window.Displays[(window.Display.Index + 1) % window.Displays.Count];
        if (Pressed(Key.C)) window.VSync = !window.VSync;
        if (Pressed(Key.O)) window.FrameRateCap = window.FrameRateCap == 0 ? 30 : 0;
    }

    private void Toggle(WindowMode mode)
    {
        if (App.Window.Mode == WindowMode.Exclusive) App.Window.Resolution = _opened;
        App.Window.Mode = App.Window.Mode == WindowMode.Windowed ? mode : WindowMode.Windowed;
    }

    /// <summary>Sizes the picture as the window is to its display.</summary>
    private void ShowPicture()
    {
        if (Picture is null) return;
        // Reference images must not depend on the monitor of the machine that draws them.
        var desktop = App.IsDeterministic ? new Resolution(1920, 1080) : App.Window.Display.Desktop;
        var part = Vector2.Min(Vector2.One, App.Window.Size / new Vector2(desktop.Width, desktop.Height));
        Picture.Transform.Scale = new(Bezel.X * part.X * 0.94f, Bezel.Y * part.Y * 0.94f, 0.02f);
    }

    /// <summary>The Sandbox goes on with its other scenes in the window it had.</summary>
    public override void Stop() => App.Window.Reset();
}
