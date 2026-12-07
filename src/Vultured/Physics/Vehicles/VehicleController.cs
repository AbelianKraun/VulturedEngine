using System.Numerics;
using Vultured.Physics;

namespace Vultured;

/// <summary>
/// Example behaviour: drives the vehicle component on its node from keyboard or gamepad, chases it with the scene
/// camera, draws speed, rpm and gear on the canvas, and shows runtime tuning: <c>T</c> switches between rear-wheel
/// and all-wheel drive, <c>G</c> toggles a low-grip "rain" mode on all four tyres. Attach it to a node with the
/// Vehicle component (leave the component's PlayerControlled and FollowCamera off, the script does both).
/// </summary>
public sealed class VehicleController : Behaviour
{
    private readonly VehicleCameraRig _camera = new();
    private VehicleControlsLatch _latch;
    private bool _toggleHeld, _gripHeld, _rain;

    public Vehicle? Vehicle { get; private set; }

    public override void Start()
    {
        Vehicle = App.GetVehicle(Node);
        if (Vehicle is null) Log.Warning($"VehicleController on '{Node.Name}' needs the Vehicle component on the same node.");
    }

    public override void Update(Time time)
    {
        if (Vehicle is not { Body.IsDestroyed: false } vehicle) return;
        var keyboard = App.Gui.WantsKeyboard ? null : Input.Keyboards.FirstOrDefault();
        VehicleControls.Read(keyboard, GamepadActions.FirstConnected(Input), ref _latch).ApplyTo(vehicle);

        var toggle = keyboard?.IsKeyPressed(Silk.NET.Input.Key.T) == true;
        if (toggle && !_toggleHeld)
            vehicle.Description.Differential.Layout = vehicle.Description.Differential.Layout == DriveLayout.AllWheelDrive
                ? DriveLayout.RearWheelDrive : DriveLayout.AllWheelDrive;
        _toggleHeld = toggle;
        var grip = keyboard?.IsKeyPressed(Silk.NET.Input.Key.G) == true;
        if (grip && !_gripHeld)
        {
            _rain = !_rain;
            foreach (var wheel in vehicle.Description.Wheels) wheel.Tyre.LateralGrip = wheel.Tyre.LongitudinalGrip = _rain ? 0.6f : 1.05f;
        }
        _gripHeld = grip;

        // The physics step runs after scripts, so this follows last frame's pose: a frame of lag a chase camera hides.
        _camera.Update(Scene.MainCamera, vehicle, time.Delta);
        var gear = vehicle.Gear switch { < 0 => "R", 0 => "N", var g => g.ToString() };
        App.Canvas.DrawText($"{vehicle.SpeedKmh:F0} km/h   {vehicle.EngineRpm:F0} rpm   {gear}   {vehicle.Description.Differential.Layout}{(_rain ? "   pioggia" : "")}",
            new Vector2(18, 18), 20, Vector4.One);
    }
}
