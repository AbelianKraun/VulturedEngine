using System.Numerics;

namespace Vultured;

/// <summary>
/// The state of a named action, from <see cref="InputActions.Action"/>. Read it in <see cref="Behaviour.Update"/>: it
/// changes once per frame, before the scripts. The object stays valid when bindings change, so a script can keep it.
/// </summary>
public sealed class InputAction
{
    // The gap keeps a trigger that trembles around the press point from pressing over and over.
    private const float PressPoint = 0.5f, ReleasePoint = 0.4f;

    private readonly record struct Slot(InputControl? Whole, InputControl? Up, InputControl? Down, InputControl? Left, InputControl? Right,
        float? DeadZone, float Scale)
    {
        public bool Uses(InputDeviceKind device) =>
            Whole?.Device == device || Up?.Device == device || Down?.Device == device || Left?.Device == device || Right?.Device == device;
    }

    private const string MouseMotion = "Mouse/Delta";

    private readonly ScriptEvent<InputAction> _pressed = new(), _released = new(), _changed = new();
    private Slot[] _slots = [];
    private bool _waitForRelease;
    /// <summary>For the role Hold: the button as the device has it, and whether a press left it down.</summary>
    private bool _down, _latched;

    internal InputAction(string name, int? player)
    {
        Name = name;
        Player = player;
        Settings = new(name);
    }

    public string Name { get; }
    /// <summary>The player whose devices drive it, or null for all devices.</summary>
    public int? Player { get; }
    public InputActionType Type => Settings.Type;
    public InputActionRole Role => Settings.Role;
    /// <summary>The set the action is in, or "" once the action is removed from the map.</summary>
    public string Set { get; private set; } = "";
    /// <summary>The bindings in use, with the player's own.</summary>
    public IReadOnlyList<InputBinding> Bindings => Settings.Bindings;

    /// <summary>Went down in this frame.</summary>
    public bool Pressed { get; private set; }
    /// <summary>Went up in this frame, also because its set was switched off.</summary>
    public bool Released { get; private set; }
    /// <summary>Is down: a button, or an axis or vector pushed at least half way.</summary>
    public bool Held { get; private set; }
    /// <summary>Real time the action has been held, 0 in the frame of the press.</summary>
    public float HeldSeconds { get; private set; }
    /// <summary>0 to 1 for a button, the signed number of an axis, the length of a vector.</summary>
    public float Value { get; private set; }
    /// <summary>The vector, X to the right and Y up. For the other types, <see cref="Value"/> in X.</summary>
    public Vector2 Vector { get; private set; }
    /// <summary>The kind of device that last moved the action.</summary>
    public InputDeviceKind? Device { get; private set; }

    /// <summary>
    /// Raised when the action goes down, before the scripts' Update. A handler that a behaviour adds goes away with it.
    /// </summary>
    public event Action<InputAction> WhenPressed { add => _pressed.Add(value); remove => _pressed.Remove(value); }
    /// <summary>Raised when the action goes up, otherwise as <see cref="WhenPressed"/>.</summary>
    public event Action<InputAction> WhenReleased { add => _released.Add(value); remove => _released.Remove(value); }
    /// <summary>Raised when <see cref="Vector"/> changes, otherwise as <see cref="WhenPressed"/>.</summary>
    public event Action<InputAction> WhenChanged { add => _changed.Add(value); remove => _changed.Remove(value); }

    internal InputActionSettings Settings { get; private set; }

    internal void Configure(string set, InputActionSettings settings)
    {
        Set = set;
        Settings = settings;
        _slots = [.. settings.Bindings.Select(binding => new Slot(Control(binding.Path),
            Control(binding.Up), Control(binding.Down), Control(binding.Left ?? binding.Negative), Control(binding.Right ?? binding.Positive),
            binding.DeadZone, binding.Scale))];
        // A finger looks around as the mouse does, unless the map has its own idea of what fingers do to the action.
        if (settings.Role == InputActionRole.Look && !_slots.Any(slot => slot.Uses(InputDeviceKind.Touch)))
            _slots = [.. _slots, .. settings.Bindings
                .Where(binding => binding.Path?.StartsWith(MouseMotion, StringComparison.OrdinalIgnoreCase) == true)
                .Select(binding => new Slot(Control("Touch/Drag" + binding.Path![MouseMotion.Length..]), null, null, null, null, null, binding.Scale))];

        static InputControl? Control(string? path) => string.IsNullOrEmpty(path) ? null : InputControl.Parse(path);
    }

    /// <summary>Ignores a button that is down now until it is up: the press belonged to another set or to a rebind.</summary>
    internal void WaitForRelease() => _waitForRelease = Type == InputActionType.Button;

    /// <summary>
    /// Starts one player's part of <paramref name="shared"/> in the middle of a frame. What was down before counts as
    /// held, not pressed, and waits for its release when the shared action does.
    /// </summary>
    internal void Join(InputAction shared, InputDevices devices, bool enabled, PlayerOptions? options)
    {
        _waitForRelease = shared._waitForRelease;
        (_down, _latched) = (shared._down, shared._latched);
        Update(devices, enabled, 0, options);
        if (!Held || shared.Pressed) return;
        Pressed = false;
        HeldSeconds = shared.HeldSeconds;
    }

    /// <summary>What went down in this frame was down before.</summary>
    internal void GoOn() => Pressed = false;

    /// <summary>Takes the frame's value. Events come later, in <see cref="Raise"/>, when every action has its own.</summary>
    internal void Update(InputDevices devices, bool enabled, float seconds, PlayerOptions? options = null)
    {
        var (value, device) = enabled ? Read(devices, options) : default;
        if (_waitForRelease && enabled)
        {
            if (value.Length() >= ReleasePoint) value = default;
            else _waitForRelease = false;
        }
        value = Latch(value, enabled && Role == InputActionRole.Hold && options?.ToggleHolds == true);
        var held = value.Length() >= (Held ? ReleasePoint : PressPoint);
        Pressed = held && !Held;
        Released = !held && Held;
        HeldSeconds = held && Held ? HeldSeconds + seconds : 0;
        Held = held;
        _moved = value != Vector;
        Vector = value;
        Value = Type == InputActionType.Vector ? value.Length() : value.X;
        if (value != Vector2.Zero) Device = device;
    }

    private Vector2 Latch(Vector2 value, bool toggles)
    {
        if (!toggles)
        {
            (_down, _latched) = (value.Length() >= PressPoint, false);
            return value;
        }
        var down = value.Length() >= (_down ? ReleasePoint : PressPoint);
        if (down && !_down) _latched = !_latched;
        _down = down;
        return _latched ? Vector2.UnitX : Vector2.Zero;
    }

    private bool _moved;

    internal void Raise()
    {
        if (_moved) _changed.Raise(this);
        if (Pressed) _pressed.Raise(this);
        if (Released) _released.Raise(this);
    }

    private (Vector2 Value, InputDeviceKind? Device) Read(InputDevices devices, PlayerOptions? options)
    {
        if (Player is null or 0 && devices.Driven.TryGetValue(Name, out var driven)) return (driven, null);
        (Vector2 Value, InputDeviceKind? Device) best = default;
        foreach (var slot in _slots)
        {
            Vector2 value;
            InputControl? source;
            if (slot.Whole is { } whole)
            {
                source = whole;
                value = whole.Read(devices, Player, slot.DeadZone);
            }
            else
            {
                source = slot.Up ?? slot.Down ?? slot.Left ?? slot.Right;
                value = Limit(new(Part(slot.Right) - Part(slot.Left), Part(slot.Up) - Part(slot.Down)));
            }
            value *= slot.Scale;
            if (options is not null && Role == InputActionRole.Look)
            {
                // Arrow keys have no sensitivity: they are pressed or not.
                if (source?.Device == InputDeviceKind.Gamepad) value *= options.GamepadSensitivity;
                else if (source is { IsRelative: true }) value *= options.MouseSensitivity;
                if (options.InvertLookY && Type == InputActionType.Vector) value.Y = -value.Y;
            }
            if (value.LengthSquared() > best.Value.LengthSquared()) best = (value, source?.Device);

            float Part(InputControl? control) => control is null ? 0 : MathF.Abs(control.Read(devices, Player, slot.DeadZone).X);
        }
        return best;
    }

    /// <summary>The vector shortened to at most 1, so two keys are no faster than one.</summary>
    internal static Vector2 Limit(Vector2 value) => value.LengthSquared() > 1 ? Vector2.Normalize(value) : value;
}

/// <summary>Handlers that run as the behaviour that added them and go away when it stops, since actions outlive scenes.</summary>
internal sealed class ScriptEvent<T>
{
    private readonly List<(Action<T> Handler, SynchronizationContext? Context)> _handlers = [];

    public void Add(Action<T>? handler)
    {
        if (handler is null) return;
        _handlers.RemoveAll(Ended);
        _handlers.Add((handler, SynchronizationContext.Current as ScriptContext));
    }

    public void Remove(Action<T>? handler)
    {
        var index = _handlers.FindLastIndex(entry => entry.Handler == handler);
        if (index >= 0) _handlers.RemoveAt(index);
    }

    public void Raise(T value)
    {
        if (_handlers.Count == 0) return;
        _handlers.RemoveAll(Ended);
        foreach (var entry in _handlers.ToArray())
        {
            if (Ended(entry)) continue;
            using var _ = ScriptContext.Enter(entry.Context ?? SynchronizationContext.Current);
            entry.Handler(value);
        }
    }

    private static bool Ended((Action<T> Handler, SynchronizationContext? Context) entry) => entry.Context is ScriptContext { Ending: true };
}
