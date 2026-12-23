using System.Numerics;
using Silk.NET.Input;
using Vultured;
using Vultured.Ui;

/// <summary>
/// A cube driven by the input actions "Move" and "Hop" through the arrow keys, a gamepad's D-pad and lower button, or an
/// on-screen stick and button. N waits for another key for Hop and saves it with the player's settings, a second N puts the
/// first one back, and M shows the on-screen controls where there is no touch screen; the mouse works them too.
/// </summary>
internal sealed class InputStation : KeyScript
{
    private const float Reach = 1.05f, Speed = 1.9f, HopSpeed = 3.2f, Gravity = 9.8f;

    private static readonly InputActionMap Actions = new([
        new("Station", true, [
            new("Move", InputActionType.Vector, [
                new(Up: "Key/Up", Down: "Key/Down", Left: "Key/Left", Right: "Key/Right"), new("Pad/DPad"), new("Touch/Stick:Move")]),
            new("Hop", InputActionType.Button, [new("Key/Enter"), new("Pad/A"), new("Touch/Button:Hop")]),
            new("Settings", InputActionType.Button, [new("Key/I"), new("Pad/Start")]),
        ]),
    ]);

    private readonly TouchStick _stick = new()
    {
        Control = "Move", TouchOnly = true, HorizontalAlign = Align.Start, VerticalAlign = Align.End, Margin = new(28, 28, 28, 96),
    };
    private readonly TouchButton _button = new()
    {
        Control = "Hop", Text = "Hop", TouchOnly = true, HorizontalAlign = Align.End, VerticalAlign = Align.End, Margin = new(28, 28, 28, 96),
    };
    private InputRebind? _rebind;
    private bool _rebound;
    private float _height, _climb;

    public int Hops { get; private set; }

    /// <summary>What the player used last and what makes the cube hop on it.</summary>
    public string Status => _rebind is { State: InputRebindState.Listening } ? "Press the new key for Hop, or Escape"
        : App.Input.ActiveDevice is { } device
            ? $"{(device == InputDeviceKind.Gamepad ? "Gamepad" : device == InputDeviceKind.Touch ? "Touch" : "Keyboard")}: {App.Input.Prompt("Hop")?.Text ?? "nothing"} hops"
            : "Input actions: arrows, D-pad or touch";

    public override void Start()
    {
        App.Input.Load(Actions);
        App.Input.Action("Hop").WhenPressed += _ => Hop();
        App.Input.ActiveDeviceChanged += device => Log.Info($"Input station: {device} is in use.");
        App.Gui.Root.Add(_stick);
        App.Gui.Root.Add(_button);
    }

    public override void Update(Time time)
    {
        if (Pressed(Key.N)) ChangeHop();
        if (Pressed(Key.M)) _stick.TouchOnly = _button.TouchOnly = !_stick.TouchOnly;

        var move = App.Input.Vector("Move");
        var position = Node.Transform.Position + new Vector3(move.X, 0, -move.Y) * Speed * time.Delta;
        _climb -= Gravity * time.Delta;
        _height = MathF.Max(0, _height + _climb * time.Delta);
        if (_height == 0) _climb = 0;
        Node.Transform.Position = new(Math.Clamp(position.X, -Reach, Reach), 0.36f + _height, Math.Clamp(position.Z, -Reach, Reach));
    }

    private void Hop()
    {
        if (_height > 0) return;
        _climb = HopSpeed;
        Hops++;
        App.Input.Rumble(0.15f, 0.3f, 0.6f);
        Log.Info(FormattableString.Invariant($"Input station: hop {Hops} with {App.Input.Action("Hop").Device}, cube at x {Node.Transform.Position.X:0.00}."));
    }

    private void ChangeHop()
    {
        if (_rebound)
        {
            App.Input.ResetBindings("Hop");
            _rebound = false;
            return;
        }
        _rebind = App.Input.Rebind("Hop");
        _rebind.Completed += rebind =>
        {
            _rebound = rebind.State == InputRebindState.Bound;
            Log.Info($"Input station: rebind {rebind.State}, Hop is on {App.Input.Action("Hop").Bindings[0].Path}, {rebind.Conflicts.Count} conflicts.");
        };
    }

    public override void Stop()
    {
        App.Gui.Root.Remove(_stick);
        App.Gui.Root.Remove(_button);
    }
}
