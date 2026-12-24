using System.Numerics;
using Silk.NET.Input;
using Vultured.Ui;

namespace Vultured;

/// <summary>What the player of the game tells <see cref="InputActions"/> about its window and GUI.</summary>
internal sealed record InputHost
{
    /// <summary>The keys belong to something else, such as a text field.</summary>
    public Func<bool>? KeyboardBlocked { get; init; }
    /// <summary>The mouse is over something that uses it. A button held from before keeps working.</summary>
    public Func<bool>? PointerBlocked { get; init; }
    /// <summary>The gamepads work something else, such as a menu.</summary>
    public Func<bool>? GamepadBlocked { get; init; }
    public Gui? Gui { get; init; }
    /// <summary>From the units of the context's mouse to those of the GUI.</summary>
    public Func<Vector2, Vector2>? ToGui { get; init; }
    /// <summary>The World canvases, where a finger does not play the game either.</summary>
    public WorldUi? WorldUi { get; init; }

#if !VULTURED_BROWSER
    public static InputHost Of(Application application) => new()
    {
        KeyboardBlocked = () => application.Gui.WantsKeyboard || application.InputKeyboardBlocked,
        PointerBlocked = () => application.Gui.WantsPointer || application.InputPointerBlocked,
        Gui = application.Gui,
        WorldUi = application.WorldUi,
    };
#endif
}

/// <summary>
/// The state of every device in one frame, which <see cref="InputControl"/> reads. Presses come from events as well as
/// from polling, so a key tapped between two frames still counts for one.
/// </summary>
internal sealed class InputDevices : IDisposable
{
    private const float TapSeconds = 0.3f, TapDistance = 16, SwipeSeconds = 0.6f, SwipeDistance = 48;
    /// <summary>Mouse travel in one frame that counts as using the mouse, so a bumped desk does not change the prompts.</summary>
    private const float MouseActivity = 3;
    /// <summary>The finger the mouse stands for on on-screen controls.</summary>
    private const int MouseFinger = -1;

    private sealed class Finger(int id, Vector2 start)
    {
        public readonly int Id = id;
        public readonly Vector2 Start = start;
        public Vector2 Position = start, Previous = start;
        public float Seconds;
        public bool Fresh = true, Lifted, Reported;
        /// <summary>The on-screen control it came down on, which keeps it wherever it moves.</summary>
        public TouchControl? Control;
        /// <summary>It came down on the GUI, so it makes no gesture.</summary>
        public bool Taken;
    }

    private readonly IInputContext? _context;
    private readonly InputHost _host;
    private readonly List<IKeyboard> _keyboards = [];
    private readonly List<IMouse> _mice = [];
    private readonly HashSet<Key> _tappedKeys = [], _keys = [], _ignoredKeys = [];
    private readonly HashSet<MouseButton> _tappedButtons = [], _buttons = [], _ignoredButtons = [];
    private readonly List<(int Id, TouchPhase Phase, Vector2 Position)> _touchQueue = [];
    private readonly List<Finger> _fingers = [];
    private readonly List<InputTouch> _touches = [];
    private readonly List<TouchControl> _controls = [];
    private readonly List<InputGamepad?> _pads = [];
    private static readonly Key[] AllKeys = [.. Enum.GetValues<Key>().Distinct().Where(key => key != Silk.NET.Input.Key.Unknown)];
    private static readonly MouseButton[] AllButtons = [.. Enum.GetValues<MouseButton>().Distinct().Where(button => button != MouseButton.Unknown)];
    private float _scrolled;
    private Vector2? _mousePosition;
    private CursorMode _cursorMode;
    private float _pinchDistance;
    private bool _touched, _keyboardWasBlocked;
    /// <summary>A menu has the pads, or had them and a button it used is still down.</summary>
    private bool _padsTaken;

    public InputDevices(IInputContext? context, InputHost host)
    {
        _context = context;
        _host = host;
        if (context is null) return;
        foreach (var keyboard in context.Keyboards)
        {
            keyboard.KeyDown += KeyDown;
            _keyboards.Add(keyboard);
        }
        foreach (var mouse in context.Mice)
        {
            mouse.MouseDown += MouseDown;
            mouse.Scroll += Scrolled;
            _mice.Add(mouse);
        }
        if (context is ITouchInput touch) touch.Touched += Touched;
        foreach (var pad in context.Gamepads)
            if (pad.IsConnected) Connect(pad);
    }

    /// <summary>Actions held at a value whatever the devices say, by a test of the game.</summary>
    public Dictionary<string, Vector2> Driven { get; } = new(StringComparer.Ordinal);

    public Vector2 MouseDelta { get; private set; }
    public float Scroll { get; private set; }
    public bool Tapped { get; private set; }
    /// <summary>The direction of a swipe that ended in this frame, Y up, or zero.</summary>
    public Vector2 Swipe { get; private set; }
    /// <summary>How far the only finger off the on-screen controls moved, Y up.</summary>
    public Vector2 Drag { get; private set; }
    /// <summary>How much two fingers moved apart since the last frame, as a share of their distance.</summary>
    public float Pinch { get; private set; }
    public IReadOnlyList<InputTouch> Touches => _touches;
    public bool HasTouch => _touched || _context is ITouchInput { HasTouch: true };
    /// <summary>The kind of device used in this frame, or null when nothing was.</summary>
    public InputDeviceKind? Activity { get; private set; }
    /// <summary>The pad used in this frame, or null.</summary>
    public InputGamepad? LastPad { get; private set; }
    /// <summary>The pads by player; a slot whose pad left is null.</summary>
    public IReadOnlyList<InputGamepad?> Pads => _pads;
    public IMouse? Mouse => _mice.Count > 0 ? _mice[0] : null;

    public bool Key(int? player, Key key) => player is null or 0 && _keys.Contains(key);
    public bool Button(int? player, MouseButton button) => player is null or 0 && _buttons.Contains(button);

    /// <summary>The strongest value of the player's pad, or of every pad when <paramref name="player"/> is null.</summary>
    public Vector2 Pad(int? player, Func<IGamepad, float?, Vector2> read, float? deadZone)
    {
        var best = Vector2.Zero;
        if (_padsTaken) return best;
        for (var index = 0; index < _pads.Count; index++)
            if (_pads[index] is { } pad && (player is null || player == index) && read(pad.Device, deadZone) is var value && value.LengthSquared() > best.LengthSquared())
                best = value;
        return best;
    }

    /// <summary>The value of the on-screen controls called <paramref name="name"/>.</summary>
    public Vector2 OnScreen(int? player, string name)
    {
        if (player is not (null or 0)) return default;
        foreach (var control in _controls)
            if (control.Held && control.Control == name) return control.Value;
        return default;
    }

    /// <summary>Forgets what happened while nobody called <see cref="Update"/>, such as in a paused game.</summary>
    public void Skip()
    {
        _tappedKeys.Clear();
        _tappedButtons.Clear();
        _scrolled = 0;
        _mousePosition = null;
    }

    /// <param name="connected">Receives the pads that appeared since the last frame.</param>
    /// <param name="disconnected">Receives the pads that are gone, whose player numbers are free again.</param>
    public void Update(float seconds, List<InputGamepad> connected, List<InputGamepad> disconnected)
    {
        Activity = null;
        LastPad = null;
        UpdateKeys();
        UpdateTouches(seconds);
        UpdateMouse();
        UpdateGestures();
        UpdatePads(connected, disconnected);
    }

    private void UpdateKeys()
    {
        // The GUI has read this frame's keys already: the Escape that closed a dialog finds the keyboard free here, but is still the dialog's.
        var taken = _host.KeyboardBlocked?.Invoke() == true;
        var blocked = taken || _keyboardWasBlocked;
        _keyboardWasBlocked = taken;
        _keys.Clear();
        foreach (var key in AllKeys)
        {
            var down = _tappedKeys.Contains(key);
            for (var index = 0; !down && index < _keyboards.Count; index++) down = _keyboards[index].IsKeyPressed(key);
            // A key that was down while a text field had the keyboard means nothing to the game until it is pressed again.
            if (!down) _ignoredKeys.Remove(key);
            else if (blocked) _ignoredKeys.Add(key);
            else if (!_ignoredKeys.Contains(key)) _keys.Add(key);
        }
        _tappedKeys.Clear();
        if (_keys.Count > 0) Activity = InputDeviceKind.KeyboardMouse;
    }

    private void UpdateMouse()
    {
        // A page reports the first finger as the mouse too, for the GUI. To the actions it is only a finger.
        var finger = _fingers.Exists(touch => touch.Id != MouseFinger);
        var blocked = finger || _host.PointerBlocked?.Invoke() == true;
        foreach (var button in AllButtons)
        {
            var down = _tappedButtons.Contains(button);
            for (var index = 0; !down && index < _mice.Count; index++) down = _mice[index].IsButtonPressed(button);
            if (!down)
            {
                _ignoredButtons.Remove(button);
                _buttons.Remove(button);
            }
            else if (_buttons.Contains(button) || _ignoredButtons.Contains(button)) { }
            else if (blocked) _ignoredButtons.Add(button);
            else _buttons.Add(button);
        }
        _tappedButtons.Clear();

        MouseDelta = Vector2.Zero;
        if (_mice.Count > 0)
        {
            var position = _mice[0].Position;
            var mode = _mice[0].Cursor.CursorMode;
            // Capturing or releasing the cursor moves it, which is no movement of the player's hand.
            if (_mousePosition is { } last && mode == _cursorMode && !finger) MouseDelta = new(position.X - last.X, last.Y - position.Y);
            (_mousePosition, _cursorMode) = (position, mode);
        }
        Scroll = blocked ? 0 : _scrolled;
        _scrolled = 0;
        if (_buttons.Count > 0 || Scroll != 0 || MouseDelta.Length() > MouseActivity) Activity = InputDeviceKind.KeyboardMouse;
    }

    private void UpdateTouches(float seconds)
    {
        _fingers.RemoveAll(static finger => finger.Lifted && finger.Reported);
        foreach (var finger in _fingers)
        {
            finger.Previous = finger.Position;
            finger.Seconds += seconds;
            finger.Fresh = false;
        }
        FindControls();
        foreach (var (id, phase, raw) in _touchQueue)
        {
            var position = _host.ToGui?.Invoke(raw) ?? raw;
            var finger = _fingers.Find(candidate => candidate.Id == id && !candidate.Lifted);
            if (phase == TouchPhase.Began && finger is null)
            {
                var control = ControlAt(position);
                _fingers.Add(new(id, position) { Control = control, Taken = control is not null || OnGui(position) });
                continue;
            }
            if (finger is null) continue;
            finger.Position = position;
            if (phase == TouchPhase.Ended) finger.Lifted = true;
        }
        _touchQueue.Clear();
        UseMouseAsFinger();

        _touches.Clear();
        foreach (var control in _controls) control.Release();
        foreach (var finger in _fingers)
        {
            // One that came down and left between two frames is held for this frame and ends in the next.
            var ended = finger.Lifted && !finger.Fresh;
            finger.Reported = ended;
            if (finger.Control is { } control && !ended && _controls.Contains(control)) control.Hold(finger.Position);
            if (finger.Id != MouseFinger)
                _touches.Add(new(finger.Id, finger.Position, finger.Start, finger.Position - finger.Previous,
                    ended ? TouchPhase.Ended : finger.Fresh ? TouchPhase.Began : TouchPhase.Moved, finger.Seconds));
        }
        if (_touches.Count > 0) Activity = InputDeviceKind.Touch;
    }

    /// <summary>The left mouse button works the on-screen controls, so they can be tried without a touch screen.</summary>
    private void UseMouseAsFinger()
    {
        if (_mice.Count == 0) return;
        var down = _tappedButtons.Contains(MouseButton.Left) || _mice[0].IsButtonPressed(MouseButton.Left);
        var position = _host.ToGui?.Invoke(_mice[0].Position) ?? _mice[0].Position;
        if (_fingers.Find(static finger => finger.Id == MouseFinger && !finger.Lifted) is { } held)
        {
            held.Position = position;
            held.Lifted = !down;
        }
        else if (down && _fingers.Count == 0 && !_buttons.Contains(MouseButton.Left) && !_ignoredButtons.Contains(MouseButton.Left)
            && ControlAt(position) is { } control)
        {
            _fingers.Add(new(MouseFinger, position) { Control = control, Taken = true });
            _ignoredButtons.Add(MouseButton.Left);
        }
    }

    private void UpdateGestures()
    {
        (Tapped, Swipe, Drag, Pinch) = (false, default, default, 0);
        Finger? first = null, second = null;
        var free = 0;
        foreach (var finger in _fingers)
        {
            if (finger.Taken) continue;
            free++;
            if (first is null) first = finger;
            else second ??= finger;
            if (!finger.Reported) continue;
            var travel = finger.Position - finger.Start;
            if (finger.Seconds <= TapSeconds && travel.Length() <= TapDistance) Tapped = true;
            else if (finger.Seconds <= SwipeSeconds && travel.Length() >= SwipeDistance)
                Swipe = MathF.Abs(travel.X) > MathF.Abs(travel.Y) ? new(MathF.Sign(travel.X), 0) : new(0, -MathF.Sign(travel.Y));
        }
        if (free == 1) Drag = new(first!.Position.X - first.Previous.X, first.Previous.Y - first.Position.Y);
        var distance = free == 2 ? Vector2.Distance(first!.Position, second!.Position) : 0;
        if (distance > 1 && _pinchDistance > 1) Pinch = distance / _pinchDistance - 1;
        _pinchDistance = distance;
    }

    private void UpdatePads(List<InputGamepad> connected, List<InputGamepad> disconnected)
    {
        for (var index = 0; index < _pads.Count; index++)
        {
            if (_pads[index] is not { } pad || pad.IsConnected && IsPresent(pad.Device)) continue;
            _pads[index] = null;
            disconnected.Add(pad);
        }
        if (_context is not null)
            for (var index = 0; index < _context.Gamepads.Count; index++)
                if (_context.Gamepads[index] is { IsConnected: true } device && !IsKnown(device)) connected.Add(Connect(device));
        var pressed = false;
        foreach (var pad in _pads)
        {
            if (pad is null) continue;
            if (Used(pad.Device)) (Activity, LastPad) = (InputDeviceKind.Gamepad, pad);
            pressed |= Pressed(pad.Device);
        }
        _padsTaken = _host.GamepadBlocked?.Invoke() == true || _padsTaken && pressed;

        static bool Used(IGamepad pad) => Pressed(pad) || GamepadActions.Stick(pad, 0).Length() > 0.5f || GamepadActions.Stick(pad, 1).Length() > 0.5f;

        static bool Pressed(IGamepad pad)
        {
            for (var index = 0; index < pad.Buttons.Count; index++)
                if (pad.Buttons[index].Pressed) return true;
            return GamepadActions.Trigger(pad, 0) > 0.5f || GamepadActions.Trigger(pad, 1) > 0.5f;
        }
    }

    private bool IsPresent(IGamepad device)
    {
        for (var index = 0; index < _context!.Gamepads.Count; index++)
            if (_context.Gamepads[index] == device) return true;
        return false;
    }

    private bool IsKnown(IGamepad device)
    {
        foreach (var pad in _pads)
            if (pad?.Device == device) return true;
        return false;
    }

    private InputGamepad Connect(IGamepad device)
    {
        var player = _pads.IndexOf(null);
        if (player < 0)
        {
            player = _pads.Count;
            _pads.Add(null);
        }
        return _pads[player] = new(device, player);
    }

    private void FindControls()
    {
        _controls.Clear();
        if (_host.Gui is not { } gui) return;
        Add(gui.Root);

        void Add(Widget widget)
        {
            if (!widget.Visible || !widget.Enabled) return;
            if (widget is TouchControl control)
            {
                control.Shown = !control.TouchOnly || HasTouch;
                if (control.Shown) _controls.Add(control);
            }
            foreach (var child in widget.Children) Add(child);
        }
    }

    private TouchControl? ControlAt(Vector2 position) => _host.Gui is { Modals.Count: 0 } gui ? gui.HitTest(position) as TouchControl : null;

    private bool OnGui(Vector2 position) => _host.Gui is { } gui && (gui.Modals.Count > 0 || gui.HitTest(position) is not null)
        || _host.WorldUi?.Covers(position) == true;

    private void KeyDown(IKeyboard keyboard, Key key, int scancode) => _tappedKeys.Add(key);
    private void MouseDown(IMouse mouse, MouseButton button) => _tappedButtons.Add(button);
    private void Scrolled(IMouse mouse, ScrollWheel wheel) => _scrolled += wheel.Y;

    private void Touched(int id, TouchPhase phase, Vector2 position)
    {
        _touched = true;
        _touchQueue.Add((id, phase, position));
    }

    public void Dispose()
    {
        foreach (var keyboard in _keyboards) keyboard.KeyDown -= KeyDown;
        foreach (var mouse in _mice)
        {
            mouse.MouseDown -= MouseDown;
            mouse.Scroll -= Scrolled;
        }
        if (_context is ITouchInput touch) touch.Touched -= Touched;
        foreach (var pad in _pads)
            if (pad?.RumbleSeconds > 0) pad.SetMotors(0, 0);
        foreach (var control in _controls) control.Release();
        _keyboards.Clear();
        _mice.Clear();
        _pads.Clear();
        _fingers.Clear();
    }
}
