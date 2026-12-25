using System.Numerics;
using Vultured.Physics;

namespace Vultured;

public sealed partial class SceneRuntime
{
    private readonly Dictionary<Node, VehicleEntry> _vehicles = [];

    private sealed class VehicleEntry(Vehicle vehicle, VehicleSettings settings)
    {
        public Vehicle Vehicle { get; } = vehicle;
        public VehicleSettings Settings { get; } = settings;
        public VehicleVisual? Visual { get; init; }
        public VehicleEngineSound? Sound { get; init; }
        public VehicleCameraRig? Camera { get; init; }
        public VehicleControlsLatch Latch;
    }

    private void AddVehicle(Node node, VehicleSettings settings)
    {
        if (!Matrix4x4.Decompose(node.WorldMatrix, out _, out var rotation, out var position))
            throw new InvalidOperationException($"Node '{node.Name}' has a transform a vehicle cannot start from.");
        var vehicle = OwnBy(node, new Vehicle(_services.Physics, settings.ToDescription(), position, rotation, settings.Backend));
        vehicle.Body.Tag = node;
        if (settings.Parked) vehicle.Handbrake = 1;
        _vehicles.Add(node, new VehicleEntry(vehicle, settings)
        {
            Visual = settings.ProceduralBody
                ? OwnBy(node, new VehicleVisual(_application.Device, _application.Renderer, vehicle, node, settings.BodyColor)) : null,
            Sound = settings.EngineSound ? OwnBy(node, new VehicleEngineSound(_application.Audio)) : null,
            Camera = settings.FollowCamera ? new VehicleCameraRig() : null,
        });
    }

    /// <summary>Before the physics step: keyboard and gamepad for player-controlled cars.</summary>
    private void DriveVehicles()
    {
        foreach (var entry in _vehicles.Values)
        {
            if (!entry.Settings.PlayerControlled || entry.Vehicle.Body.IsDestroyed) continue;
            var keyboard = _application.Gui.WantsKeyboard || _application.DebugUiWantsKeyboard ? null : _application.ScriptInput.Keyboards.FirstOrDefault();
            var gamepad = GamepadActions.FirstConnected(_application.ScriptInput);
            var controls = VehicleControls.Read(keyboard, gamepad, ref entry.Latch);
            controls.ApplyTo(entry.Vehicle);
            if (entry.Settings.Parked && controls.Drive + controls.Back > 0) entry.Vehicle.Handbrake = controls.Handbrake;
        }
    }

    /// <summary>After the physics step: node pose, wheels, sound and chase camera.</summary>
    private void FollowVehicles(Time time)
    {
        foreach (var (node, entry) in _vehicles)
        {
            var vehicle = entry.Vehicle;
            if (vehicle.Body.IsDestroyed) continue;
            vehicle.Body.GetInterpolatedPose(_physics!.Alpha, out var position, out var rotation);
            var parent = node.Parent?.WorldMatrix ?? Matrix4x4.Identity;
            if (Matrix4x4.Invert(parent, out var inverse) && Matrix4x4.Decompose(parent, out _, out var parentRotation, out _))
            {
                node.Transform.Position = Vector3.Transform(position, inverse);
                node.Transform.Rotation = Quaternion.Normalize(Quaternion.Inverse(parentRotation) * rotation);
            }
            entry.Visual?.Update();
            entry.Sound?.Update(vehicle);
            entry.Camera?.Update(_scene.MainCamera, vehicle, time.CameraDelta);
        }
    }
}
