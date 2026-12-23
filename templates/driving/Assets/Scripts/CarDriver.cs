using System.Numerics;
using Silk.NET.Input;
using Vultured;
using Vultured.Physics;

namespace Scripts;

/// <summary>
/// Drives the node's Vehicle component and keeps the camera behind it. WASD or the arrows drive, Space is the handbrake
/// and Reset puts the car back on the start line; on a gamepad, the triggers and the left stick. Mass, engine, tyres and
/// suspension are in the Vehicle component.
/// </summary>
public sealed class CarDriver : Behaviour
{
    [Range(3, 15), Tooltip("Metres between the car and the camera.")]
    public float CameraDistance = 6.5f;

    private readonly VehicleCameraRig _camera = new();
    private Vehicle _car = null!;
    private VehicleControlsLatch _latch;
    private Vector3 _startPosition;
    private Quaternion _startRotation;

    public override void Start()
    {
        _car = App.GetVehicle(Node) ?? throw new InvalidOperationException("Add a Vehicle component to the car.");
        (_startPosition, _startRotation) = (_car.Body.Position, _car.Body.Rotation);
    }

    public override void Update(Time time)
    {
        VehicleControls.Read(Input.Keyboards.FirstOrDefault(), Input.Gamepads.FirstOrDefault(), ref _latch).ApplyTo(_car);
        if (App.InputBindings.IsDown("Reset")) ResetCar();

        var size = App.Canvas.Size;
        App.Canvas.DrawRect(size - new Vector2(210, 104), new(190, 84), new(0, 0, 0, 0.45f));
        App.Canvas.DrawText($"{MathF.Abs(_car.ForwardSpeed) * 3.6f:0} km/h", size - new Vector2(36, 98), 34, Vector4.One, TextAlign.Right);
        App.Canvas.DrawText(_car.Gear < 0 ? "R" : _car.Gear == 0 ? "N" : $"Gear {_car.Gear}", size - new Vector2(36, 54), 20, new(1, 0.8f, 0.35f, 1), TextAlign.Right);
        App.Canvas.DrawText("WASD to drive, Space for the handbrake, R to go back to the start", new(size.X / 2, size.Y - 40), 18, Vector4.One, TextAlign.Center);
    }

    // The physics has moved the car by now, so the camera does not trail one frame behind.
    public override void LateUpdate(Time time)
    {
        _camera.Distance = CameraDistance;
        _camera.Update(Scene.MainCamera, _car, time.Delta);
    }

    private void ResetCar()
    {
        _car.Reset(_startPosition, _startRotation);
        foreach (var node in Scene.Root.Children) App.GetBehaviour<LapTimer>(node)?.Restart();
    }
}
