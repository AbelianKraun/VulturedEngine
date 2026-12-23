using System.Numerics;
using Silk.NET.Input;

namespace Vultured.Editor;

/// <summary>
/// The input behaviours read during the editor's Play. Keyboards, gamepads and mouse buttons pass through, but the
/// cursor stays with the editor: a behaviour's <see cref="ICursor.CursorMode"/> is a request that reaches the window
/// only while the App view has focus, and <see cref="Dispose"/> gives the window a normal cursor back whatever the
/// behaviours asked for.
/// </summary>
internal sealed class PlayInput(IInputContext window) : IInputContext, ITouchInput
{
    private PlayMouse[] _mice = [];
    private CursorMode _requested = CursorMode.Normal;
    private CursorMode _applied = CursorMode.Normal;

    /// <summary>Whether the App view owns the cursor. A click on the App view gives it focus; a click elsewhere or <see cref="ReleaseCursor"/> takes it away.</summary>
    public bool GameFocused { get; private set; }

    /// <summary>Whether the game holds the window's cursor, hidden and locked to the App view.</summary>
    public bool Captured => _applied is CursorMode.Disabled or CursorMode.Raw;

    /// <summary>A left click: on the App view it gives the game focus, elsewhere it takes focus away. A captured cursor ignores clicks.</summary>
    public void Click(bool onGame)
    {
        if (Captured) return;
        GameFocused = onGame;
        Apply();
    }

    /// <summary>Hands the cursor and focus back to the editor UI. Play keeps running; a click on the App view gives them back to the game.</summary>
    public void ReleaseCursor()
    {
        GameFocused = false;
        Apply();
    }

    /// <summary>Releases the cursor when <paramref name="hotkey"/> went down this frame. The editor reads keys before the game runs, so no behaviour can hide them.</summary>
    public bool ReleaseOnHotkey(EditorShortcut hotkey)
    {
        if (!hotkey.IsPressed()) return false;
        ReleaseCursor();
        return true;
    }

    /// <summary>Stops Play's hold on the window: the cursor goes back to normal whatever the behaviours asked for.</summary>
    public void Dispose()
    {
        GameFocused = false;
        _requested = CursorMode.Normal;
        foreach (var mouse in window.Mice) mouse.Cursor.CursorMode = CursorMode.Normal;
        _applied = CursorMode.Normal;
    }

    private CursorMode Effective => GameFocused ? _requested : CursorMode.Normal;

    private void Request(CursorMode mode)
    {
        _requested = mode;
        Apply();
    }

    private void Apply()
    {
        var mode = Effective;
        if (mode == _applied) return;
        foreach (var mouse in window.Mice) mouse.Cursor.CursorMode = mode;
        _applied = mode;
    }

    /// <summary>Where the game view starts in the window. Scripts read the mouse and the fingers from there, as in the exported player.</summary>
    public Vector2 PointerOrigin { get; set; }

    public nint Handle => window.Handle;
    public IReadOnlyList<IGamepad> Gamepads => window.Gamepads;
    public IReadOnlyList<IJoystick> Joysticks => window.Joysticks;
    public IReadOnlyList<IKeyboard> Keyboards => window.Keyboards;
    public IReadOnlyList<IMouse> Mice
    {
        get
        {
            var devices = window.Mice;
            var current = _mice.Length == devices.Count;
            for (var index = 0; current && index < devices.Count; index++) current = _mice[index].Device == devices[index];
            if (!current) _mice = [.. devices.Select(device => new PlayMouse(this, device))];
            return _mice;
        }
    }
    bool ITouchInput.HasTouch => window is ITouchInput { HasTouch: true };
    event Action<int, TouchPhase, Vector2>? ITouchInput.Touched
    {
        add
        {
            if (_touched is null && window is ITouchInput touch) touch.Touched += ForwardTouch;
            _touched += value;
        }
        remove
        {
            _touched -= value;
            if (_touched is null && window is ITouchInput touch) touch.Touched -= ForwardTouch;
        }
    }
    private Action<int, TouchPhase, Vector2>? _touched;
    private void ForwardTouch(int finger, TouchPhase phase, Vector2 position) => _touched?.Invoke(finger, phase, position - PointerOrigin);
    public IReadOnlyList<IInputDevice> OtherDevices => window.OtherDevices;
    public event Action<IInputDevice, bool>? ConnectionChanged
    {
        add => window.ConnectionChanged += value;
        remove => window.ConnectionChanged -= value;
    }

    private sealed class PlayMouse(PlayInput owner, IMouse mouse) : IMouse
    {
        public IMouse Device => mouse;
        public ICursor Cursor { get; } = new PlayCursor(owner, mouse.Cursor);
        public bool IsButtonPressed(MouseButton button) => mouse.IsButtonPressed(button);
        public Vector2 Position { get => mouse.Position - owner.PointerOrigin; set => mouse.Position = value + owner.PointerOrigin; }
        public IReadOnlyList<MouseButton> SupportedButtons => mouse.SupportedButtons;
        public IReadOnlyList<ScrollWheel> ScrollWheels => mouse.ScrollWheels;
        public int DoubleClickTime { get => mouse.DoubleClickTime; set => mouse.DoubleClickTime = value; }
        public int DoubleClickRange { get => mouse.DoubleClickRange; set => mouse.DoubleClickRange = value; }
        public string Name => mouse.Name;
        public int Index => mouse.Index;
        public bool IsConnected => mouse.IsConnected;
        public event Action<IMouse, MouseButton>? MouseDown { add => mouse.MouseDown += value; remove => mouse.MouseDown -= value; }
        public event Action<IMouse, MouseButton>? MouseUp { add => mouse.MouseUp += value; remove => mouse.MouseUp -= value; }
        public event Action<IMouse, MouseButton, Vector2>? Click { add => mouse.Click += value; remove => mouse.Click -= value; }
        public event Action<IMouse, MouseButton, Vector2>? DoubleClick { add => mouse.DoubleClick += value; remove => mouse.DoubleClick -= value; }
        public event Action<IMouse, Vector2>? MouseMove { add => mouse.MouseMove += value; remove => mouse.MouseMove -= value; }
        public event Action<IMouse, ScrollWheel>? Scroll { add => mouse.Scroll += value; remove => mouse.Scroll -= value; }
    }

    /// <summary>Reads back the mode the game has now, so a behaviour sees a released cursor as normal.</summary>
    private sealed class PlayCursor(PlayInput owner, ICursor cursor) : ICursor
    {
        public CursorMode CursorMode { get => owner.Effective; set => owner.Request(value); }
        public CursorType Type { get => cursor.Type; set => cursor.Type = value; }
        public StandardCursor StandardCursor { get => cursor.StandardCursor; set => cursor.StandardCursor = value; }
        public bool IsConfined { get => cursor.IsConfined; set => cursor.IsConfined = value; }
        public int HotspotX { get => cursor.HotspotX; set => cursor.HotspotX = value; }
        public int HotspotY { get => cursor.HotspotY; set => cursor.HotspotY = value; }
        public Silk.NET.Core.RawImage Image { get => cursor.Image; set => cursor.Image = value; }
        public bool IsSupported(CursorMode mode) => cursor.IsSupported(mode);
        public bool IsSupported(StandardCursor standard) => cursor.IsSupported(standard);
    }
}
