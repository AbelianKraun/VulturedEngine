using System.Numerics;
using Vultured.Ui;

namespace Vultured;

/// <summary>How the game's window sits on the display.</summary>
public enum WindowMode
{
    /// <summary>A window with a title bar, at <see cref="GameWindow.Resolution"/>.</summary>
    Windowed,
    /// <summary>The whole display at the resolution of the desktop. Switching to another window is immediate.</summary>
    Borderless,
    /// <summary>The whole display, switched to the mode nearest to <see cref="GameWindow.Resolution"/>. The browser uses <see cref="Borderless"/>.</summary>
    Exclusive,
}

/// <summary>How a phone or tablet keeps the picture while the player turns it.</summary>
public enum ScreenOrientation { Any, Landscape, Portrait }

/// <summary>A size, and for a display mode its refresh rate in Hz. A rate of 0 means any.</summary>
public readonly record struct Resolution(int Width, int Height, int RefreshRate = 0)
{
    public override string ToString() => RefreshRate > 0 ? $"{Width} × {Height}, {RefreshRate} Hz" : $"{Width} × {Height}";
}

/// <summary>A monitor: its number from 0 (the primary one), its name, the mode of the desktop and every mode it offers, smallest first.</summary>
public sealed record Display(int Index, string Name, Resolution Desktop, IReadOnlyList<Resolution> Resolutions);

/// <summary>
/// The window of the game, as <c>App.Window</c>, shared by its scenes. Changes take effect together before the next frame;
/// <see cref="Mode"/>, <see cref="Size"/> and <see cref="Display"/> show what is on screen until then. The mode, resolution,
/// display, VSync and frame-rate cap a script sets are kept with the player's settings, and the player starts with them.
/// In the editor's Play they never touch the editor's window. The mouse cursor is on
/// <see cref="Behaviour.Input"/>: <c>Input.Mice[0].Cursor.CursorMode</c>.
/// </summary>
public sealed class GameWindow
{
    /// <summary>The section of the player's settings that holds what the player chose.</summary>
    internal const string SettingsSection = "vultured.window";
    private const int MaxSize = 16384;

    private readonly IWindowBackend _backend;
    private readonly WindowRequest _defaults;
    private readonly Func<SaveSection>? _settings;
    private readonly ScriptEvent<GameWindow> _changed = new();
    private (WindowMode Mode, Vector2 Size, int Display, Thickness SafeArea) _seen;

    /// <param name="backend">Null records the calls and shows them as done, for a scene without a window.</param>
    /// <param name="defaults">What the project asks for; null keeps the window as it is.</param>
    /// <param name="settings">Where the player's choices are kept. Without it they last as long as the window.</param>
    internal GameWindow(IWindowBackend? backend, WindowRequest? defaults = null, Func<SaveSection>? settings = null)
    {
        _backend = backend ?? new DetachedWindow();
        _defaults = defaults ?? _backend.Request;
        _settings = settings;
        Settle();
    }

    /// <summary>Windowed or fullscreen. In the browser fullscreen starts at the player's next click or key press.</summary>
    public WindowMode Mode
    {
        get => _backend.Mode;
        set
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown window mode.");
            _backend.Request = _backend.Request with { Mode = value };
            Save("mode", value);
        }
    }

    /// <summary>
    /// The size of the window when <see cref="WindowMode.Windowed"/>, and the display mode of <see cref="WindowMode.Exclusive"/>.
    /// It follows the player's resizing. In the browser it is the size of the canvas in the page.
    /// </summary>
    public Resolution Resolution
    {
        get => _backend.Request.Resolution is { Width: > 0 } chosen ? chosen : new((int)Size.X, (int)Size.Y);
        set
        {
            if (!IsUsable(value)) throw new ArgumentOutOfRangeException(nameof(value), value, $"A resolution goes from 1 to {MaxSize} pixels.");
            _backend.Request = _backend.Request with { Resolution = value };
            if (_settings?.Invoke().Section(SettingsSection) is not { } saved) return;
            saved.Set("width", value.Width);
            saved.Set("height", value.Height);
            saved.Set("refreshRate", value.RefreshRate);
        }
    }

    /// <summary>The size in pixels of the picture the game draws now.</summary>
    public Vector2 Size => _backend.Size;

    /// <summary>The connected monitors, the primary one first.</summary>
    public IReadOnlyList<Display> Displays => _backend.Displays;

    /// <summary>The monitor that shows the window. Set one of <see cref="Displays"/> to move the window there.</summary>
    public Display Display
    {
        get => _backend.Display;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (!Displays.Any(display => display.Index == value.Index && display.Name == value.Name))
                throw new ArgumentException($"The display '{value.Name}' is not connected.", nameof(value));
            _backend.Request = _backend.Request with { Display = value.Index };
            Save("display", value.Name);
            Save("displayIndex", value.Index);
        }
    }

    /// <summary>Waits for the display before showing a frame. Always on in the browser.</summary>
    public bool VSync
    {
        get => _backend.Request.VSync;
        set
        {
            _backend.Request = _backend.Request with { VSync = value };
            Save("vsync", value);
        }
    }

    /// <summary>The most frames per second, or 0 for no limit.</summary>
    public int FrameRateCap
    {
        get => _backend.Request.FrameRateCap;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _backend.Request = _backend.Request with { FrameRateCap = value };
            Save("frameRateCap", value);
        }
    }

    /// <summary>The text in the title bar, or of the browser's tab. It is not kept with the settings.</summary>
    public string Title
    {
        get => _backend.Request.Title;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            _backend.Request = _backend.Request with { Title = value };
        }
    }

    /// <summary>The smallest size the player can give the window. A width or height of 0 has no minimum. It is not kept with the settings and has no effect in the browser.</summary>
    public Resolution MinimumSize
    {
        get => _backend.Request.MinimumSize;
        set
        {
            if (value is not { Width: >= 0 and <= MaxSize, Height: >= 0 and <= MaxSize })
                throw new ArgumentOutOfRangeException(nameof(value), value, $"A minimum size goes from 0 to {MaxSize} pixels.");
            _backend.Request = _backend.Request with { MinimumSize = value };
        }
    }

    /// <summary>
    /// Whether the game runs on a phone or a tablet, where a finger is the main pointer. False on desktop, also with a touch screen.
    /// </summary>
    public bool IsHandheld => _backend.IsHandheld;

    /// <summary>
    /// How far notches, rounded corners and system bars reach into the picture, in the logical units of <c>App.Canvas</c> and
    /// <c>App.Gui</c>. The GUI already keeps clear of it (<see cref="Gui.SafeArea"/>). Zero on desktop.
    /// </summary>
    public Thickness SafeArea => _backend.SafeArea;

    /// <summary>
    /// How the player has to hold a phone or tablet. Browsers follow only in fullscreen or in an installed game, and iOS not
    /// at all. It is not kept with the settings and has no effect on desktop.
    /// </summary>
    public ScreenOrientation Orientation
    {
        get => _backend.Request.Orientation;
        set
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown orientation.");
            _backend.Request = _backend.Request with { Orientation = value };
        }
    }

    /// <summary>
    /// The most pixels drawn to a logical unit on a sharp screen, or 0 for all it has. Phones have three or more, which cost
    /// far more than they show. It is not kept with the settings and has no effect on desktop.
    /// </summary>
    public float MaxPixelRatio
    {
        get => _backend.Request.MaxPixelRatio;
        set
        {
            if (!(value >= 0 && float.IsFinite(value))) throw new ArgumentOutOfRangeException(nameof(value), value, "A pixel ratio is 0 or more.");
            _backend.Request = _backend.Request with { MaxPixelRatio = value };
        }
    }

    /// <summary>
    /// The mode, the size, the safe area or the display changed, whether a script or the player did it. Raised before the scripts' Update. A
    /// handler that a behaviour adds goes away when the behaviour stops.
    /// </summary>
    public event Action<GameWindow>? Changed { add => _changed.Add(value); remove => _changed.Remove(value); }

    /// <summary>Forgets the player's choices and goes back to the project's window settings.</summary>
    public void Reset()
    {
        _settings?.Invoke().Remove(SettingsSection);
        _backend.Request = _defaults with { Title = Title, MinimumSize = MinimumSize, Orientation = Orientation, MaxPixelRatio = MaxPixelRatio };
    }

    /// <summary>Ends the game after this frame: every script gets Stop. In the editor it stops Play, and in the browser it does nothing.</summary>
    public void Quit() => _backend.Quit();

    /// <summary>The project's window settings with the player's choices on top, for a host that starts the game.</summary>
    internal WindowRequest Saved
    {
        get
        {
            if (_settings?.Invoke() is not { } all || !all.Has(SettingsSection)) return _defaults;
            SaveSection saved;
            try { saved = all.Section(SettingsSection); }
            catch (InvalidOperationException error)
            {
                Log.Warning($"The saved window settings are dropped: {error.Message}");
                all.Remove(SettingsSection);
                return _defaults;
            }
            var resolution = new Resolution(saved.Get("width", 0), saved.Get("height", 0), saved.Get("refreshRate", 0));
            // Windows calls most monitors by the same name, and their numbers change when one is unplugged.
            var (name, index) = (saved.Get("display", ""), saved.Get("displayIndex", 0));
            var named = Displays.Where(display => display.Name == name).ToArray();
            return _defaults with
            {
                Mode = saved.Get("mode", _defaults.Mode),
                Resolution = IsUsable(resolution) ? resolution : _defaults.Resolution,
                Display = (named.FirstOrDefault(display => display.Index == index) ?? named.FirstOrDefault())?.Index ?? _defaults.Display,
                VSync = saved.Get("vsync", _defaults.VSync),
                FrameRateCap = Math.Max(0, saved.Get("frameRateCap", _defaults.FrameRateCap)),
            };
        }
    }

    /// <summary>Raises <see cref="Changed"/> for what happened since the last frame. Once per frame, before the scripts.</summary>
    internal void Update()
    {
        var before = _seen;
        Settle();
        if (_seen != before) _changed.Raise(this);
    }

    /// <summary>Takes the window as it is now for known.</summary>
    internal void Settle() => _seen = (_backend.Mode, _backend.Size, _backend.Display.Index, _backend.SafeArea);

    private static bool IsUsable(Resolution size) =>
        size is { Width: >= 1 and <= MaxSize, Height: >= 1 and <= MaxSize, RefreshRate: >= 0 };

    private void Save<T>(string key, T value) => _settings?.Invoke().Section(SettingsSection).Set(key, value);
}
