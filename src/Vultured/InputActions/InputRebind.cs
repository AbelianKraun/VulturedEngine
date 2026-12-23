namespace Vultured;

public enum InputRebindState
{
    /// <summary>Waits for the player to press something. Actions read zero meanwhile.</summary>
    Listening,
    /// <summary>The control is bound and saved. <see cref="InputRebind.Conflicts"/> lists what else uses it.</summary>
    Bound,
    /// <summary>The control is taken and the rebind was asked not to share it; nothing changed.</summary>
    Refused,
    Canceled,
}

/// <summary>A place another action uses the same control, in the same set or in one that is on at the same time.</summary>
public sealed record InputConflict(string Action, int Binding, string? Part);

/// <summary>
/// A wait for the player's next input, from <see cref="InputActions.Rebind"/>. Check <see cref="State"/> each frame, wait
/// with <c>await App.Until(() => rebind.State != InputRebindState.Listening)</c>, or handle <see cref="Completed"/>.
/// </summary>
public sealed class InputRebind
{
    private readonly ScriptEvent<InputRebind> _completed = new();
    private readonly InputActions _owner;
    private readonly InputControl? _cancel;
    private readonly bool _share;
    private readonly HashSet<InputControl> _down;
    private readonly string? _previous;

    internal InputRebind(InputActions owner, InputAction action, int binding, string? part, InputDeviceKind device, InputControl? cancel, bool share, float timeout)
    {
        _owner = owner;
        Action = action;
        Binding = binding;
        Part = part;
        Device = device;
        _cancel = cancel;
        _share = share;
        SecondsLeft = timeout;
        _previous = binding < action.Bindings.Count ? action.Bindings[binding].Part(part) : null;
        // What is down already, such as the key that asked for the rebind, must come up before it counts.
        _down = [.. InputControl.All.Where(IsDown)];
    }

    public InputAction Action { get; }
    public int Binding { get; }
    public string? Part { get; }
    /// <summary>The only kind of device listened to.</summary>
    public InputDeviceKind Device { get; }
    public InputRebindState State { get; private set; }
    /// <summary>Real time until it gives up, or infinity without a timeout.</summary>
    public float SecondsLeft { get; private set; }
    /// <summary>The control that was bound before, or null.</summary>
    public string? Previous => _previous;
    /// <summary>The control the player used, once there is one.</summary>
    public string? Path { get; private set; }
    public IReadOnlyList<InputConflict> Conflicts { get; private set; } = [];

    /// <summary>Raised once when the wait ends, whatever the outcome. A handler that a behaviour adds goes away with it.</summary>
    public event Action<InputRebind> Completed { add => _completed.Add(value); remove => _completed.Remove(value); }

    /// <summary>Stops listening and changes nothing. No effect once the wait is over.</summary>
    public void Cancel() => End(InputRebindState.Canceled);

    /// <summary>Puts back the control that was bound before, for a player who declines a conflict.</summary>
    public void Undo()
    {
        if (State != InputRebindState.Bound) return;
        _owner.Bind(Action.Name, Binding, _previous, Part);
        End(InputRebindState.Canceled, again: true);
    }

    internal void Listen(float seconds)
    {
        if ((SecondsLeft -= seconds) <= 0)
        {
            Cancel();
            return;
        }
        _down.RemoveWhere(control => !IsDown(control));
        if (_cancel is not null && !_down.Contains(_cancel) && IsDown(_cancel))
        {
            Cancel();
            return;
        }
        foreach (var control in InputControl.All)
        {
            if (control.Device != Device || !control.CanListen || !control.Suits(Action.Type, Part) || _down.Contains(control) || !IsDown(control)) continue;
            Path = control.Path;
            Conflicts = _owner.FindConflicts(Action.Name, Binding, Part, control.Path);
            if (Conflicts.Count > 0 && !_share)
            {
                End(InputRebindState.Refused);
                return;
            }
            _owner.Bind(Action.Name, Binding, control.Path, Part);
            End(InputRebindState.Bound);
            return;
        }
    }

    private bool IsDown(InputControl control) => control.Read(_owner.Devices, Action.Player, 0).Length() >= 0.6f;

    private void End(InputRebindState state, bool again = false)
    {
        if (State != InputRebindState.Listening && !again) return;
        State = state;
        if (again) return;
        _owner.Finish(this);
        _completed.Raise(this);
    }
}
