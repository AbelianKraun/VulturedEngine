namespace Vultured;

/// <summary>
/// A layer went from one state to another. <paramref name="From"/> is empty when it starts. States are named by path from the
/// layer's machine, as in <c>Air/Fall</c>, and <paramref name="Duration"/> is how long the blend takes, in seconds.
/// </summary>
public readonly record struct AnimatorStateChange(string Layer, string From, string To, float Duration)
{
    /// <summary>Whether it came into <paramref name="state"/>, or into the machine of that name from outside.</summary>
    public bool Enters(string state) => AnimatorGraph.Inside(To, state) && (To == state || !AnimatorGraph.Inside(From, state));

    /// <summary>Whether it left <paramref name="state"/>, or the machine of that name altogether.</summary>
    public bool Exits(string state) => AnimatorGraph.Inside(From, state) && (From == state || !AnimatorGraph.Inside(To, state));
}

/// <summary>A transition that is blending. <paramref name="Progress"/> goes from 0 to 1.</summary>
public readonly record struct AnimatorTransition(string From, string To, float Progress, float Duration);

/// <summary>A change of state that is over or under way, for a look at why a character does what it does.</summary>
/// <param name="Time">When it began, on <see cref="Animator.Time"/>.</param>
/// <param name="Reason">The conditions with their values at that moment.</param>
public sealed record AnimatorTransitionRecord(string From, string To, float Duration, double Time, string Reason);

/// <summary>
/// The state machine of an <see cref="AnimatorLayer"/> at work. Once a frame it looks for a transition whose conditions hold and
/// starts at most one. From that moment on the machine is in the new state, while the old one fades out.
/// </summary>
public sealed partial class AnimatorStateMachine
{
    /// <summary>How many changes <see cref="History"/> keeps.</summary>
    public const int HistoryLength = 32;
    /// <summary>What rounding may take from the sum of the frames of a pass.</summary>
    private const float PassTolerance = 1e-4f;

    /// <param name="Rank">Its place in the transitions of the state it leaves, or -1 for one that a script started.</param>
    private sealed record Blend(AnimatorGraph.State? From, AnimatorGraph.State To, AnimatorGraph.Transition? Transition, int Rank, float Duration)
    {
        public float Elapsed;
    }

    private readonly Animator _animator;
    private readonly AnimatorGraph _graph;
    private readonly (int Clip, BlendSpace? Space)[] _motions;
    private readonly List<AnimatorTransitionRecord> _history = [];
    private AnimatorGraph.State? _state;
    private Blend? _blend;

    internal AnimatorStateMachine(Animator animator, AnimatorLayer layer, AnimatorMachineSettings settings, Action<string> report)
    {
        (_animator, Layer) = (animator, layer);
        _graph = AnimatorGraph.Of(settings);
        _motions = [.. _graph.States.Select(state => Motion(state, report))];
        States = [.. _graph.States.Select(state => state.Path)];
    }

    public AnimatorLayer Layer { get; }

    /// <summary>The paths of all states that play something.</summary>
    public IReadOnlyList<string> States { get; }

    /// <summary>The state the layer is in: during a transition, the one it goes to. Empty for a machine without states.</summary>
    public string State => _state?.Path ?? "";

    /// <summary>Whether the layer is in <paramref name="state"/>, or in any state of the machine of that name.</summary>
    public bool IsIn(string state) => AnimatorGraph.Inside(State, state);

    /// <summary>Whether there is a state or a nested machine at this path.</summary>
    public bool Has(string state) => _graph.Resolve(state) is not null;

    /// <summary>Passes of the state played since it began, as <see cref="AnimatorTransitionSettings.ExitTime"/> counts them.</summary>
    public float Passes => Layer.Passes;

    /// <summary>The transition that is blending, or null.</summary>
    public AnimatorTransition? Transition => _blend is { } blend
        ? new(blend.From?.Path ?? "", blend.To.Path, blend.Duration > 0 ? MathF.Min(1, blend.Elapsed / blend.Duration) : 1, blend.Duration) : null;

    /// <summary>The arrow that is blending: the path of the machine that holds it and its number there. Null for one a script started.</summary>
    internal (string Machine, int Number)? Arrow => _blend?.Transition is { } transition ? (transition.Machine, transition.Number) : null;

    /// <summary>The last changes, the oldest first.</summary>
    public IReadOnlyList<AnimatorTransitionRecord> History => _history;

    /// <summary>
    /// Goes to a state at once, whatever the transitions say, over <paramref name="fade"/> seconds. The name of a nested
    /// machine goes to its entry. It sets <see cref="Animator.Playing"/>. The transitions carry on from there when the blend ends.
    /// </summary>
    /// <exception cref="ArgumentException">The machine has no such state.</exception>
    public void Play(string state, float fade = 0, bool sync = false)
    {
        var target = _graph.Resolve(state) ?? throw new ArgumentException($"Layer '{Layer.Name}' has no state '{state}'.", nameof(state));
        if (!(fade >= 0) || !float.IsFinite(fade)) throw new ArgumentOutOfRangeException(nameof(fade));
        _animator.Playing = true;
        Go(new(_state, target, null, -1, fade), sync, "script");
        _animator.Evaluate();
    }

    /// <summary>Begins at the entry.</summary>
    internal void Start()
    {
        if (_graph.Entry is { } entry) Go(new(null, entry, null, -1, 0), sync: false, "start");
    }

    /// <summary>Starts the first transition that is due and adds the triggers it used to <paramref name="spent"/>.</summary>
    internal void Step(HashSet<string> spent)
    {
        if (_state is not { } state) return;
        var (from, rank) = (state, -1);
        if (_blend is not { } blend) rank = Due(state, state.Transitions.Length, leaving: false);
        else
        {
            var rule = blend.Transition?.Settings.Interruption ?? AnimatorInterruption.None;
            if (rule is AnimatorInterruption.Source or AnimatorInterruption.Either && blend.From is { } source && Due(source, blend.Rank, leaving: true) is >= 0 and var other)
                (from, rank) = (source, other);
            else if (rule is AnimatorInterruption.Destination or AnimatorInterruption.Either) rank = Due(state, state.Transitions.Length, leaving: false);
        }
        if (rank < 0) return;
        var transition = from.Transitions[rank];
        foreach (var condition in transition.Settings.Conditions)
            if (_animator.IsTrigger(condition.Parameter)) spent.Add(condition.Parameter);
        Go(new(from, transition.Target, transition, rank, transition.Settings.Duration), transition.Settings.Sync, Reason(transition.Settings));
    }

    /// <summary>Leaves a state that plays once for the entry, as a character does that a fall cut off in the middle of it.</summary>
    internal void Settle()
    {
        if (_state is not { } state || Layer.Loops || _graph.Entry is not { } entry || entry == state) return;
        Go(new(state, entry, null, -1, 0), sync: false, "got up");
        _animator.Evaluate();
    }

    /// <summary>Plays the state it is in again, after something else had the layer.</summary>
    internal void Resume(float fade)
    {
        if (_state is not { } state) return;
        var (clip, space) = _motions[state.Index];
        Layer.Enter(clip, space, fade, sync: false, state.Settings.Loop, state.Settings.Speed, state.Path);
        _blend = null;
        _animator.Evaluate();
    }

    /// <summary>Moves the blend on with the fade of the layer.</summary>
    internal void Elapse(float seconds)
    {
        if (_blend is not { } blend) return;
        blend.Elapsed += MathF.Abs(seconds);
        if (blend.Elapsed >= blend.Duration) _blend = null;
    }

    /// <summary>The first of the <paramref name="count"/> most urgent transitions of a state that may start, or -1.</summary>
    /// <param name="leaving">The state is fading out already, so its time does not count and the one it goes to is no news.</param>
    private int Due(AnimatorGraph.State state, int count, bool leaving)
    {
        for (var index = 0; index < count; index++)
        {
            var transition = state.Transitions[index];
            var settings = transition.Settings;
            if (settings.Conditions.Length == 0 && settings.ExitTime is null || !transition.Moves(state)) continue;
            if (leaving && (settings.ExitTime is not null || transition.Target == _state)) continue;
            if (settings.ExitTime is { } exit && Layer.Passes < exit - PassTolerance) continue;
            if (Hold(settings.Conditions)) return index;
        }
        return -1;
    }

    private bool Hold(AnimatorCondition[] conditions)
    {
        foreach (var condition in conditions)
            if (!condition.Holds(_animator.GetFloat(condition.Parameter))) return false;
        return true;
    }

    private void Go(Blend blend, bool sync, string reason)
    {
        var (clip, space) = _motions[blend.To.Index];
        var settings = blend.To.Settings;
        // What the layer really shows fades out, also where a script played a clip over the state or cut into a blend.
        var change = new AnimatorStateChange(Layer.Name, State, blend.To.Path, blend.Duration);
        Layer.Enter(clip, space, blend.Duration, sync, settings.Loop, settings.Speed, blend.To.Path);
        (_state, _blend) = (blend.To, blend.Duration > 0 ? blend : null);
        if (_history.Count == HistoryLength) _history.RemoveAt(0);
        _history.Add(new(change.From, change.To, change.Duration, _animator.Time, reason));
        _animator.Changed(change);
    }

    private string Reason(AnimatorTransitionSettings settings)
    {
        var parts = settings.Conditions.Select(condition => condition.Is is AnimatorComparison.On or AnimatorComparison.Off ? condition.ToString()
            : FormattableString.Invariant($"{condition} ({_animator.GetFloat(condition.Parameter):0.##})"));
        if (settings.ExitTime is { } exit) parts = parts.Append(FormattableString.Invariant($"after {exit:0.##} passes"));
        return string.Join(", ", parts);
    }

    private (int, BlendSpace?) Motion(AnimatorGraph.State state, Action<string> report)
    {
        if (state.Settings.Clip is { } clip)
        {
            var index = _animator.FindClip(clip);
            if (index < 0) report($"state '{state.Path}' plays the missing clip '{clip}'.");
            return (index, null);
        }
        if (state.Settings.Blend is not { } blend) return (-1, null);
        var points = blend.Points.Where(point => _animator.FindClip(point.Clip) >= 0).ToArray();
        foreach (var point in blend.Points.Except(points)) report($"the blend space of state '{state.Path}' uses the missing clip '{point.Clip}'.");
        return (-1, points.Length == 0 ? null : new BlendSpace(blend with { Name = state.Path, Points = points }, _animator.Model.Clips, _animator.FindClip));
    }
}
