using System.Numerics;
using Vultured;
using Vultured.Ui;

namespace Scripts;

/// <summary>
/// The example on a phone or tablet: a stick moves the camera, a finger dragged beside the widgets turns it, and a button opens
/// the settings menu. The set "Phone" of Controls.input.json binds the look to the mouse and the pad only; a drag stands for
/// the mouse because the action's role is Look. On a computer nothing changes.
/// </summary>
public sealed class PhoneControls : Behaviour
{
    [Range(0.1, 10), Tooltip("Metres per second.")]
    public float Speed = 2;

    private readonly TouchStick _stick = new()
    {
        Control = "Walk", TouchOnly = true, HorizontalAlign = Align.Start, VerticalAlign = Align.End, Margin = new(16, 16, 16, 72),
    };
    private readonly TouchButton _menu = new()
    {
        Control = "Menu", Text = "Menu", TouchOnly = true, HorizontalAlign = Align.End, VerticalAlign = Align.End, Margin = new(16, 16, 16, 72),
    };

    public override void Start()
    {
        if (App.Window.IsHandheld)
        {
            App.Input.EnableSet("Phone");
            App.Gui.Root.Add(_stick);
            App.Gui.Root.Add(_menu);
        }
        App.Window.Changed += window => Log.Info(FormattableString.Invariant(
            $"Window {window.Mode} {window.Size.X:0} x {window.Size.Y:0}, safe area {window.SafeArea.Left:0} {window.SafeArea.Top:0} {window.SafeArea.Right:0} {window.SafeArea.Bottom:0}"));
        App.Input.GamepadConnected += pad => Log.Info($"Gamepad {pad.Name} for player {pad.Player}");
        App.Input.GamepadDisconnected += pad => Log.Info($"Gamepad {pad.Name} is gone");
        Log.Info($"Handheld {App.Window.IsHandheld}, quality {App.Options.Quality}, at most {App.Window.MaxPixelRatio} pixels per unit");
    }

    public override void Update(Time time)
    {
        if (App.Input.Action("Menu").Pressed)
        {
            App.SettingsMenu.Open();
            App.Input.Rumble(0.1f, 0.2f, 0.5f);
            Log.Info($"Settings menu opened with {App.Input.Action("Menu").Device}");
        }
        if (Scene.MainCameraNode is not { } camera || App.SettingsMenu.IsOpen) return;
        var walk = App.Input.Vector("Walk") * Speed * time.Delta;
        var look = App.Input.Vector("Look") * 0.004f;
        if (walk == Vector2.Zero && look == Vector2.Zero) return;
        var view = Scene.MainCamera;
        camera.Transform.Position += view.Right * walk.X + view.Forward * walk.Y;
        camera.Transform.Rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, -look.X)
            * camera.Transform.Rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitX, look.Y));
    }

    public override void Stop()
    {
        App.Gui.Root.Remove(_stick);
        App.Gui.Root.Remove(_menu);
    }
}
