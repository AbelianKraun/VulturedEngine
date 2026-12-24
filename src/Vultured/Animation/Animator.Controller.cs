namespace Vultured;

public sealed partial class Animator
{
    /// <summary>Whole numbers a float holds without rounding.</summary>
    private const int MaxInt = 1 << 24;

    private readonly Dictionary<string, AnimatorParameterKind> _kinds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _spent = new(StringComparer.Ordinal);
    private readonly List<AnimatorLayer> _controlled = [];
    // Changes made since the last frame wait for the next one, which tells the scripts.
    private readonly List<AnimatorStateChange> _changes = [], _coming = [];
    private bool _stepping;

    /// <summary>The state machines that choose the clips, or null while scripts and the component do. Set it with <see cref="SetController(AnimatorController)"/>.</summary>
    public AnimatorController? Controller { get; private set; }

    /// <summary>The state machine of the base layer, or null without a <see cref="Controller"/>. Those of other layers are at <see cref="AnimatorLayer.Machine"/>.</summary>
    public AnimatorStateMachine? StateMachine => Base.Machine;

    /// <summary>Seconds the animator has played.</summary>
    public double Time { get; private set; }

    /// <summary>The changes of state of the last <see cref="Advance(float)"/>, with those scripts made since the one before.</summary>
    public IReadOnlyList<AnimatorStateChange> StateChanges => _changes;

    /// <summary>Raised on the main thread at the end of <see cref="Advance(float)"/>. Behaviours on the node get <see cref="Behaviour.OnAnimationState"/> instead.</summary>
    public event Action<AnimatorStateChange>? StateChanged;

    /// <summary>
    /// Lets the state machines of <paramref name="controller"/> choose the clips from their entries on, in place of those of
    /// another one, and sets <see cref="Playing"/>. Its layers go right above the base layer. A parameter that already has a value keeps it. Null takes the
    /// machines and their layers away, and the base layer goes on with the clip it plays. A clip or bone the model lacks is
    /// logged and left out.
    /// </summary>
    /// <exception cref="ArgumentException">The controller is not valid, or another layer has the name of one of its layers.</exception>
    public void SetController(AnimatorController? controller) =>
        SetController(controller, problem => Log.Write(LogLevel.Warning, $"Animator on '{Model.Root.Name}': {problem}", new(LogTopic.Game, Model.Root)));

    internal void SetController(AnimatorController? controller, Action<string> report)
    {
        controller?.Validate();
        foreach (var settings in controller?.Layers ?? [])
            if (_layers.Exists(layer => layer.Name == settings.Name && !_controlled.Contains(layer))) throw new ArgumentException($"There is already a layer '{settings.Name}'.", nameof(controller));
        _layers.RemoveAll(_controlled.Contains);
        _controlled.Clear();
        _kinds.Clear();
        Base.Machine = null;
        Controller = controller;
        if (controller is not null)
        {
            foreach (var parameter in controller.Parameters)
            {
                _kinds.Add(parameter.Name, parameter.Kind);
                _parameters.TryAdd(parameter.Name, parameter.Value);
            }
            Base.Machine = new(this, Base, controller.Base, report);
            foreach (var settings in controller.Layers)
            {
                var layer = new AnimatorLayer(this, settings.Name, settings.Additive) { Weight = settings.Weight, Mask = MaskOf(settings, report) };
                layer.Machine = new(this, layer, settings.Machine, report);
                _controlled.Add(layer);
            }
            _layers.InsertRange(1, _controlled);
            Playing = true;
            Base.Machine.Start();
            foreach (var layer in _controlled) layer.Machine!.Start();
        }
        Evaluate();
    }

    /// <summary>What a parameter of the <see cref="Controller"/> holds, or null when it has none of that name.</summary>
    public AnimatorParameterKind? ParameterKind(string name) => _kinds.TryGetValue(name, out var kind) ? kind : null;

    /// <summary>Sets a parameter to a whole number, up to 16,777,216 either way.</summary>
    public void SetInt(string name, int value) =>
        _parameters[name] = value is >= -MaxInt and <= MaxInt ? value : throw new ArgumentOutOfRangeException(nameof(value));

    /// <summary>The value of a parameter without its fraction, 0 when nothing set it.</summary>
    public int GetInt(string name) => (int)GetFloat(name);

    public void SetBool(string name, bool value) => _parameters[name] = value ? 1 : 0;

    /// <summary>Whether a bool is on or a trigger is set.</summary>
    public bool GetBool(string name) => GetFloat(name) != 0;

    /// <summary>
    /// Asks for a transition once. The trigger stays set until one uses it, so that a jump asked for in the middle of a blend
    /// comes after it; <see cref="ResetTrigger"/> takes it back.
    /// </summary>
    public void SetTrigger(string name) => _parameters[name] = 1;

    public void ResetTrigger(string name) => _parameters[name] = 0;

    internal bool IsTrigger(string name) => ParameterKind(name) == AnimatorParameterKind.Trigger;

    internal void Changed(AnimatorStateChange change) => (_stepping ? _changes : _coming).Add(change);

    private void StepMachines(float seconds)
    {
        _changes.AddRange(_coming);
        _coming.Clear();
        // A frame that covers no time, as in a pause, decides nothing.
        if (seconds == 0) return;
        _stepping = true;
        for (var index = 0; index < _layers.Count; index++)
            if (index > 0 || Ragdoll is not { HoldsMachine: true }) _layers[index].Machine?.Step(_spent);
        _stepping = false;
        // Every layer has seen a trigger before the one that used it takes it away.
        foreach (var trigger in _spent) _parameters[trigger] = 0;
        _spent.Clear();
        Time += Math.Abs(seconds);
    }

    private BoneMask? MaskOf(AnimatorControllerLayer settings, Action<string> report)
    {
        if (settings.Mask is not { Length: > 0 } bones) return null;
        var mask = Model.CreateMask();
        foreach (var bone in bones)
            if (Model.Rig.Find(bone) >= 0) mask.Set(bone);
            else report($"the mask of layer '{settings.Name}' has the missing bone '{bone}'.");
        return mask;
    }
}
