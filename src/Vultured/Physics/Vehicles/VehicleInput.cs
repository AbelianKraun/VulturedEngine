using System.Numerics;
using Silk.NET.Input;

namespace Vultured.Physics;

/// <summary>
/// What a driver asks for this frame, device independent: Drive and Back in 0..1 are the forward and backward pedals
/// (W/S or the triggers), Steer in -1..1 is positive to the right.
/// </summary>
public readonly record struct VehicleControls(float Drive, float Back, float Steer, float Handbrake, bool ShiftUp, bool ShiftDown)
{
    /// <summary>
    /// Keyboard WASD or arrows, Space for the handbrake, E and Q to shift; gamepad right and left triggers, left stick,
    /// A for the handbrake and the bumpers to shift. Either device may be null. Shift flags are true on the frame the
    /// key or button goes down, using <paramref name="previous"/>'s held state.
    /// </summary>
    public static VehicleControls Read(IKeyboard? keyboard, IGamepad? gamepad, ref VehicleControlsLatch previous)
    {
        bool Key(Key key) => keyboard?.IsKeyPressed(key) == true;
        float drive = Key(Silk.NET.Input.Key.W) || Key(Silk.NET.Input.Key.Up) ? 1 : 0;
        float back = Key(Silk.NET.Input.Key.S) || Key(Silk.NET.Input.Key.Down) ? 1 : 0;
        float steer = (Key(Silk.NET.Input.Key.D) || Key(Silk.NET.Input.Key.Right) ? 1 : 0) - (Key(Silk.NET.Input.Key.A) || Key(Silk.NET.Input.Key.Left) ? 1 : 0);
        float handbrake = Key(Silk.NET.Input.Key.Space) ? 1 : 0;
        var up = Key(Silk.NET.Input.Key.E);
        var down = Key(Silk.NET.Input.Key.Q);
        if (gamepad is not null)
        {
            drive = MathF.Max(drive, GamepadActions.ApplyDeadZone(GamepadActions.Trigger(gamepad, 1), GamepadActions.TriggerDeadZone));
            back = MathF.Max(back, GamepadActions.ApplyDeadZone(GamepadActions.Trigger(gamepad, 0), GamepadActions.TriggerDeadZone));
            var stick = GamepadActions.RadialDeadZone(GamepadActions.Stick(gamepad, 0), GamepadActions.StickDeadZone);
            if (MathF.Abs(stick.X) > MathF.Abs(steer)) steer = stick.X;
            if (GamepadActions.Pressed(gamepad, ButtonName.A)) handbrake = 1;
            up |= GamepadActions.Pressed(gamepad, ButtonName.RightBumper);
            down |= GamepadActions.Pressed(gamepad, ButtonName.LeftBumper);
        }
        var controls = new VehicleControls(drive, back, steer, handbrake, up && !previous.Up, down && !previous.Down);
        previous = new VehicleControlsLatch(up, down);
        return controls;
    }

    /// <summary>
    /// Drives <paramref name="vehicle"/> like an automatic car: Drive accelerates and Back brakes; standing almost still,
    /// Back selects reverse and then accelerates backwards, and Drive selects first gear again. With a manual gearbox
    /// the shift flags change gear and Drive and Back are throttle and brake.
    /// </summary>
    public void ApplyTo(Vehicle vehicle)
    {
        ArgumentNullException.ThrowIfNull(vehicle);
        vehicle.Steering = Steer;
        vehicle.Handbrake = Handbrake;
        if (ShiftUp) vehicle.ShiftUp();
        if (ShiftDown) vehicle.ShiftDown();
        if (!vehicle.Description.Gearbox.Automatic)
        {
            vehicle.Throttle = Drive;
            vehicle.Brake = Back;
            return;
        }
        const float standstill = 1.0f; // m/s
        var speed = vehicle.ForwardSpeed;
        var reversing = vehicle.Gear < 0;
        if (!reversing && Back > 0 && Drive == 0 && speed < standstill) vehicle.SetGear(-1);
        else if (reversing && Drive > 0 && Back == 0 && speed > -standstill) vehicle.SetGear(1);
        else if (vehicle.Gear == 0 && Drive > 0) vehicle.SetGear(1);
        reversing = vehicle.Gear < 0;
        vehicle.Throttle = reversing ? Back : Drive;
        vehicle.Brake = reversing ? Drive : Back;
    }
}

/// <summary>Which shift controls were held last frame, for <see cref="VehicleControls.Read"/>.</summary>
public readonly record struct VehicleControlsLatch(bool Up, bool Down);

/// <summary>
/// A chase camera behind a vehicle: it follows the heading with a lag, keeps out of walls through
/// <see cref="ThirdPersonCameraRig"/>, and widens the field of view with speed.
/// </summary>
public sealed class VehicleCameraRig
{
    private readonly ThirdPersonCameraRig _rig = new() { Distance = 6.5f, Pitch = -0.2f, ShoulderOffset = 0, FollowRate = 0, ReturnRate = 4 };
    private float _yaw;
    private bool _initialized;

    public float Distance { get => _rig.Distance; set => _rig.Distance = value; }
    public float Pitch { get => _rig.Pitch; set => _rig.Pitch = value; }

    /// <summary>Pivot height above the chassis origin in metres.</summary>
    public float Height { get; set; } = 1.3f;

    /// <summary>How fast the camera swings behind the car, in inverse seconds.</summary>
    public float YawRate { get; set; } = 4;

    /// <summary>Vertical field of view in radians standing still.</summary>
    public float BaseFieldOfView { get; set; } = float.DegreesToRadians(60);

    /// <summary>Extra field of view per m/s, up to <see cref="MaxFieldOfView"/>.</summary>
    public float FieldOfViewPerSpeed { get; set; } = float.DegreesToRadians(0.45f);

    public float MaxFieldOfView { get; set; } = float.DegreesToRadians(85);

    public void Reset() => _initialized = false;

    /// <summary>Moves <paramref name="camera"/> after the physics step; uses the interpolated chassis pose.</summary>
    public void Update(Camera camera, Vehicle vehicle, float seconds)
    {
        vehicle.Body.GetInterpolatedPose(vehicle.World.Alpha, out var position, out var rotation);
        var forward = Vector3.Transform(-Vector3.UnitZ, rotation);
        // Behind the direction of travel when reversing fast would flip the view; follow the chassis heading only.
        var target = MathF.Atan2(forward.X, -forward.Z);
        if (!_initialized) _yaw = target;
        var difference = target - _yaw;
        difference -= MathF.Tau * MathF.Round(difference / MathF.Tau);
        _yaw += difference * (1 - MathF.Exp(-YawRate * seconds));
        _initialized = true;
        _rig.Yaw = _yaw;
        _rig.Update(camera, position + Vector3.UnitY * Height, seconds, vehicle.World, vehicle.Body);
        camera.FieldOfView = MathF.Min(MaxFieldOfView, BaseFieldOfView + FieldOfViewPerSpeed * MathF.Abs(vehicle.ForwardSpeed));
    }
}
