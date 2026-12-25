using System.Globalization;
using System.Numerics;
using Silk.NET.Core;
using Silk.NET.Input;
#if !VULTURED_BROWSER
using Silk.NET.Windowing;

#endif
namespace Vultured;

/// <summary>
/// An input context that replays a script instead of reading the real devices, so automated runs
/// never touch the user's mouse or keyboard. Steps run in order, one batch per frame; <c>wait</c> ends a batch.
/// <code>
/// key W down | key W up            mouse 640 360 (window position) | mouseby 20 5
/// button Right down | button Right up    wait 0.5 (seconds; 0 = next frame)    exit (closes the window)
/// stick left 0 -1 (x y as a pad reports them: -1 is up) | trigger right 1 (0..1) | pad A down | pad A up
/// type Crate 2 (characters, as typed text) | scroll -3 (wheel notches; negative scrolls down)
/// touch 1 down 640 360 (finger, window position) | touch 1 move 660 360 | touch 1 up
/// connect 1 Xbox (gamepad, then its name) | disconnect 1 | pad 1 A down | stick 1 left 0 -1 | trigger 1 right 1
/// </code>
/// Gamepad steps without a number mean gamepad 0, which is connected from the start.
/// Steps are separated by newlines or <c>;</c>, and <c>#</c> starts a comment.
/// </summary>
public sealed class ScriptedInput : IInputContext, ITouchInput
{
    private IReadOnlyList<InputStep> _steps;
#if !VULTURED_BROWSER
    private readonly IWindow? _window;
#endif
    private readonly ScriptedKeyboard _keyboard;
    private readonly ScriptedMouse _mouse;
    private readonly List<ScriptedGamepad> _gamepads = [];
    private int _next;
    private double _clock;
    private double _resumeAt;

#if !VULTURED_BROWSER
    public ScriptedInput(string script, IWindow? window = null) : this(script, window, reportGamepad: true) { }

    internal ScriptedInput(string script, IWindow? window, bool reportGamepad)
    {
#else
    internal ScriptedInput()
    {
        const string script = "";
#endif
        _steps = InputStep.Parse(script);
#if !VULTURED_BROWSER
        _window = window;
        if (reportGamepad) ConnectGamepad(0, "Scripted gamepad");
#endif
        _keyboard = new ScriptedKeyboard();
        _mouse = new ScriptedMouse();
#if !VULTURED_BROWSER
        // Render handlers run in subscription order, so this one runs before the application's frame.
        if (window is not null) window.Render += Advance;
#endif
    }

    public bool Finished => _next == _steps.Count;

    /// <summary>
    /// The seconds each frame counts as, ignoring the measured frame time. Deterministic runs set it to their fixed step
    /// so a <c>wait</c> lasts the same number of frames however long loading or a slow frame takes.
    /// </summary>
    public double? FixedStep { get; set; }

    /// <summary>Hears about everything these devices do, for a recording of the session.</summary>
    internal Action<InputStep>? Stepped { get; set; }

    /// <summary>A replay moves these devices, so what the real ones do is dropped.</summary>
    internal bool Locked { get; set; }

    /// <summary>The game changed the cursor, or put a text on the clipboard.</summary>
    internal Action<ICursor>? CursorChanged { get => ((ScriptedCursor)_mouse.Cursor).Changed; set => ((ScriptedCursor)_mouse.Cursor).Changed = value; }
    internal Action<string>? ClipboardChanged { get => _keyboard.ClipboardChanged; set => _keyboard.ClipboardChanged = value; }

    internal void SetKey(Key key, bool down) => Apply(new InputStep.KeyChange(key, down));
    internal void SetMouseButton(MouseButton button, bool down) => Apply(new InputStep.ButtonChange(button, down));
    internal void MoveMouse(Vector2 position) => Apply(new InputStep.MouseMove(position, Relative: false));
    internal void ScrollMouse(float notches) => Apply(new InputStep.Scroll(notches));
    internal void TypeText(string text) => Apply(new InputStep.Text(text));
    internal void Touch(int finger, TouchPhase phase, Vector2 position) => Apply(new InputStep.Finger(finger, phase, position));

    private void MoveFinger(int finger, TouchPhase phase, Vector2 position)
    {
        if (phase == TouchPhase.Ended) _fingers.Remove(finger);
        else _fingers[finger] = position;
        Touched?.Invoke(finger, phase, position);
    }

    internal void ResetPointerAndKeys()
    {
        foreach (var (finger, position) in _fingers.ToArray()) Touch(finger, TouchPhase.Ended, position);
        foreach (var key in _keyboard.Down) SetKey(key, false);
        foreach (var button in _mouse.Down) SetMouseButton(button, false);
    }

    /// <summary>The steps that bring new devices to the state of these.</summary>
    internal IEnumerable<InputStep> Held()
    {
        if (HasTouch) yield return new InputStep.TouchScreen(true);
        yield return new InputStep.MouseMove(_mouse.Position, Relative: false);
        if (_mouse.Cursor.CursorMode != default) yield return new InputStep.CursorChange(_mouse.Cursor.CursorMode);
        foreach (var key in _keyboard.Down) yield return new InputStep.KeyChange(key, true);
        foreach (var button in _mouse.Down) yield return new InputStep.ButtonChange(button, true);
        foreach (var (finger, position) in _fingers) yield return new InputStep.Finger(finger, TouchPhase.Began, position);
        foreach (var pad in _gamepads)
        {
            yield return new InputStep.PadConnection(pad.Index, pad.Name, pad.HasMotors);
            foreach (var button in pad.Buttons)
                if (button.Pressed) yield return new InputStep.PadButtonChange(button.Name, true, pad.Index);
            foreach (var stick in pad.Thumbsticks) yield return new InputStep.StickMove(stick.Index, new(stick.X, stick.Y), pad.Index);
            foreach (var trigger in pad.Triggers) yield return new InputStep.TriggerMove(trigger.Index, (trigger.Position + 1) / 2, pad.Index);
        }
    }

    /// <summary>Runs the steps due by now, stopping at the next <c>wait</c> so each batch gets its own frame.</summary>
    public void Advance(double deltaSeconds)
    {
        _clock += FixedStep ?? deltaSeconds;
        while (_next < _steps.Count && _clock >= _resumeAt)
        {
            var step = _steps[_next++];
            if (step is InputStep.Wait wait)
            {
                _resumeAt = _clock + wait.Seconds;
                return;
            }
            Apply(step);
        }
    }

    /// <summary>
    /// Plays another script from its start on devices in the state of a new context, for those who already listen to them.
    /// </summary>
    internal void Restart(string script)
    {
        _steps = InputStep.Parse(script);
        (_next, _clock, _resumeAt) = (0, 0, 0);
        ResetPointerAndKeys();
        _keyboard.ClipboardText = "";
        _mouse.Position = Vector2.Zero;
        (_mouse.Cursor.CursorMode, _mouse.Cursor.StandardCursor) = (default, default);
        foreach (var pad in _gamepads.ToArray()) DisconnectGamepad(pad.Index);
        ConnectGamepad(0, "Scripted gamepad");
    }

    /// <summary>Runs these steps at once, between two frames.</summary>
    internal void Run(string script)
    {
        foreach (var step in InputStep.Parse(script)) Apply(step);
    }

    /// <summary>Does a step, unless a replay moves the devices.</summary>
    internal void Apply(InputStep step)
    {
        if (Locked) return;
        if (step is InputStep.MouseMove { Relative: true } move) step = new InputStep.MouseMove(_mouse.Position + move.Position, Relative: false);
        else if (step is InputStep.Finger { Position: null } finger) step = finger with { Position = _fingers.GetValueOrDefault(finger.Id) };
        Stepped?.Invoke(step);
        Do(step);
    }

    /// <summary>Does a step of a replay.</summary>
    internal void Do(InputStep step)
    {
        switch (step)
        {
            case InputStep.KeyChange key:
                _keyboard.Set(key.Key, key.Down);
                break;
            case InputStep.MouseMove move:
                _mouse.MoveTo(move.Position);
                break;
            case InputStep.ButtonChange button:
                _mouse.Set(button.Button, button.Down);
                break;
            case InputStep.StickMove stick:
                Pad(stick.Pad).SetStick(stick.Index, stick.Position);
                break;
            case InputStep.TriggerMove trigger:
                Pad(trigger.Pad).SetTrigger(trigger.Index, trigger.Value);
                break;
            case InputStep.PadButtonChange padButton:
                Pad(padButton.Pad).SetButton(padButton.Button, padButton.Down);
                break;
            case InputStep.PadConnection { Name: { } name } connect:
                Connect(connect.Pad, name, connect.Motors);
                break;
            case InputStep.PadConnection disconnect:
                Disconnect(disconnect.Pad);
                break;
            case InputStep.Finger { Position: { } position } finger:
                MoveFinger(finger.Id, finger.Phase, position);
                break;
            case InputStep.KeyRepeat repeat:
                _keyboard.Repeat(repeat.Key);
                break;
            case InputStep.CursorChange cursor:
                ((ScriptedCursor)_mouse.Cursor).Take(cursor.Mode);
                break;
            case InputStep.Clipboard clipboard:
                _keyboard.TakeClipboard(clipboard.Content);
                break;
            case InputStep.TouchScreen touch:
                _hasTouch = touch.Present;
                break;
            case InputStep.Text text:
                _keyboard.Type(text.Characters);
                break;
            case InputStep.Scroll scroll:
                _mouse.ScrollBy(scroll.Notches);
                break;
            case InputStep.Exit:
#if !VULTURED_BROWSER
                _window?.Close();
#endif
                break;
        }
    }

#if !VULTURED_BROWSER
    public nint Handle => _window?.Handle ?? 0;
#else
    public nint Handle => 0;
#endif
    public IReadOnlyList<IGamepad> Gamepads => _gamepads;
    private bool _hasTouch;
    public bool HasTouch { get => _hasTouch; internal set { if (value != _hasTouch) Apply(new InputStep.TouchScreen(value)); } }
    internal bool HasFinger => _fingers.Count > 0;
    private readonly Dictionary<int, Vector2> _fingers = [];
    private event Action<int, TouchPhase, Vector2>? Touched;
    event Action<int, TouchPhase, Vector2>? ITouchInput.Touched { add => Touched += value; remove => Touched -= value; }

    // Steps for a pad that is not there move one nobody sees, so a script without a pad runs the same.
    private readonly ScriptedGamepad _absent = new(-1, "Absent gamepad");
    private ScriptedGamepad Pad(int index) => _gamepads.Find(pad => pad.Index == index) ?? _absent;

    /// <summary>Shows gamepad <paramref name="index"/> as connected, as a new device.</summary>
    /// <param name="rumble">Runs the motors, given the low and high strength. Null only keeps their speeds.</param>
    internal void ConnectGamepad(int index, string name, Action<float, float>? rumble = null, bool motors = true)
    {
        Apply(new InputStep.PadConnection(index, name, motors));
        Pad(index).Rumbles = rumble;
    }

    internal void DisconnectGamepad(int index) => Apply(new InputStep.PadConnection(index, null));

    private void Connect(int index, string name, bool motors)
    {
        Disconnect(index);
        var pad = new ScriptedGamepad(index, name, motors);
        _gamepads.Add(pad);
        ConnectionChanged?.Invoke(pad, true);
    }

    private void Disconnect(int index)
    {
        if (_gamepads.Find(pad => pad.Index == index) is not { } gone) return;
        gone.IsConnected = false;
        _gamepads.Remove(gone);
        ConnectionChanged?.Invoke(gone, false);
    }

    /// <summary>Takes a gamepad's whole state, sticks as the pad reports them and triggers from 0 to 1.</summary>
    internal void SetGamepad(int index, ReadOnlySpan<(ButtonName Button, bool Down)> buttons, Vector2 left, Vector2 right, float leftTrigger, float rightTrigger)
    {
        var pad = Pad(index);
        foreach (var (button, down) in buttons)
            if (pad.Pressed(button) != down) Apply(new InputStep.PadButtonChange(button, down, index));
        for (var side = 0; side < 2; side++)
        {
            var (stick, trigger) = side == 0 ? (left, leftTrigger) : (right, rightTrigger);
            if (pad.Thumbsticks[side] is var old && new Vector2(old.X, old.Y) != stick) Apply(new InputStep.StickMove(side, stick, index));
            if (pad.Triggers[side].Position != trigger * 2 - 1) Apply(new InputStep.TriggerMove(side, trigger, index));
        }
    }
    public IReadOnlyList<IJoystick> Joysticks => [];
    public IReadOnlyList<IKeyboard> Keyboards => [_keyboard];
    public IReadOnlyList<IMouse> Mice => [_mouse];
    public IReadOnlyList<IInputDevice> OtherDevices => [];
    public event Action<IInputDevice, bool>? ConnectionChanged;

    public void Dispose()
    {
#if !VULTURED_BROWSER
        if (_window is not null) _window.Render -= Advance;
#endif
    }

    private sealed class ScriptedKeyboard : IKeyboard
    {
        private readonly HashSet<Key> _down = [];

        public void Set(Key key, bool down)
        {
            if (down ? !_down.Add(key) : !_down.Remove(key)) return;
            (down ? KeyDown : KeyUp)?.Invoke(this, key, 0);
        }

        public void Type(string characters)
        {
            foreach (var character in characters) KeyChar?.Invoke(this, character);
        }

        public void Repeat(Key key) => KeyDown?.Invoke(this, key, 0);
        public bool IsKeyPressed(Key key) => _down.Contains(key);
        public Key[] Down => [.. _down];
        public Action<string>? ClipboardChanged;
        private string _clipboard = "";
        public void TakeClipboard(string text) => _clipboard = text;
        public bool IsScancodePressed(int scancode) => false;
        public IReadOnlyList<Key> SupportedKeys => Enum.GetValues<Key>();
        public string ClipboardText
        {
            get => _clipboard;
            set
            {
                _clipboard = value;
                ClipboardChanged?.Invoke(value);
            }
        }
        public string Name => "Scripted keyboard";
        public int Index => 0;
        public bool IsConnected => true;
        public void BeginInput() { }
        public void EndInput() { }
        public event Action<IKeyboard, Key, int>? KeyDown;
        public event Action<IKeyboard, Key, int>? KeyUp;
        public event Action<IKeyboard, char>? KeyChar;
    }

    private sealed class ScriptedMouse : IMouse
    {
        private readonly HashSet<MouseButton> _down = [];

        public void MoveTo(Vector2 position)
        {
            Position = position;
            MouseMove?.Invoke(this, position);
        }

        public void Set(MouseButton button, bool down)
        {
            if (down ? !_down.Add(button) : !_down.Remove(button)) return;
            (down ? MouseDown : MouseUp)?.Invoke(this, button);
        }

        public void ScrollBy(float notches) => Scroll?.Invoke(this, new ScrollWheel(0, notches));

        public bool IsButtonPressed(MouseButton button) => _down.Contains(button);
        public MouseButton[] Down => [.. _down];
        public Vector2 Position { get; set; }
        public ICursor Cursor { get; } = new ScriptedCursor();
        public IReadOnlyList<MouseButton> SupportedButtons => Enum.GetValues<MouseButton>();
        public IReadOnlyList<ScrollWheel> ScrollWheels => [];
        public int DoubleClickTime { get; set; } = 500;
        public int DoubleClickRange { get; set; } = 4;
        public string Name => "Scripted mouse";
        public int Index => 0;
        public bool IsConnected => true;
        public event Action<IMouse, MouseButton>? MouseDown;
        public event Action<IMouse, MouseButton>? MouseUp;
        public event Action<IMouse, Vector2>? MouseMove;
        public event Action<IMouse, MouseButton, Vector2>? Click { add { } remove { } }
        public event Action<IMouse, MouseButton, Vector2>? DoubleClick { add { } remove { } }
        public event Action<IMouse, ScrollWheel>? Scroll;
    }

    /// <summary>Records what Vultured asks of the cursor without capturing the real one.</summary>
    private sealed class ScriptedCursor : ICursor
    {
        public CursorType Type { get; set; }
        public Action<ICursor>? Changed;
        private StandardCursor _standard;
        private CursorMode _mode;
        public void Take(CursorMode mode) => _mode = mode;
        public StandardCursor StandardCursor
        {
            get => _standard;
            set
            {
                _standard = value;
                Changed?.Invoke(this);
            }
        }
        public CursorMode CursorMode
        {
            get => _mode;
            set
            {
                _mode = value;
                Changed?.Invoke(this);
            }
        }
        public bool IsConfined { get; set; }
        public int HotspotX { get; set; }
        public int HotspotY { get; set; }
        public RawImage Image { get; set; }
        public bool IsSupported(CursorMode mode) => true;
        public bool IsSupported(StandardCursor cursor) => true;
    }

    /// <summary>A pad laid out like Silk's GLFW one: sticks 0 (left) and 1 (right), triggers resting at -1.</summary>
    private sealed class ScriptedGamepad(int index, string name, bool motors = true) : IGamepad
    {
        private sealed class Motor(int index, Action changed) : IMotor
        {
            private float _speed;
            public int Index => index;
            public float Speed
            {
                get => _speed;
                set
                {
                    if (_speed == value) return;
                    _speed = value;
                    changed();
                }
            }
        }

        private IMotor[]? _motors;
        private readonly Button[] _buttons = Enum.GetValues<ButtonName>()
            .Where(name => name != ButtonName.Unknown)
            .Select((name, index) => new Button(name, index, false)).ToArray();
        private readonly Thumbstick[] _sticks = [new(0, 0, 0), new(1, 0, 0)];
        private readonly Trigger[] _triggers = [new(0, -1), new(1, -1)];

        public void SetStick(int index, Vector2 position)
        {
            _sticks[index] = new Thumbstick(index, position.X, position.Y);
            ThumbstickMoved?.Invoke(this, _sticks[index]);
        }

        /// <param name="value">0 released to 1 fully pulled, stored in GLFW's -1..1 range.</param>
        public void SetTrigger(int index, float value)
        {
            _triggers[index] = new Trigger(index, value * 2 - 1);
            TriggerMoved?.Invoke(this, _triggers[index]);
        }

        public void SetButton(ButtonName name, bool down)
        {
            var index = Array.FindIndex(_buttons, button => button.Name == name);
            if (_buttons[index].Pressed == down) return;
            _buttons[index] = new Button(name, index, down);
            (down ? ButtonDown : ButtonUp)?.Invoke(this, _buttons[index]);
        }

        public bool Pressed(ButtonName name) => Array.Find(_buttons, button => button.Name == name).Pressed;

        public IReadOnlyList<Button> Buttons => _buttons;
        public IReadOnlyList<Thumbstick> Thumbsticks => _sticks;
        public IReadOnlyList<Trigger> Triggers => _triggers;
        /// <summary>The heavy motor, then the light one.</summary>
        public IReadOnlyList<IMotor> VibrationMotors => _motors ??= motors ? [new Motor(0, Rumble), new Motor(1, Rumble)] : [];
        /// <summary>Runs the motors, given the low and high strength.</summary>
        public Action<float, float>? Rumbles { get; set; }
        public bool HasMotors => motors;
        private void Rumble() => Rumbles?.Invoke(_motors![0].Speed, _motors[1].Speed);
        public Deadzone Deadzone { get; set; }
        public string Name => name;
        public int Index => index;
        public bool IsConnected { get; set; } = true;
        public event Action<IGamepad, Button>? ButtonDown;
        public event Action<IGamepad, Button>? ButtonUp;
        public event Action<IGamepad, Thumbstick>? ThumbstickMoved;
        public event Action<IGamepad, Trigger>? TriggerMoved;
    }
}

internal abstract record InputStep
{
    public sealed record Wait(double Seconds) : InputStep;
    public sealed record KeyChange(Key Key, bool Down) : InputStep;
    public sealed record MouseMove(Vector2 Position, bool Relative) : InputStep;
    public sealed record ButtonChange(MouseButton Button, bool Down) : InputStep;
    public sealed record StickMove(int Index, Vector2 Position, int Pad = 0) : InputStep;
    public sealed record TriggerMove(int Index, float Value, int Pad = 0) : InputStep;
    public sealed record PadButtonChange(ButtonName Button, bool Down, int Pad = 0) : InputStep;
    /// <param name="Name">Null disconnects the gamepad.</param>
    public sealed record PadConnection(int Pad, string? Name, bool Motors = true) : InputStep;
    /// <param name="Position">Null lifts the finger where it is.</param>
    public sealed record Finger(int Id, TouchPhase Phase, Vector2? Position) : InputStep;
    public sealed record Exit : InputStep;
    public sealed record Text(string Characters) : InputStep;
    public sealed record Scroll(float Notches) : InputStep;
    // Only a recorded session has these.
    /// <summary>The system repeats a key held down.</summary>
    public sealed record KeyRepeat(Key Key) : InputStep;
    /// <summary>Something other than the game took or gave back the cursor.</summary>
    public sealed record CursorChange(CursorMode Mode) : InputStep;
    /// <summary>The text on the clipboard that the player pastes.</summary>
    public sealed record Clipboard(string Content) : InputStep;
    public sealed record TouchScreen(bool Present) : InputStep;

    public static IReadOnlyList<InputStep> Parse(string script)
    {
        var steps = new List<InputStep>();
        foreach (var raw in script.Split('\n', ';'))
        {
            var line = raw.Split('#')[0].Trim();
            if (line.Length == 0) continue;
            var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words[0].Equals("type", StringComparison.OrdinalIgnoreCase) && words.Length > 1)
            {
                steps.Add(new Text(line[4..].TrimStart()));
                continue;
            }
            steps.Add((words[0].ToLowerInvariant(), words.Length) switch
            {
                ("wait", 2) => new Wait(Number(words[1])),
                ("key", 3) => new KeyChange(Enum.Parse<Key>(words[1], ignoreCase: true), IsDown(words[2])),
                ("mouse", 3) => new MouseMove(new Vector2(Number(words[1]), Number(words[2])), Relative: false),
                ("mouseby", 3) => new MouseMove(new Vector2(Number(words[1]), Number(words[2])), Relative: true),
                ("button", 3) => new ButtonChange(Enum.Parse<MouseButton>(words[1], ignoreCase: true), IsDown(words[2])),
                ("stick", 4) => new StickMove(Side(words[1]), new Vector2(Number(words[2]), Number(words[3]))),
                ("trigger", 3) => new TriggerMove(Side(words[1]), Math.Clamp(Number(words[2]), 0, 1)),
                ("pad", 3) => new PadButtonChange(Enum.Parse<ButtonName>(words[1], ignoreCase: true), IsDown(words[2])),
                ("stick", 5) => new StickMove(Side(words[2]), new Vector2(Number(words[3]), Number(words[4])), Slot(words[1])),
                ("trigger", 4) => new TriggerMove(Side(words[2]), Math.Clamp(Number(words[3]), 0, 1), Slot(words[1])),
                ("pad", 4) => new PadButtonChange(Enum.Parse<ButtonName>(words[2], ignoreCase: true), IsDown(words[3]), Slot(words[1])),
                ("connect", >= 2) => new PadConnection(Slot(words[1]), words.Length > 2 ? string.Join(' ', words[2..]) : "Scripted gamepad"),
                ("disconnect", 2) => new PadConnection(Slot(words[1]), null),
                ("touch", 5) when words[2].ToLowerInvariant() is "down" or "move" => new Finger(Slot(words[1]),
                    words[2].Equals("down", StringComparison.OrdinalIgnoreCase) ? TouchPhase.Began : TouchPhase.Moved,
                    new Vector2(Number(words[3]), Number(words[4]))),
                ("touch", 3) when words[2].Equals("up", StringComparison.OrdinalIgnoreCase) => new Finger(Slot(words[1]), TouchPhase.Ended, null),
                ("scroll", 2) => new Scroll(Number(words[1])),
                ("exit", 1) => new Exit(),
                _ => throw new FormatException($"Unknown input step '{line}'."),
            });
        }
        return steps;
    }

    private static float Number(string text) => float.Parse(text, CultureInfo.InvariantCulture);

    private static int Slot(string text) => int.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);

    private static int Side(string text) => text.ToLowerInvariant() switch
    {
        "left" => 0,
        "right" => 1,
        _ => throw new FormatException($"Expected 'left' or 'right', got '{text}'."),
    };

    private static bool IsDown(string text) => text.ToLowerInvariant() switch
    {
        "down" => true,
        "up" => false,
        _ => throw new FormatException($"Expected 'down' or 'up', got '{text}'."),
    };
}
