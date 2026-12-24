using System.Numerics;
using Silk.NET.Input;
using Vultured;
using Vultured.Ui;

/// <summary>
/// The screen of a phone held sideways, tried out on desktop. Z puts a notch and a home bar around the picture through
/// <see cref="Gui.SafeArea"/>, so every widget moves inside, and shows an on-screen button there. The action "Look around"
/// follows the mouse, a pad's right stick, or a finger dragged beside the widgets: one binding for the mouse is enough,
/// because its role is <see cref="InputActionRole.Look"/>. On a real phone the browser player sets the safe area itself.
/// </summary>
internal sealed class PhoneStation : KeyScript
{
    private const string Look = "Look around";
    private const float Dial = 60;

    /// <summary>What a notch on the left, rounded corners and a home bar take, in logical units.</summary>
    private static readonly Thickness Phone = new(59, 0, 59, 21);

    private readonly TouchButton _center = new()
    {
        Control = "Center", Text = "Center", HorizontalAlign = Align.End, VerticalAlign = Align.Start, Margin = new(12),
    };
    private Vector2 _view;

    public bool On { get; private set; }

    public override void Start() => App.Window.Changed += window =>
    {
        if (window.SafeArea is var area && area != default)
            Log.Info($"Phone station: safe area {area.Left:0} {area.Top:0} {area.Right:0} {area.Bottom:0}.");
    };

    public override void Update(Time time)
    {
        if (Pressed(Key.Z)) Show(!On);
        if (!On) return;
        var look = App.Input.Vector(Look);
        if (look != Vector2.Zero) _view = Vector2.Clamp(_view + look * 0.004f, -Vector2.One, Vector2.One);
        if (App.Input.Action("Center").Pressed)
        {
            Log.Info(FormattableString.Invariant($"Phone station: looked {_view.X:0.00} right and {_view.Y:0.00} up with {App.Input.ActiveDevice}, back to the center."));
            _view = Vector2.Zero;
        }
        Draw();
    }

    private void Show(bool on)
    {
        On = on;
        // On a phone the player has already set the real one.
        App.Gui.SafeArea = on && !App.Window.IsHandheld ? Phone : App.Window.SafeArea;
        if (on)
        {
            App.Input.SetAction(new(Look, InputActionType.Vector, [new("Mouse/Delta"), new("Pad/RightStick", Scale: 8)]) { Role = InputActionRole.Look });
            App.Input.SetAction(new("Center", InputActionType.Button, [new("Touch/Button:Center"), new("Pad/B")]));
            App.Gui.Root.Add(_center);
        }
        else
        {
            App.Gui.Root.Remove(_center);
            App.Input.RemoveAction(Look);
            App.Input.RemoveAction("Center");
        }
    }

    private void Draw()
    {
        var canvas = App.Canvas;
        var (size, safe) = (canvas.Size, App.Gui.SafeArea);
        var covered = new Vector4(0.9f, 0.2f, 0.25f, 0.45f);
        canvas.DrawRect(Vector2.Zero, new(safe.Left, size.Y), covered);
        canvas.DrawRect(new(size.X - safe.Right, 0), new(safe.Right, size.Y), covered);
        canvas.DrawRect(new(safe.Left, size.Y - safe.Bottom), new(size.X - safe.Horizontal, safe.Bottom), covered);

        var center = new Vector2(size.X / 2, size.Y * 0.4f);
        canvas.DrawRect(center - new Vector2(Dial + 6), new(2 * Dial + 12), new(0.02f, 0.05f, 0.09f, 0.75f));
        canvas.DrawRect(center + _view * new Vector2(Dial, -Dial) - new Vector2(6), new(12), new(0.98f, 0.72f, 0.12f, 1));
        canvas.DrawText("Drag to look", center + new Vector2(0, Dial + 12), 16, Vector4.One, TextAlign.Center);
    }

    public override void Stop()
    {
        if (On) Show(false);
    }
}
