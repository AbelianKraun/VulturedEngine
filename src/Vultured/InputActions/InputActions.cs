using System.Numerics;
using Silk.NET.Input;
using Vultured.Ui;

namespace Vultured;

/// <summary>The text of a prompt and the ids of its pictures, one per control.</summary>
public sealed record InputPrompt(string Text, IReadOnlyList<string> Glyphs);

/// <summary>
/// The named actions of a game, as <c>App.Input</c>: <c>App.Input.Action("Jump").Pressed</c>, <c>App.Input.Vector("Move")</c>.
/// Every scene of a session shares them. They come from the <see cref="InputActionMap"/> of the project settings or from
/// <see cref="Load"/>, and follow keyboard, mouse, gamepads and touch through the same names. The raw devices stay
/// available as <see cref="Behaviour.Input"/>.
/// </summary>
public sealed class InputActions : IDisposable
{
    /// <summary>The section of the player's settings that holds the bindings the player changed.</summary>
    internal const string SettingsSection = "vultured.input";

    private readonly Func<SaveSection>? _settings;
    private readonly SaveSection _unsaved = new([]);
    private readonly Dictionary<(string Name, int Player), InputAction> _actions = [];
    private readonly Dictionary<string, bool> _sets = new(StringComparer.Ordinal);
    private readonly ScriptEvent<InputGamepad> _connected = new(), _disconnected = new();
    private readonly ScriptEvent<InputDeviceKind> _deviceChanged = new();
    private InputRebind? _rebind;
    private InputGamepad? _lastPad;
    private bool _disposed;
    private readonly List<InputGamepad> _arrived = [], _left = [];
    private readonly List<InputAction> _raising = [];

    /// <param name="context">The devices, or null for none.</param>
    /// <param name="map">The actions to start with.</param>
    /// <param name="settings">Where the player's own bindings are kept. Without it they last as long as this object.</param>
    public InputActions(IInputContext? context, InputActionMap? map = null, Func<SaveSection>? settings = null) : this(context, map, settings, new()) { }

    internal InputActions(IInputContext? context, InputActionMap? map, Func<SaveSection>? settings, InputHost host)
    {
        _settings = settings;
        var gui = _gui = host.Gui;
        Devices = new(context, host with
        {
            // A prompt that waits for a key is often a dialog, which would otherwise keep the keys for itself.
            KeyboardBlocked = () => _rebind is null && host.KeyboardBlocked?.Invoke() == true,
            PointerBlocked = () => _rebind is null || gui is null ? host.PointerBlocked?.Invoke() == true : gui.Hovered?.Focusable == true,
            GamepadBlocked = () => _rebind is null && (host.GamepadBlocked?.Invoke() == true || gui?.WantsGamepad == true),
        });
        Load(map ?? new());
    }

    internal InputDevices Devices { get; }
    /// <summary>The player's sensitivity, inverted Y and toggled holds, for the actions with a role. Null applies none.</summary>
    internal PlayerOptions? Options { get; set; }
    private readonly Gui? _gui;

    /// <summary>The actions as authored, without the player's own bindings. See <see cref="Load"/>.</summary>
    public InputActionMap Map { get; private set; } = new();

    /// <summary>The state of an action.</summary>
    /// <param name="player">
    /// Null reads all devices. 0 reads the keyboard, mouse, touch and first gamepad, and a higher number only that player's gamepad.
    /// </param>
    /// <exception cref="ArgumentException">The map has no such action.</exception>
    public InputAction Action(string name, int? player = null) => Find(name, player)
        ?? throw new ArgumentException($"There is no input action '{name}'. The map has {(Map.Sets.Any(set => set.Actions.Length > 0)
            ? string.Join(", ", Map.Sets.SelectMany(set => set.Actions).Select(action => action.Name)) : "no actions")}.", nameof(name));

    /// <summary>As <see cref="Action"/>, or null when the map has no such action.</summary>
    public InputAction? Find(string name, int? player = null)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (player < 0) throw new ArgumentOutOfRangeException(nameof(player), player, "Players count from 0.");
        if (_actions.TryGetValue((name, player ?? -1), out var action)) return action.Set.Length > 0 ? action : null;
        if (player is null || !_actions.TryGetValue((name, -1), out var shared) || shared.Set.Length == 0) return null;
        action = new(name, player);
        action.Configure(shared.Set, shared.Settings);
        action.Join(shared, Devices, IsActive(action), Options);
        _actions.Add((name, player.Value), action);
        return action;
    }

    /// <summary>The value of a vector action, X to the right and Y up.</summary>
    /// <exception cref="ArgumentException">The map has no such action.</exception>
    public Vector2 Vector(string name, int? player = null) => Action(name, player).Vector;

    /// <summary>Holds an action at a value from the next frame, or gives it back to its devices when <paramref name="value"/> is null.</summary>
    /// <exception cref="ArgumentException">The map has no such action.</exception>
    internal void Drive(string name, Vector2? value)
    {
        _ = Action(name);
        if (value is { } held) Devices.Driven[name] = held;
        else Devices.Driven.Remove(name);
    }

    /// <summary>Every action, and those of single players once somebody asked for them.</summary>
    internal IReadOnlyCollection<InputAction> Actions => _actions.Values;

    /// <summary>Replaces every action, for a game without a map in its project settings or with several. The player's own bindings apply again.</summary>
    /// <exception cref="ArgumentException">The map is not valid.</exception>
    public void Load(InputActionMap map)
    {
        ArgumentNullException.ThrowIfNull(map);
        map.Validate();
        _sets.Clear();
        Use(map);
    }

    /// <summary>Adds an action, or replaces the one of that name. See <see cref="InputActionMap.With"/> for its set.</summary>
    /// <exception cref="ArgumentException">The action is not valid.</exception>
    public InputAction SetAction(InputActionSettings action, string? set = null)
    {
        Use(Map.With(action, set));
        return Action(action.Name);
    }

    /// <summary>Removes an action. A script that kept it reads zero from now on.</summary>
    public bool RemoveAction(string name)
    {
        if (Find(name) is null) return false;
        Use(Map.Without(name));
        return true;
    }

    private void Use(InputActionMap map)
    {
        _rebind?.Cancel();
        Map = map;
        foreach (var set in map.Sets) _sets.TryAdd(set.Name, set.Enabled);
        foreach (var name in _sets.Keys.Where(name => !map.Sets.Any(set => set.Name == name)).ToArray()) _sets.Remove(name);
        Refresh();
    }

    /// <summary>Gives every action its bindings: the authored ones with the player's own on top.</summary>
    private void Refresh()
    {
        var known = new HashSet<string>(StringComparer.Ordinal);
        foreach (var set in Map.Sets)
            foreach (var authored in set.Actions)
            {
                known.Add(authored.Name);
                var action = WithSaved(authored);
                if (!_actions.ContainsKey((authored.Name, -1))) _actions.Add((authored.Name, -1), new(authored.Name, null));
                foreach (var (key, state) in _actions)
                    if (key.Name == authored.Name) state.Configure(set.Name, action);
            }
        foreach (var (key, state) in _actions)
            if (!known.Contains(key.Name)) state.Configure("", new(key.Name));
    }

    // Action sets

    /// <summary>Switches a set on or off from the next frame. A button that is down when its set comes on counts once it is pressed again.</summary>
    /// <exception cref="ArgumentException">The map has no such set.</exception>
    public void EnableSet(string name, bool enabled = true)
    {
        if (IsSetEnabled(name) == enabled) return;
        _sets[name] = enabled;
        if (!enabled) return;
        foreach (var action in _actions.Values)
            if (action.Set == name) action.WaitForRelease();
    }

    /// <summary>Switches this set on and all others off, such as "Menu" while the game is paused.</summary>
    /// <exception cref="ArgumentException">The map has no such set.</exception>
    public void UseSet(string name)
    {
        EnableSet(name);
        foreach (var other in _sets.Keys.ToArray())
            if (other != name) EnableSet(other, false);
    }

    /// <exception cref="ArgumentException">The map has no such set.</exception>
    public bool IsSetEnabled(string name) => _sets.TryGetValue(name, out var enabled) ? enabled
        : throw new ArgumentException($"There is no action set '{name}'. The map has {(_sets.Count > 0 ? string.Join(", ", _sets.Keys) : "no sets")}.", nameof(name));

    private bool IsActive(InputAction action) => _rebind is null && _sets.GetValueOrDefault(action.Set);

    // Devices

    /// <summary>The kind of device used last, for prompts that follow the player; null before the first input.</summary>
    public InputDeviceKind? ActiveDevice { get; private set; }
    public event Action<InputDeviceKind> ActiveDeviceChanged { add => _deviceChanged.Add(value); remove => _deviceChanged.Remove(value); }

    /// <summary>The connected gamepads, in the order of their players.</summary>
    public IReadOnlyList<InputGamepad> Gamepads => [.. Devices.Pads.OfType<InputGamepad>()];
    public InputGamepad? Gamepad(int player) => player >= 0 && player < Devices.Pads.Count ? Devices.Pads[player] : null;

    /// <summary>Raised for a pad that appears while the game runs, not for those already there. A handler that a behaviour adds goes away with it.</summary>
    public event Action<InputGamepad> GamepadConnected { add => _connected.Add(value); remove => _connected.Remove(value); }
    /// <summary>Raised when a pad is gone. The next pad to connect gets its player number.</summary>
    public event Action<InputGamepad> GamepadDisconnected { add => _disconnected.Add(value); remove => _disconnected.Remove(value); }

    /// <summary>The fingers on the screen, those on on-screen controls included. Empty without a touch screen.</summary>
    public IReadOnlyList<InputTouch> Touches => Devices.Touches;
    /// <summary>Whether the device has a touch screen, as far as is known.</summary>
    public bool HasTouch => Devices.HasTouch;

    /// <summary>
    /// Shakes a gamepad for <paramref name="seconds"/> of real time, replacing the rumble that runs. False when no pad can:
    /// the desktop window backend offers no motors, and browsers differ.
    /// </summary>
    /// <param name="low">Strength of the heavy motor, 0 to 1.</param>
    /// <param name="high">Strength of the light motor, 0 to 1.</param>
    /// <param name="player">The pad of one player, or every pad when null.</param>
    public bool Rumble(float seconds, float low, float high, int? player = null)
    {
        if (!float.IsFinite(seconds) || seconds < 0) throw new ArgumentOutOfRangeException(nameof(seconds), seconds, "The time must be zero or a positive number of seconds.");
        if (!float.IsFinite(low) || !float.IsFinite(high)) throw new ArgumentException("The strengths must be finite numbers.");
        var any = false;
        foreach (var pad in Devices.Pads)
        {
            if (pad is not { CanRumble: true } || player is not null && pad.Player != player) continue;
            pad.RumbleSeconds = seconds;
            if (seconds > 0) pad.SetMotors(Math.Clamp(low, 0, 1), Math.Clamp(high, 0, 1));
            else pad.SetMotors(0, 0);
            any = true;
        }
        return any;
    }

    public void StopRumble(int? player = null) => Rumble(0, 0, 0, player);

    // Rebinding

    /// <summary>The rebind that listens now, or null.</summary>
    public InputRebind? Rebinding => _rebind;

    /// <summary>
    /// Waits for the player's next input and binds it to the action, in place of what <paramref name="binding"/> and
    /// <paramref name="part"/> hold. Actions read zero while it listens. The result is saved with the player's settings.
    /// </summary>
    /// <param name="binding">Position in <see cref="InputAction.Bindings"/>; one past the end adds a binding.</param>
    /// <param name="part">A part of a composite, such as "up", or null for a binding with a single control.</param>
    /// <param name="device">The kind of device to listen to. Null keeps the kind the binding has now.</param>
    /// <param name="cancel">The control that gives up, or null for none.</param>
    /// <param name="share">False refuses a control that another action uses, instead of reporting the conflict.</param>
    /// <param name="timeout">Real seconds after which it gives up, for a player whose device has no control left to cancel with.</param>
    /// <exception cref="ArgumentException">There is no such action, binding or part.</exception>
    public InputRebind Rebind(string action, int binding = 0, string? part = null, InputDeviceKind? device = null, string? cancel = "Key/Escape", bool share = true,
        float timeout = float.PositiveInfinity)
    {
        if (!(timeout > 0)) throw new ArgumentOutOfRangeException(nameof(timeout), timeout, "The timeout must be a positive number of seconds.");
        var target = Action(action);
        CheckSlot(target, binding, part);
        var current = binding < target.Bindings.Count ? target.Bindings[binding].Part(part) : null;
        device ??= InputControl.TryParse(current, out var control) ? control.Device : ActiveDevice ?? InputDeviceKind.KeyboardMouse;
        _rebind?.Cancel();
        if (_gui is not null) _gui.KeysTaken = true;
        return _rebind = new(this, target, binding, part, device.Value, cancel is null ? null : InputControl.Parse(cancel), share, timeout);
    }

    internal void Finish(InputRebind rebind)
    {
        if (_rebind != rebind) return;
        _rebind = null;
        if (_gui is not null) _gui.KeysTaken = false;
        foreach (var action in _actions.Values) action.WaitForRelease();
    }

    /// <summary>Binds a control, or none when <paramref name="path"/> is null, saves it with the player's settings and reports who else uses it.</summary>
    /// <param name="binding">Position in <see cref="InputAction.Bindings"/>; one past the end adds a binding.</param>
    /// <exception cref="ArgumentException">There is no such action, binding, part or control, or the control does not suit the action.</exception>
    public IReadOnlyList<InputConflict> Bind(string action, int binding, string? path, string? part = null)
    {
        var target = Action(action);
        CheckSlot(target, binding, part);
        InputActionMap.CheckControl(target.Settings, part, path);
        if (path is not null) path = InputControl.Parse(path).Path;
        var authored = Map.Find(action)!.Bindings;
        var key = part is null ? $"{binding}" : $"{binding}.{part}";
        var saved = Saved.Section(action);
        if (binding < authored.Length && string.Equals(authored[binding].Part(part), path, StringComparison.OrdinalIgnoreCase)) saved.Remove(key);
        else if (path is null && binding >= authored.Length && binding == target.Bindings.Count - 1) saved.Remove(key);
        else saved.Set(key, path ?? "");
        if (saved.Keys.Count == 0) Saved.Remove(action);
        Refresh();
        return FindConflicts(action, binding, part, path);
    }

    /// <summary>Forgets the player's own bindings of one action, or of all when <paramref name="action"/> is null.</summary>
    public void ResetBindings(string? action = null)
    {
        _rebind?.Cancel();
        if (action is null) Saved.Clear();
        else Saved.Remove(Action(action).Name);
        Refresh();
    }

    /// <summary>The other places that use the control, in the action's set and in sets that are on together with it.</summary>
    public IReadOnlyList<InputConflict> FindConflicts(string action, int binding, string? part, string? path)
    {
        if (string.IsNullOrEmpty(path)) return [];
        var set = Action(action).Set;
        var found = new List<InputConflict>();
        foreach (var other in _actions.Values)
        {
            if (other.Player is not null || other.Set.Length == 0) continue;
            if (other.Set != set && !(IsSetEnabled(set) && IsSetEnabled(other.Set))) continue;
            for (var index = 0; index < other.Bindings.Count; index++)
                foreach (var candidate in (IEnumerable<string?>)[null, .. InputBinding.PartNames])
                    if (string.Equals(other.Bindings[index].Part(candidate), path, StringComparison.OrdinalIgnoreCase)
                        && (other.Name != action || index != binding || candidate != part))
                        found.Add(new(other.Name, index, candidate));
        }
        return found;
    }

    private static void CheckSlot(InputAction action, int binding, string? part)
    {
        if (binding < 0 || binding > action.Bindings.Count)
            throw new ArgumentException($"'{action.Name}' has {action.Bindings.Count} bindings, so {binding} is not one of them.");
        if (part is not null && Array.IndexOf(InputActionMap.Parts(action.Type), part) < 0)
            throw new ArgumentException($"'{action.Name}' is a {action.Type} action, which has no part '{part}'.");
        if (binding == action.Bindings.Count) return;
        var current = action.Bindings[binding];
        if (part is null && current.IsComposite)
            throw new ArgumentException($"Binding {binding} of '{action.Name}' is a composite. Name one of its parts: {string.Join(", ", InputActionMap.Parts(action.Type))}.");
        if (part is not null && current.Path is not null)
            throw new ArgumentException($"Binding {binding} of '{action.Name}' has a single control and no part '{part}'.");
    }

    private SaveSection Saved => (_settings?.Invoke() ?? _unsaved).Section(SettingsSection);

    private InputActionSettings WithSaved(InputActionSettings authored)
    {
        var settings = _settings?.Invoke() ?? _unsaved;
        try
        {
            // Reading must not create the section, or every game would write settings it does not have.
            if (!settings.Has(SettingsSection) || !Saved.Has(authored.Name)) return authored;
            var saved = Saved.Section(authored.Name);
            var bindings = authored.Bindings.ToList();
            foreach (var key in saved.Keys.OrderBy(key => int.TryParse(key.Split('.')[0], out var number) ? number : int.MaxValue))
            {
                var parts = key.Split('.');
                var part = parts.Length > 1 ? parts[1] : null;
                var path = saved.Get(key, "") is { Length: > 0 } text ? text : null;
                try
                {
                    if (!int.TryParse(parts[0], out var index) || index < 0 || index > bindings.Count) throw new ArgumentException($"there is no binding {parts[0]}");
                    var binding = (index < bindings.Count ? bindings[index] : new()).With(part, path);
                    InputActionMap.Check(authored, binding);
                    if (index < bindings.Count) bindings[index] = binding;
                    else bindings.Add(binding);
                }
                catch (ArgumentException error) { Log.Warning($"The saved binding {key} of the input action '{authored.Name}' is ignored: {error.Message}"); }
            }
            return authored with { Bindings = [.. bindings] };
        }
        catch (InvalidOperationException error)
        {
            Log.Warning($"The saved bindings of the input action '{authored.Name}' are ignored: {error.Message}");
            return authored;
        }
    }

    // Prompts

    /// <summary>
    /// What to show for an action: the first binding for the device in use, or for <paramref name="device"/>, with the names
    /// of the player's gamepad. Null when that device has none.
    /// </summary>
    /// <exception cref="ArgumentException">The map has no such action.</exception>
    public InputPrompt? Prompt(string action, InputDeviceKind? device = null)
    {
        device ??= ActiveDevice ?? InputDeviceKind.KeyboardMouse;
        var family = (_lastPad ?? Gamepads.FirstOrDefault())?.Family ?? GamepadFamily.Generic;
        foreach (var binding in Action(action).Bindings)
        {
            var controls = (binding.IsComposite ? InputBinding.PartNames.Select(binding.Part) : [binding.Path])
                .Where(path => !string.IsNullOrEmpty(path)).Select(path => InputControl.Parse(path!)).ToArray();
            if (controls.Length > 0 && controls[0].Device == device)
                return new(string.Join(" / ", controls.Select(control => control.DisplayName(family))), [.. controls.Select(control => control.Glyph(family))]);
        }
        return null;
    }

    /// <summary>
    /// Forgets the taps, the wheel and the mouse movement since the last <see cref="Update"/>. A host calls it for each
    /// frame of a paused game, so they do not all arrive in the first frame after the pause.
    /// </summary>
    public void Skip() => Devices.Skip();

    /// <summary>The game goes on from the middle of another: what is down in the first frame was pressed before, and only held now.</summary>
    internal void GoOn() => _goesOn = true;
    private bool _goesOn;

    /// <summary>Reads the devices for a new frame, before the scripts. A host that runs scenes itself calls it once per frame.</summary>
    /// <param name="seconds">Real time since the last call.</param>
    public void Update(float seconds)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _arrived.Clear();
        _left.Clear();
        Devices.Update(seconds, _arrived, _left);
        for (var index = 0; index < Devices.Pads.Count; index++)
        {
            if (Devices.Pads[index] is not { } pad) continue;
            if (pad.RumbleSeconds > 0 && (pad.RumbleSeconds -= seconds) <= 0) pad.SetMotors(0, 0);
        }
        if (_lastPad is { IsConnected: false }) _lastPad = null;
        var changed = Devices.Activity is { } device && device != ActiveDevice;
        if (changed) ActiveDevice = Devices.Activity;
        if (Devices.LastPad is { } used) _lastPad = used;

        _rebind?.Listen(seconds);
        foreach (var action in _actions.Values)
        {
            action.Update(Devices, IsActive(action), seconds, Options);
            if (_goesOn) action.GoOn();
        }
        _goesOn = false;

        // Handlers may load another map or ask for a player's action, so they run over a copy.
        foreach (var pad in _left) _disconnected.Raise(pad);
        foreach (var pad in _arrived) _connected.Raise(pad);
        if (changed) _deviceChanged.Raise(ActiveDevice!.Value);
        _raising.Clear();
        foreach (var action in _actions.Values) _raising.Add(action);
        foreach (var action in _raising) action.Raise();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_rebind is not null && _gui is not null) _gui.KeysTaken = false;
        Devices.Dispose();
    }
}
