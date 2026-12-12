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
/// </code>
/// Steps are separated by newlines or <c>;</c>, and <c>#</c> starts a comment.
/// </summary>
public sealed class ScriptedInput : IInputContext
{
    private readonly IReadOnlyList<InputStep> _steps;
#if !VULTURED_BROWSER
    private readonly IWindow? _window;
#endif
    private readonly ScriptedKeyboard _keyboard;
    private readonly ScriptedMouse _mouse;
    private readonly ScriptedGamepad _gamepad = new();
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
        const bool reportGamepad = false;
#endif
        _steps = InputStep.Parse(script);
#if !VULTURED_BROWSER
        _window = window;
#endif
        _keyboard = new ScriptedKeyboard();
        _mouse = new ScriptedMouse();
        Gamepads = reportGamepad ? [_gamepad] : [];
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

    internal void SetKey(Key key, bool down) => _keyboard.Set(key, down);
    internal void SetMouseButton(MouseButton button, bool down) => _mouse.Set(button, down);
    internal void MoveMouse(Vector2 position) => _mouse.MoveTo(position);
    internal void ScrollMouse(float notches) => _mouse.ScrollBy(notches);
    internal void TypeText(string text) => _keyboard.Type(text);
    internal void ResetPointerAndKeys()
    {
        _keyboard.ReleaseAll();
        _mouse.ReleaseAll();
    }

    /// <summary>Runs the steps due by now, stopping at the next <c>wait</c> so each batch gets its own frame.</summary>
    public void Advance(double deltaSeconds)
    {
        _clock += FixedStep ?? deltaSeconds;
        while (_next < _steps.Count && _clock >= _resumeAt)
        {
            var step = _steps[_next++];
            switch (step)
            {
                case InputStep.Wait wait:
                    _resumeAt = _clock + wait.Seconds;
                    return;
                case InputStep.KeyChange key:
                    _keyboard.Set(key.Key, key.Down);
                    break;
                case InputStep.MouseMove move:
                    _mouse.MoveTo(move.Relative ? _mouse.Position + move.Position : move.Position);
                    break;
                case InputStep.ButtonChange button:
                    _mouse.Set(button.Button, button.Down);
                    break;
                case InputStep.StickMove stick:
                    _gamepad.SetStick(stick.Index, stick.Position);
                    break;
                case InputStep.TriggerMove trigger:
                    _gamepad.SetTrigger(trigger.Index, trigger.Value);
                    break;
                case InputStep.PadButtonChange padButton:
                    _gamepad.SetButton(padButton.Button, padButton.Down);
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
    }

#if !VULTURED_BROWSER
    public nint Handle => _window?.Handle ?? 0;
#else
    public nint Handle => 0;
#endif
    public IReadOnlyList<IGamepad> Gamepads { get; }
    public IReadOnlyList<IJoystick> Joysticks => [];
    public IReadOnlyList<IKeyboard> Keyboards => [_keyboard];
    public IReadOnlyList<IMouse> Mice => [_mouse];
    public IReadOnlyList<IInputDevice> OtherDevices => [];
    public event Action<IInputDevice, bool>? ConnectionChanged { add { } remove { } }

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

        public bool IsKeyPressed(Key key) => _down.Contains(key);
        public void ReleaseAll()
        {
            foreach (var key in _down.ToArray()) Set(key, false);
        }
        public bool IsScancodePressed(int scancode) => false;
        public IReadOnlyList<Key> SupportedKeys => Enum.GetValues<Key>();
        public string ClipboardText { get; set; } = "";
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
        public void ReleaseAll()
        {
            foreach (var button in _down.ToArray()) Set(button, false);
        }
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
        public StandardCursor StandardCursor { get; set; }
        public CursorMode CursorMode { get; set; }
        public bool IsConfined { get; set; }
        public int HotspotX { get; set; }
        public int HotspotY { get; set; }
        public RawImage Image { get; set; }
        public bool IsSupported(CursorMode mode) => true;
        public bool IsSupported(StandardCursor cursor) => true;
    }

    /// <summary>A pad laid out like Silk's GLFW one: sticks 0 (left) and 1 (right), triggers resting at -1.</summary>
    private sealed class ScriptedGamepad : IGamepad
    {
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

        public IReadOnlyList<Button> Buttons => _buttons;
        public IReadOnlyList<Thumbstick> Thumbsticks => _sticks;
        public IReadOnlyList<Trigger> Triggers => _triggers;
        public IReadOnlyList<IMotor> VibrationMotors => [];
        public Deadzone Deadzone { get; set; }
        public string Name => "Scripted gamepad";
        public int Index => 0;
        public bool IsConnected => true;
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
    public sealed record StickMove(int Index, Vector2 Position) : InputStep;
    public sealed record TriggerMove(int Index, float Value) : InputStep;
    public sealed record PadButtonChange(ButtonName Button, bool Down) : InputStep;
    public sealed record Exit : InputStep;
    public sealed record Text(string Characters) : InputStep;
    public sealed record Scroll(float Notches) : InputStep;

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
                ("scroll", 2) => new Scroll(Number(words[1])),
                ("exit", 1) => new Exit(),
                _ => throw new FormatException($"Unknown input step '{line}'."),
            });
        }
        return steps;
    }

    private static float Number(string text) => float.Parse(text, CultureInfo.InvariantCulture);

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
