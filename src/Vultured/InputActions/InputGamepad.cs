using System.Numerics;
using Silk.NET.Input;

namespace Vultured;

/// <summary>A gamepad and the player who holds it. The object stays the same until the pad disconnects.</summary>
public sealed class InputGamepad
{
    internal InputGamepad(IGamepad device, int player)
    {
        Device = device;
        Player = player;
        Family = FamilyOf(device.Name);
        // Silk applies its dead zone per axis; turn it off so only the radial one of the binding applies.
        if (device.Deadzone.Value != 0) device.Deadzone = new Deadzone(0, DeadzoneMethod.Traditional);
    }

    /// <summary>The raw device.</summary>
    public IGamepad Device { get; }
    /// <summary>From 0. A pad takes the lowest number that is free and keeps it while it is connected.</summary>
    public int Player { get; }
    public string Name => Device.Name;
    public GamepadFamily Family { get; }
    public bool IsConnected => Device.IsConnected;
    /// <summary>Whether <see cref="InputActions.Rumble"/> reaches motors. The desktop window backend (GLFW) offers none.</summary>
    public bool CanRumble => Device.VibrationMotors.Count > 0;

    /// <summary>Real time left of the running rumble.</summary>
    internal float RumbleSeconds { get; set; }

    internal void SetMotors(float low, float high)
    {
        var motors = Device.VibrationMotors;
        if (motors.Count == 1) motors[0].Speed = MathF.Max(low, high);
        else if (motors.Count > 1) (motors[0].Speed, motors[1].Speed) = (low, high);
    }

    internal static GamepadFamily FamilyOf(string? name)
    {
        // Browsers put the USB vendor in the name; a DualShock may call itself just "Wireless Controller".
        name ??= "";
        if (Has("xbox") || Has("xinput") || Has("045e")) return GamepadFamily.Xbox;
        if (Has("playstation") || Has("dualshock") || Has("dualsense") || Has("ps3") || Has("ps4") || Has("ps5") || Has("054c")
            || name.StartsWith("Wireless Controller", StringComparison.OrdinalIgnoreCase)) return GamepadFamily.PlayStation;
        if (Has("nintendo") || Has("switch") || Has("joy-con") || Has("pro controller") || Has("057e")) return GamepadFamily.Nintendo;
        return GamepadFamily.Generic;

        bool Has(string text) => name.Contains(text, StringComparison.OrdinalIgnoreCase);
    }
}
