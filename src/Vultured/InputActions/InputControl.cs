using System.Numerics;
using System.Text;
using Silk.NET.Input;

namespace Vultured;

public enum InputDeviceKind { KeyboardMouse, Gamepad, Touch }

public enum InputControlKind { Button, Axis, Vector }

/// <summary>The maker's button names a pad carries, for prompts. <see cref="Generic"/> uses the Xbox ones.</summary>
public enum GamepadFamily { Generic, Xbox, PlayStation, Nintendo }

/// <summary>
/// A part of a device that a binding can name: a key, a mouse button or movement, a gamepad button, stick or trigger, a
/// touch gesture or an on-screen control. Vectors and vertical axes point up and to the right, whatever the device reports.
/// </summary>
public sealed class InputControl
{
    private const string StickPrefix = "Touch/Stick:", StickXPrefix = "Touch/StickX:", StickYPrefix = "Touch/StickY:", ButtonPrefix = "Touch/Button:";

    private static readonly InputControl[] Table = [.. Create()];
    private static readonly Dictionary<string, InputControl> ByPath = Table.ToDictionary(control => control.Path, StringComparer.OrdinalIgnoreCase);

    private readonly Func<InputDevices, int?, float?, Vector2> _read;
    private readonly string _name;

    private InputControl(string path, string name, InputDeviceKind device, InputControlKind kind, Func<InputDevices, int?, float?, Vector2> read,
        bool relative = false, bool bindable = true)
    {
        Path = path;
        _name = name;
        Device = device;
        Kind = kind;
        IsRelative = relative;
        CanListen = bindable;
        _read = read;
    }

    /// <summary>What a binding stores, such as <c>Pad/LeftStick</c>.</summary>
    public string Path { get; }
    public InputDeviceKind Device { get; }
    public InputControlKind Kind { get; }
    /// <summary>Gives how far something moved since the last frame, in pixels, notches or a share, and not a position from -1 to 1.</summary>
    public bool IsRelative { get; }
    /// <summary>Whether a rebind that waits for the player's next input can pick it.</summary>
    internal bool CanListen { get; }

    /// <summary>Every control but the on-screen ones, whose names the game chooses.</summary>
    public static IReadOnlyList<InputControl> All => Table;

    public static bool TryParse(string? path, out InputControl control)
    {
        control = null!;
        if (path is null) return false;
        if (ByPath.TryGetValue(path, out control!)) return true;
        // Silk has two names for the digits.
        if (path.StartsWith("Key/D", StringComparison.OrdinalIgnoreCase) && path.Length == 6 && char.IsAsciiDigit(path[5]))
            return ByPath.TryGetValue("Key/Number" + path[5], out control!);
        return OnScreen(path, out control);
    }

    /// <exception cref="ArgumentException">No control has this path.</exception>
    public static InputControl Parse(string path) => TryParse(path, out var control) ? control
        : throw new ArgumentException($"No input control is called '{path}'. Use a path such as Key/Space, Mouse/Left, Pad/A, Pad/LeftStick or Touch/Button:Jump.");

    /// <summary>The text of a prompt, such as "Space", or "Cross" for the lower button of a PlayStation pad.</summary>
    public string DisplayName(GamepadFamily family = GamepadFamily.Generic) => PadName(family) ?? _name;

    /// <summary>
    /// A stable name for the picture of a prompt, in lower case with underscores: <c>key_space</c>, <c>mouse_left</c>,
    /// <c>xbox_a</c>, <c>playstation_cross</c>, <c>touch_swipe_left</c>. Pads of no known maker start with <c>pad</c>.
    /// </summary>
    public string Glyph(GamepadFamily family = GamepadFamily.Generic)
    {
        var slash = Path.IndexOf('/');
        var device = Path[..slash];
        var name = Device == InputDeviceKind.Gamepad ? PadName(family) ?? Path[(slash + 1)..] : Path[(slash + 1)..];
        if (Device == InputDeviceKind.Gamepad && family != GamepadFamily.Generic) device = family.ToString();
        return $"{device}_{Snake(name)}".ToLowerInvariant();
    }

    public override string ToString() => Path;

    internal Vector2 Read(InputDevices devices, int? player, float? deadZone) => _read(devices, player, deadZone);

    /// <summary>Whether the value fits an action of this type, or a part of its composite.</summary>
    internal bool Suits(InputActionType type, string? part) =>
        part is null && type == InputActionType.Vector ? Kind == InputControlKind.Vector : Kind != InputControlKind.Vector;

    private static bool OnScreen(string path, out InputControl control)
    {
        control = null!;
        foreach (var prefix in (ReadOnlySpan<string>)[StickPrefix, StickXPrefix, StickYPrefix, ButtonPrefix])
        {
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var name = path[prefix.Length..];
            if (string.IsNullOrWhiteSpace(name) || name != name.Trim() || name.Length > 64) return false;
            control = prefix switch
            {
                StickPrefix => new(prefix + name, name, InputDeviceKind.Touch, InputControlKind.Vector, (d, player, _) => d.OnScreen(player, name)),
                StickXPrefix => new(prefix + name, name, InputDeviceKind.Touch, InputControlKind.Axis, (d, player, _) => new(d.OnScreen(player, name).X, 0)),
                StickYPrefix => new(prefix + name, name, InputDeviceKind.Touch, InputControlKind.Axis, (d, player, _) => new(d.OnScreen(player, name).Y, 0)),
                _ => new(prefix + name, name, InputDeviceKind.Touch, InputControlKind.Button, (d, player, _) => new(d.OnScreen(player, name).Length(), 0)),
            };
            return true;
        }
        return false;
    }

    // Buttons come before triggers, and those before stick directions, so listening prefers the plainest control that moved.
    private static IEnumerable<InputControl> Create()
    {
        foreach (var key in Enum.GetValues<Key>().Distinct().Where(key => key != Key.Unknown))
        {
            var name = key is >= Key.Number0 and <= Key.Number9 ? $"Number{key - Key.Number0}" : key.ToString();
            yield return new($"Key/{name}", KeyName(key, name), InputDeviceKind.KeyboardMouse, InputControlKind.Button, (d, player, _) => On(d.Key(player, key)));
        }
        foreach (var button in Enum.GetValues<MouseButton>().Distinct().Where(button => button != MouseButton.Unknown))
            yield return new($"Mouse/{button}", button <= MouseButton.Middle ? $"{button} Mouse Button" : $"Mouse Button {(int)button + 1}",
                InputDeviceKind.KeyboardMouse, InputControlKind.Button, (d, player, _) => On(d.Button(player, button)));
        yield return Moved("Mouse/Delta", "Mouse", InputDeviceKind.KeyboardMouse, InputControlKind.Vector, d => d.MouseDelta);
        yield return Moved("Mouse/DeltaX", "Mouse Left/Right", InputDeviceKind.KeyboardMouse, InputControlKind.Axis, d => new(d.MouseDelta.X, 0));
        yield return Moved("Mouse/DeltaY", "Mouse Up/Down", InputDeviceKind.KeyboardMouse, InputControlKind.Axis, d => new(d.MouseDelta.Y, 0));
        yield return Moved("Mouse/Scroll", "Mouse Wheel", InputDeviceKind.KeyboardMouse, InputControlKind.Axis, d => new(d.Scroll, 0));

        foreach (var button in Enum.GetValues<ButtonName>().Distinct().Where(button => button != ButtonName.Unknown))
        {
            // The enum calls the click of a stick by the name of the stick.
            var name = button is ButtonName.LeftStick or ButtonName.RightStick ? $"{button}Press" : button.ToString();
            yield return Pad(name, InputControlKind.Button, (pad, _) => On(GamepadActions.Pressed(pad, button)));
        }
        for (var side = 0; side < 2; side++)
        {
            var index = side;
            yield return Pad($"{Side(side)}Trigger", InputControlKind.Axis, (pad, zone) =>
                new(GamepadActions.ApplyDeadZone(GamepadActions.Trigger(pad, index), zone ?? GamepadActions.TriggerDeadZone), 0));
        }
        for (var side = 0; side < 2; side++)
        {
            var index = side;
            var stick = $"{Side(side)}Stick";
            yield return Pad($"{stick}Up", InputControlKind.Button, (pad, zone) => new(MathF.Max(0, Stick(pad, index, zone).Y), 0));
            yield return Pad($"{stick}Down", InputControlKind.Button, (pad, zone) => new(MathF.Max(0, -Stick(pad, index, zone).Y), 0));
            yield return Pad($"{stick}Left", InputControlKind.Button, (pad, zone) => new(MathF.Max(0, -Stick(pad, index, zone).X), 0));
            yield return Pad($"{stick}Right", InputControlKind.Button, (pad, zone) => new(MathF.Max(0, Stick(pad, index, zone).X), 0));
            yield return Pad(stick, InputControlKind.Vector, (pad, zone) => Stick(pad, index, zone));
            yield return Pad($"{stick}X", InputControlKind.Axis, (pad, zone) => new(Stick(pad, index, zone).X, 0));
            yield return Pad($"{stick}Y", InputControlKind.Axis, (pad, zone) => new(Stick(pad, index, zone).Y, 0));
        }
        yield return Pad("DPad", InputControlKind.Vector, (pad, _) => InputAction.Limit(new(
            Held(pad, ButtonName.DPadRight) - Held(pad, ButtonName.DPadLeft), Held(pad, ButtonName.DPadUp) - Held(pad, ButtonName.DPadDown))));

        yield return Gesture("Tap", InputControlKind.Button, d => On(d.Tapped), relative: false);
        yield return Gesture("SwipeUp", InputControlKind.Button, d => On(d.Swipe.Y > 0), relative: false);
        yield return Gesture("SwipeDown", InputControlKind.Button, d => On(d.Swipe.Y < 0), relative: false);
        yield return Gesture("SwipeLeft", InputControlKind.Button, d => On(d.Swipe.X < 0), relative: false);
        yield return Gesture("SwipeRight", InputControlKind.Button, d => On(d.Swipe.X > 0), relative: false);
        yield return Gesture("Drag", InputControlKind.Vector, d => d.Drag, relative: true);
        yield return Gesture("DragX", InputControlKind.Axis, d => new(d.Drag.X, 0), relative: true);
        yield return Gesture("DragY", InputControlKind.Axis, d => new(d.Drag.Y, 0), relative: true);
        yield return Gesture("Pinch", InputControlKind.Axis, d => new(d.Pinch, 0), relative: true);

        static InputControl Moved(string path, string name, InputDeviceKind device, InputControlKind kind, Func<InputDevices, Vector2> read) =>
            new(path, name, device, kind, (d, player, _) => player is null or 0 ? read(d) : default, relative: true, bindable: false);
        static InputControl Gesture(string name, InputControlKind kind, Func<InputDevices, Vector2> read, bool relative) =>
            new($"Touch/{name}", Words(name), InputDeviceKind.Touch, kind, (d, player, _) => player is null or 0 ? read(d) : default, relative, bindable: !relative);
        static InputControl Pad(string name, InputControlKind kind, Func<IGamepad, float?, Vector2> read) =>
            new($"Pad/{name}", Words(name), InputDeviceKind.Gamepad, kind, (d, player, zone) => d.Pad(player, read, zone));
        static string Side(int side) => side == 0 ? "Left" : "Right";
        static float Held(IGamepad pad, ButtonName button) => GamepadActions.Pressed(pad, button) ? 1 : 0;
        static Vector2 On(bool down) => new(down ? 1 : 0, 0);
        static Vector2 Stick(IGamepad pad, int index, float? zone)
        {
            var stick = GamepadActions.Stick(pad, index);
            return GamepadActions.RadialDeadZone(new(stick.X, -stick.Y), zone ?? GamepadActions.StickDeadZone);
        }
    }

    private static string KeyName(Key key, string name) => key switch
    {
        >= Key.Number0 and <= Key.Number9 => ((int)(key - Key.Number0)).ToString(),
        >= Key.Keypad0 and <= Key.Keypad9 => $"Numpad {key - Key.Keypad0}",
        Key.Apostrophe => "'",
        Key.Comma => ",",
        Key.Minus => "-",
        Key.Period => ".",
        Key.Slash => "/",
        Key.BackSlash => "\\",
        Key.Semicolon => ";",
        Key.Equal => "=",
        Key.LeftBracket => "[",
        Key.RightBracket => "]",
        Key.GraveAccent => "`",
        Key.ShiftLeft => "Left Shift",
        Key.ShiftRight => "Right Shift",
        Key.ControlLeft => "Left Ctrl",
        Key.ControlRight => "Right Ctrl",
        Key.AltLeft => "Left Alt",
        Key.AltRight => "Right Alt",
        Key.Up or Key.Down or Key.Left or Key.Right => $"{name} Arrow",
        _ => Words(name).Replace("Keypad", "Numpad"),
    };

    private string? PadName(GamepadFamily family)
    {
        if (Device != InputDeviceKind.Gamepad) return null;
        var name = Path["Pad/".Length..];
        // Buttons are named by position, so A is the lower one whatever is printed on it.
        return (family, name) switch
        {
            (GamepadFamily.PlayStation, "A") => "Cross",
            (GamepadFamily.PlayStation, "B") => "Circle",
            (GamepadFamily.PlayStation, "X") => "Square",
            (GamepadFamily.PlayStation, "Y") => "Triangle",
            (GamepadFamily.PlayStation, "LeftBumper") => "L1",
            (GamepadFamily.PlayStation, "RightBumper") => "R1",
            (GamepadFamily.PlayStation, "LeftTrigger") => "L2",
            (GamepadFamily.PlayStation, "RightTrigger") => "R2",
            (GamepadFamily.PlayStation, "LeftStickPress") => "L3",
            (GamepadFamily.PlayStation, "RightStickPress") => "R3",
            (GamepadFamily.PlayStation, "Back") => "Share",
            (GamepadFamily.PlayStation, "Start") => "Options",
            (GamepadFamily.Nintendo, "A") => "B",
            (GamepadFamily.Nintendo, "B") => "A",
            (GamepadFamily.Nintendo, "X") => "Y",
            (GamepadFamily.Nintendo, "Y") => "X",
            (GamepadFamily.Nintendo, "LeftBumper") => "L",
            (GamepadFamily.Nintendo, "RightBumper") => "R",
            (GamepadFamily.Nintendo, "LeftTrigger") => "ZL",
            (GamepadFamily.Nintendo, "RightTrigger") => "ZR",
            (GamepadFamily.Nintendo, "Back") => "Minus",
            (GamepadFamily.Nintendo, "Start") => "Plus",
            _ => null,
        };
    }

    private static string Words(string name) => Split(name, ' ').Replace("D Pad", "D-Pad");
    private static string Snake(string name) => Split(name, '_').Replace("D_Pad", "DPad").Replace(':', '_').Replace(' ', '_');

    private static string Split(string name, char separator)
    {
        var text = new StringBuilder();
        for (var index = 0; index < name.Length; index++)
        {
            if (index > 0 && char.IsAsciiLetterUpper(name[index]) && char.IsAsciiLetterOrDigit(name[index - 1])) text.Append(separator);
            text.Append(name[index]);
        }
        return text.ToString();
    }
}
