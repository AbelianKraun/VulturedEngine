namespace Vultured;

/// <summary>
/// One track of an <see cref="Animator"/>: a clip or blend space, and the ones still fading out under it. The base layer
/// poses the whole body; each layer after it replaces that pose on the bones of its <see cref="Mask"/>, or adds to it.
/// </summary>
public sealed partial class AnimatorLayer
{
    /// <summary>Fades that interrupt each other stack up to this depth; the oldest then drops out.</summary>
    private const int MaxStates = 8;
    /// <summary>The most whole passes of a clip one frame reports, against a clip of almost no length.</summary>
    private const int MaxLoopsPerFrame = 1000;

    /// <summary>A clip or blend space in play. The time is in seconds for a clip and in passes, 0 to 1, for a blend space.</summary>
    private sealed class State
    {
        public int Clip;
        public BlendSpace? Space;
        public float Time;
        public bool Loop;
        public float Speed = 1;
        /// <summary>Passes played since it started, not wrapped.</summary>
        public float Passes;
        /// <summary>The state of the layer's <see cref="Machine"/> it plays for, or null.</summary>
        public string? Name;
        /// <summary>Shares the pass of the state below it, whatever the length of either.</summary>
        public bool Synced;
        /// <summary>Not advanced since it started or was moved, so a marker exactly at its time is still due.</summary>
        public bool Fresh;
        public float Fade;
        public float FadeSeconds;
        public float Weight;
        public float EventWeight;
        /// <summary>The clip whose markers the states of this pass report, or -1 before the first.</summary>
        public int Speaker = -1;

        public bool Empty => Clip < 0 && Space is null;
    }

    private readonly record struct Step(float From, float To, int Loops, bool Forward);

    private readonly Animator _animator;
    // From the bottom: each state covers the ones below by its fade, so the weights always add up to 1.
    private readonly State[] _states = [.. Enumerable.Range(0, MaxStates).Select(_ => new State())];
    private int _count;
    private bool _loop = true;
    private float _weight = 1;

    internal AnimatorLayer(Animator animator, string name, bool additive)
    {
        _animator = animator;
        Name = name;
        Additive = additive;
    }

    public string Name { get; }

    /// <summary>The state machine that chooses what the layer plays, or null where scripts do. See <see cref="Animator.SetController(AnimatorController)"/>.</summary>
    public AnimatorStateMachine? Machine { get; internal set; }

    /// <summary>Whether the layer adds the difference from its clip's first frame, for aim offsets and breathing, instead of replacing the pose.</summary>
    public bool Additive { get; }

    /// <summary>How much of the layer shows, 0 to 1. A layer at 0 raises no events.</summary>
    public float Weight
    {
        get => _weight;
        set => _weight = value is >= 0 and <= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    /// <summary>The bones the layer moves, or null for all of them.</summary>
    public BoneMask? Mask { get; set; }

    /// <summary>Playback rate of this layer, times <see cref="Animator.Speed"/>.</summary>
    public float Speed { get; set; } = 1;

    /// <summary>Whether the current clip and those played after it repeat. A clip whose own <see cref="AnimationClip.Loop"/> is off starts without.</summary>
    public bool Loop
    {
        get => _loop;
        set
        {
            _loop = value;
            if (Top is { } top) top.Loop = value;
        }
    }

    /// <summary>The clip playing, or -1 for none or a blend space. During a fade it is the one fading in.</summary>
    public int ClipIndex => Top is { Space: null } top ? top.Clip : -1;

    /// <summary>The blend space playing, or null.</summary>
    public BlendSpace? BlendSpace => Top?.Space;

    /// <summary>Seconds into the current clip or blend space.</summary>
    public float Position => Top is { } top ? top.Space is { } space ? top.Time * space.Duration : top.Time : 0;

    /// <summary>Passes of the current clip or blend space played since it started: 1 is the end of the first. Something without a length has played at once.</summary>
    public float Passes => Top?.Passes ?? 0;

    /// <summary>Whether a clip that does not repeat has reached its end.</summary>
    public bool Finished => Top is { Loop: false, Empty: false } top && top.Time >= Length(top);

    /// <summary>Whether another clip is still fading out.</summary>
    public bool Fading => _count > 1;

    internal bool Active => _count > 0;

    /// <summary>Whether what it plays repeats. True for nothing.</summary>
    internal bool Loops => Top is not { Loop: false };

    /// <summary>The clips in play, with every one a blend space may turn to.</summary>
    internal IEnumerable<AnimationClip> Clips
    {
        get
        {
            for (var i = 0; i < _count; i++)
            {
                if (_states[i].Space is { } space)
                    for (var point = 0; point < space.Count; point++) yield return _animator.Model.Clips[space.ClipAt(point)];
                else if (_states[i].Clip >= 0) yield return _animator.Model.Clips[_states[i].Clip];
            }
        }
    }

    private State? Top => _count > 0 ? _states[_count - 1] : null;

    /// <summary>
    /// Starts a clip or blend space by name, over <paramref name="fade"/> seconds. A clip wins over a blend space of the same
    /// name. With <paramref name="sync"/> it starts at the same fraction of its pass as the current one and the two stay in
    /// step while they blend, which keeps the feet together between a walk and a run.
    /// </summary>
    /// <exception cref="ArgumentException">The Animator has no such clip or blend space.</exception>
    public void Play(string motion, float fade = 0, bool sync = false)
    {
        var clip = _animator.FindClip(motion);
        var space = clip < 0 ? _animator.FindBlendSpace(motion) : null;
        if (clip < 0 && space is null) throw new ArgumentException($"The model has no clip or blend space '{motion}'.{_animator.Refusal(motion)}", nameof(motion));
        Push(clip, space, fade, sync);
    }

    /// <inheritdoc cref="Play(string, float, bool)"/>
    public void Play(int clip, float fade = 0, bool sync = false)
    {
        if ((uint)clip >= (uint)_animator.Model.Clips.Count) throw new ArgumentOutOfRangeException(nameof(clip));
        Push(clip, null, fade, sync);
    }

    /// <summary>Fades the layer out over <paramref name="fade"/> seconds, back to the pose below it.</summary>
    public void Stop(float fade = 0)
    {
        if (_count == 0) return;
        if (fade > 0) Push(-1, null, fade, sync: false);
        else
        {
            _count = 0;
            _animator.Evaluate();
        }
    }

    /// <summary>Moves the current clip or blend space to a time in seconds. No events are raised for the time in between.</summary>
    public void Seek(float seconds)
    {
        MoveTo(seconds);
        _animator.Evaluate();
    }

    internal void MoveTo(float seconds)
    {
        if (!float.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        if (Top is not { Empty: false } top) return;
        var time = top.Space is { } space ? space.Duration is > 0 and var duration ? Wrap(seconds / duration, 1, top.Loop) : 0
            : Wrap(seconds, _animator.Model.Clips[top.Clip].Duration, top.Loop);
        if (time == top.Time) return;
        top.Time = time;
        top.Fresh = true;
    }

    /// <summary>Drops every state and starts <paramref name="clip"/> alone, or nothing for -1, without posing the model.</summary>
    internal void Set(int clip)
    {
        _count = 0;
        if (clip >= 0) Start(clip, null);
        UpdateWeights();
    }

    /// <summary>Stops using a blend space that is being removed.</summary>
    internal void Forget(BlendSpace space)
    {
        for (var i = 0; i < _count; i++)
            if (_states[i].Space == space) _states[i].Space = null;
    }

    /// <summary>Stops playing a clip that is being removed.</summary>
    internal void Forget(int clip)
    {
        for (var i = 0; i < _count; i++)
            if (_states[i].Clip == clip) _states[i].Clip = -1;
    }

    private void Push(int clip, BlendSpace? space, float fade, bool sync)
    {
        Enter(clip, space, fade, sync);
        _animator.Evaluate();
    }

    /// <summary>Starts a clip or blend space, or nothing, without posing the model.</summary>
    internal void Enter(int clip, BlendSpace? space, float fade, bool sync, bool loop = true, float speed = 1, string? name = null)
    {
        if (!(fade >= 0) || !float.IsFinite(fade)) throw new ArgumentOutOfRangeException(nameof(fade));
        space?.Update(_animator);
        var phase = sync && Top is { Empty: false } current && Length(current) is > 0 and var length ? current.Time / length : 0;
        if (fade == 0) _count = 0;
        // A layer that had nothing fades in from the pose below it.
        else if (_count == 0) Start(-1, null);
        if (_count == MaxStates) DropBelow(1);
        var state = Start(clip, space);
        state.Time = phase * Length(state);
        state.Synced = sync && _count > 1;
        state.FadeSeconds = fade;
        state.Fade = _count > 1 ? 0 : 1;
        (state.Loop, state.Speed, state.Name) = (state.Loop && loop, speed, name);
        UpdateWeights();
    }

    private State Start(int clip, BlendSpace? space)
    {
        var state = _states[_count++];
        (state.Clip, state.Space, state.Time, state.Loop) = (clip, space, 0, _loop && (clip < 0 || _animator.Model.Clips[clip].Loop));
        (state.Synced, state.Fresh, state.Fade, state.FadeSeconds, state.Weight, state.Speaker) = (false, true, 1, 0, 0, -1);
        (state.Speed, state.Passes, state.Name) = (1, 0, null);
        return state;
    }

    private void DropBelow(int index)
    {
        for (var i = 0; i < _count - index; i++) (_states[i], _states[i + index]) = (_states[i + index], _states[i]);
        _count -= index;
        _states[0].Fade = 1;
        _states[0].Synced = false;
    }

    private void UpdateWeights()
    {
        var rest = 1f;
        for (var i = _count - 1; i >= 0; i--)
        {
            var share = i == 0 ? 1 : _states[i].Fade;
            _states[i].Weight = rest * share;
            rest *= 1 - share;
        }
    }

    /// <summary>
    /// Moves the fades and every state on by <paramref name="seconds"/> of real time and <paramref name="playback"/> seconds
    /// of animation, reports the markers passed and returns the root motion.
    /// </summary>
    internal RootMotionDelta Advance(float seconds, float playback, List<AnimationEvent> events, RootTrack? root)
    {
        // An event counts at the larger of its weights before and after the frame, so a fade that ends inside a long frame
        // does not swallow what the old clip still had to say, nor a new clip its first marker.
        for (var i = 0; i < _count; i++) _states[i].EventWeight = _states[i].Weight;
        for (var i = 1; i < _count; i++)
            _states[i].Fade = MathF.Min(1, _states[i].Fade + MathF.Abs(seconds) / _states[i].FadeSeconds);
        UpdateWeights();
        for (var i = 0; i < _count; i++)
        {
            _states[i].EventWeight = MathF.Max(_states[i].EventWeight, _states[i].Weight);
            _states[i].Space?.Update(_animator);
        }

        var moved = RootMotionDelta.None;
        var movedWeight = 0f;
        for (var first = 0; first < _count;)
        {
            var end = first + 1;
            while (end < _count && _states[end].Synced) end++;
            AdvanceGroup(_states.AsSpan(first, end - first), playback * Speed, events, root, ref moved, ref movedWeight);
            first = end;
        }

        for (var i = _count - 1; i > 0; i--)
            if (_states[i].Fade >= 1)
            {
                DropBelow(i);
                break;
            }
        return moved;
    }

    /// <summary>
    /// Advances states that share a pass. Only one clip among them reports its markers: the others mark the same steps, and
    /// a walk half blended into a run would otherwise sound every footfall twice. The heaviest one is chosen as a pass
    /// begins and speaks to its end, since the marks of two clips are not quite at the same time and a change between them
    /// would sound a step twice or not at all. A clip without markers gives way at once.
    /// </summary>
    private void AdvanceGroup(ReadOnlySpan<State> group, float playback, List<AnimationEvent> events, RootTrack? root,
        ref RootMotionDelta moved, ref float movedWeight)
    {
        var (seconds, total, speed) = (0f, 0f, 0f);
        foreach (var state in group)
            if (Seconds(state) is > 0 and var pass)
            {
                seconds += pass * state.Weight;
                speed += state.Speed * state.Weight;
                total += state.Weight;
            }
        var passSeconds = total > 0 ? seconds / total : Seconds(group[^1]);
        playback *= group.Length > 1 && total > 0 ? speed / total : group[^1].Speed;

        State? clock = null;
        var clockStep = default(Step);
        var (heaviest, heaviestWeight, groupWeight, speaker, fresh) = (-1, 0f, 0f, -1, true);
        foreach (var state in group)
        {
            if (state.Empty)
            {
                if (playback != 0) state.Passes = float.PositiveInfinity;
                AddMotion(RootMotionDelta.None, state.Weight, ref moved, ref movedWeight);
                continue;
            }
            var length = Length(state);
            // A state alone moves by plain seconds, so its position carries no rounding from the division.
            var distance = group.Length == 1 && state.Space is null ? playback : passSeconds > 0 ? playback / passSeconds * length : 0;
            var step = Move(state, distance, length);
            state.Passes += length > 0 ? MathF.Abs(distance) / length : playback != 0 ? float.PositiveInfinity : 0;
            groupWeight += state.EventWeight;
            // They all pass the same fraction of their length; the one on top tells it.
            if (clock is null || length > 0) (clock, clockStep) = (state, step);
            if (speaker < 0) speaker = state.Speaker;
            fresh &= state.Fresh;
            for (var point = 0; point < (state.Space?.Count ?? 1); point++)
            {
                var clip = state.Space?.ClipAt(point) ?? state.Clip;
                var share = state.Space?.Weights[point] ?? 1;
                if (share <= 0) continue;
                if (state.EventWeight * share > heaviestWeight) (heaviest, heaviestWeight) = (clip, state.EventWeight * share);
                if (root is null) continue;
                var data = _animator.Model.Clips[clip];
                var scale = state.Space is null ? 1 : data.Duration;
                AddMotion(root.Between(data, step.From * scale, step.To * scale, step.Loops, step.Forward), state.Weight * share, ref moved, ref movedWeight);
            }
        }
        // A frame that covers no time, as in a pause, passes nothing: a marker at the start of a clip stays due.
        if (playback == 0 || clock is null) return;
        if (heaviest >= 0)
        {
            if (speaker < 0 || _animator.Events(speaker).Count == 0) speaker = heaviest;
            if (Weight > 0) Report(speaker, heaviest, clock, clockStep, fresh, Weight * MathF.Min(1, groupWeight), events);
            if (clockStep.Loops > 0) speaker = heaviest;
        }
        foreach (var state in group) (state.Fresh, state.Speaker) = (false, speaker);
    }

    private static void AddMotion(RootMotionDelta motion, float weight, ref RootMotionDelta sum, ref float total)
    {
        if (weight <= 0) return;
        total += weight;
        sum = RootMotionDelta.Lerp(sum, motion, weight / total);
    }

    private static Step Move(State state, float distance, float length)
    {
        var from = state.Time;
        var end = from + distance;
        if (length <= 0) return new(0, 0, 0, true);
        var loops = 0f;
        if (state.Loop && (end >= length || end < 0))
        {
            loops = MathF.Floor(end / length);
            end -= loops * length;
        }
        state.Time = Math.Clamp(end, 0, length);
        return new(from, state.Time, (int)MathF.Min(MathF.Abs(loops), MaxLoopsPerFrame), distance >= 0);
    }

    /// <summary>
    /// Adds an event for each marker <paramref name="step"/> passed, in playback order: those of <paramref name="clip"/> in
    /// the pass it began in and those of <paramref name="next"/> after it. A stop on a marker counts for the frame that
    /// arrives there.
    /// </summary>
    private void Report(int clip, int next, State state, Step step, bool fresh, float weight, List<AnimationEvent> events)
    {
        var length = Length(state);
        if (step.Loops == 0) Range(clip, step.From, step.To, fresh, true);
        else
        {
            Range(clip, step.From, step.Forward ? length : 0, fresh, true);
            for (var loop = 1; loop < step.Loops; loop++) Range(next, step.Forward ? 0 : length, step.Forward ? length : 0, true, true);
            Range(next, step.Forward ? 0 : length, step.To, true, true);
        }

        void Range(int clip, float from, float to, bool includeFrom, bool includeTo)
        {
            var markers = _animator.Events(clip);
            if (markers.Count == 0) return;
            var data = _animator.Model.Clips[clip];
            // Markers are in seconds of their own clip.
            var scale = state.Space is null && state.Clip == clip ? 1 : data.Duration > 0 ? length / data.Duration : 0;
            for (var index = 0; index < markers.Count; index++)
            {
                var marker = markers[step.Forward ? index : markers.Count - 1 - index];
                var time = Math.Clamp(marker.Time * scale, 0, length);
                var passed = step.Forward ? time > from && time < to : time < from && time > to;
                if (passed || includeFrom && time == from || includeTo && time == to && (from != to || includeFrom))
                    events.Add(new(marker.Name, data.Name, marker.Time, weight, Name) { State = state.Name });
            }
        }
    }

    /// <summary>Adds this layer's blend to the poses of <paramref name="model"/>.</summary>
    internal void Pose(ModelInstance model, PoseBlend blend, RootTrack? root)
    {
        if (_count == 0 || Weight <= 0) return;
        blend.Clear();
        for (var i = 0; i < _count; i++)
        {
            var state = _states[i];
            if (state.Weight <= 0 || state.Empty) continue;
            if (state.Space is not { } space)
            {
                blend.Add(_animator.Model.Clips[state.Clip], state.Time, state.Weight, Additive ? 0 : null, Additive ? null : root);
                continue;
            }
            space.Update(_animator);
            for (var point = 0; point < space.Count; point++)
                if (space.Weights[point] is > 0 and var share)
                {
                    var clip = _animator.Model.Clips[space.ClipAt(point)];
                    blend.Add(clip, state.Time * clip.Duration, state.Weight * share, Additive ? 0 : null, Additive ? null : root);
                }
        }
        blend.Apply(model.Pose, Weight, Mask?.Weights, Additive);
        if (model.NodePose != model.Pose) blend.Apply(model.NodePose, Weight, Mask?.Weights, Additive);
    }

    /// <summary>The end of a state's time: seconds of a clip, one pass of a blend space.</summary>
    private float Length(State state) => state.Space is not null ? 1 : state.Clip < 0 ? 0 : _animator.Model.Clips[state.Clip].Duration;

    private float Seconds(State state) => state.Space?.Duration ?? Length(state);

    private static float Wrap(float time, float length, bool loop) => length <= 0 ? 0
        : loop ? Math.Clamp(time - MathF.Floor(time / length) * length, 0, length) : Math.Clamp(time, 0, length);
}
