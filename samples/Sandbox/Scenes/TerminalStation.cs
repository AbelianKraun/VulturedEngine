using System.Numerics;
using Silk.NET.Input;
using Vultured;
using Vultured.Animation;
using Vultured.Ui;
using Button = Vultured.Ui.Button;

/// <summary>
/// A corner whose GUIs are on objects: a keypad that slides a door open, a curved monitor with a small menu, a see-through
/// sign and a cube with a label on every side. 5 looks at the whole corner, then at the keypad, then at the monitor, and goes back. The mouse and fingers
/// work both. At the monitor a gamepad's right stick moves the pointer and X presses it, which locks the monitor: D-pad and A then work the menu,
/// and B or Escape leaves it.
/// </summary>
internal sealed class TerminalStation : KeyScript
{
    private const string PressAction = "Touch screen", PointAction = "Point";
    private const float PointerSpeed = 600;
    private static readonly Vector3 Lamp = new(1, 0.75f, 0.45f);

    /// <summary>Where the camera looks at the corner from, in its space: all of it, the keypad and the monitor.</summary>
    private static readonly Vector3[] Views = [new(0.6f, 1.5f, 3.8f), new(0.1f, 1.35f, 0.8f), new(1.55f, 1.42f, 1.7f)];

    private readonly Toggle _light = new("Station light", true);
    private readonly Slider _brightness = new(0, 1, 0.5f);
    private readonly TextInput _operator = new("") { Placeholder = "Operator" };
    private readonly Label _state = new("LOCKED") { Style = LabelStyle.Title, HorizontalAlign = Align.Center, VerticalAlign = Align.Center };
    private DoorKeypad _keypad = null!;
    private WorldCanvas _monitor = null!;
    private Node _cube = null!;
    private Light _lamp = null!;
    private (Vector3 Position, float Yaw, float Pitch) _home;
    private int _step;

    public override void Start()
    {
        App.Input.SetAction(new(PressAction, InputActionType.Button, [new("Pad/X")]));
        App.Input.SetAction(new(PointAction, InputActionType.Vector, [new("Pad/RightStick")]));
        _lamp = App.GetLight(Node.Find("Terminal lamp")!)!;
        _cube = Node.Find("Label cube")!;

        _keypad = App.AddBehaviour<DoorKeypad>(Node.Find("Keypad")!, keypad => keypad.Door = Node.Find("Terminal door"));
        _keypad.OpenChanged += open => _state.Text = open ? "OPEN" : "LOCKED";
        App.GetWorldCanvas(Node.Find("Door sign")!)!.Show(_state);
        App.GetWorldCanvas(_cube)!.Show(new Label("GUI") { Style = LabelStyle.Title, HorizontalAlign = Align.Center, VerticalAlign = Align.Center });

        _monitor = App.GetWorldCanvas(Node.Find("Terminal monitor")!)!;
        _monitor.Settings = _monitor.Settings with { PressAction = PressAction, LockOnPress = true };
        _monitor.LockChanged += canvas => Log.Info(FormattableString.Invariant(
            $"Terminal: monitor {(canvas.IsLocked ? "locked" : "released")}, light {_light.Checked}, brightness {_brightness.Value:0.0}, operator '{_operator.Text}'."));
        var menu = new Stack { Spacing = 12, Margin = new(24) };
        menu.Add(new Label("Terminal") { Style = LabelStyle.Title });
        menu.Add(_light);
        menu.Add(_brightness);
        menu.Add(_operator);
        var buttons = menu.Add(new Stack(Orientation.Horizontal) { Spacing = 12 });
        buttons.Add(new Button("Close the door", () => _keypad.Close()) { Primary = true });
        buttons.Add(new Button("Settings", () => _monitor.SettingsMenu.Open()));
        _monitor.Show(menu);
    }

    public override void Update(Time time)
    {
        if (Pressed(Key.Number5) && !App.Gui.WantsKeyboard) Step();
        _cube.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)time.Total * 0.5f);
        _lamp.Color = _light.Checked ? Lamp : Vector3.Zero;
        _lamp.Intensity = 12 * _brightness.Value;
        if (_step == Views.Length) MovePointer(time);
    }

    private void MovePointer(Time time)
    {
        var stick = App.Input.Vector(PointAction);
        if (stick == Vector2.Zero) return;
        var pointer = (App.WorldUi.PointerPosition ?? App.Canvas.Size / 2) + new Vector2(stick.X, -stick.Y) * PointerSpeed * time.UnscaledDelta;
        App.WorldUi.PointerPosition = Vector2.Clamp(pointer, Vector2.Zero, App.Canvas.Size);
    }

    private void Step()
    {
        var camera = Scene.MainCamera;
        if (_step == 0) _home = (camera.Position, camera.Yaw, camera.Pitch);
        _step = (_step + 1) % (Views.Length + 1);
        App.WorldUi.PointerPosition = null;
        if (_step == 0)
        {
            (camera.Position, camera.Yaw, camera.Pitch) = _home;
            return;
        }
        var target = Views[_step - 1];
        camera.Position = Vector3.Transform(target, Node.WorldMatrix);
        camera.LookAt(Vector3.Transform(target with { Z = 0 }, Node.WorldMatrix));
    }

    public override void Stop()
    {
        App.Input.RemoveAction(PressAction);
        App.Input.RemoveAction(PointAction);
        App.WorldUi.PointerPosition = null;
    }
}

/// <summary>A keypad on the World canvas of its node that slides <see cref="Door"/> aside when the code is right.</summary>
internal sealed class DoorKeypad : Behaviour
{
    public string Code = "2580";
    public float SlideSeconds = 0.6f;
    public Node? Door;

    private readonly Label _display = new("") { Style = LabelStyle.Title, HorizontalAlign = Align.Center };
    private string _entered = "";
    private Vector3 _shut;

    public bool IsOpen { get; private set; }
    public event Action<bool>? OpenChanged;

    public override void Start()
    {
        _shut = Door?.Transform.Position ?? default;
        var keys = new Grid(3) { ColumnSpacing = 6, RowSpacing = 6 };
        foreach (var key in (string[])["1", "2", "3", "4", "5", "6", "7", "8", "9", "C", "0", "OK"])
            keys.Add(new Button(key, () => Press(key)) { Height = 48, Primary = key == "OK" });
        var column = new Stack { Spacing = 10, Margin = new(12) };
        column.Add(_display);
        column.Add(keys);
        App.GetWorldCanvas(Node)!.Show(column);
        Show("- - - -");
    }

    private void Press(string key)
    {
        if (key == "C") _entered = "";
        else if (key == "OK") Check();
        else if (_entered.Length < 4) _entered += key;
        if (key != "OK") Show(_entered.PadRight(4, '-'));
    }

    private void Check()
    {
        var right = _entered == Code;
        Log.Info($"Keypad: code {_entered} is {(right ? "right" : "wrong")}.");
        _entered = "";
        Show(right ? "OPEN" : "WRONG");
        if (right) Slide(open: true);
    }

    public void Close()
    {
        Show("- - - -");
        Slide(open: false);
    }

    private void Slide(bool open)
    {
        if (IsOpen == open) return;
        IsOpen = open;
        OpenChanged?.Invoke(open);
        if (Door is { } door) App.Tweens.Run(door.TweenPosition(open ? _shut - new Vector3(1.05f, 0, 0) : _shut, SlideSeconds).SetEase(Easing.Get(EaseType.QuadInOut)));
    }

    private void Show(string text) => _display.Text = text;
}
