namespace Vultured;

/// <summary>
/// A marker that playback passed. <paramref name="Time"/> is its place in the clip in seconds and <paramref name="Weight"/>
/// how much of the clip showed, so a script can ignore the faint end of a fade.
/// </summary>
public readonly record struct AnimationEvent(string Name, string Clip, float Time, float Weight, string Layer)
{
    /// <summary>The state of the layer's <see cref="AnimatorStateMachine"/> whose clip passed the marker, or null without one.</summary>
    public string? State { get; init; }
}

/// <summary>
/// Plays a model's clips. The members on the animator itself drive its base layer; <see cref="AddLayer(string, bool)"/> puts
/// others over it. Times are in seconds.
/// </summary>
public sealed partial class Animator
{
    private readonly List<AnimatorLayer> _layers = [];
    private readonly Dictionary<string, float> _parameters = new(StringComparer.Ordinal);
    private readonly List<BlendSpace> _blendSpaces = [];
    private readonly List<AnimationEvent> _raised = [];
    // With the name of the clip each is of, since a shared clip can take the place of one that was removed.
    private readonly List<(string Clip, IReadOnlyList<AnimationMarker> Markers)> _events = [];
    private readonly PoseBlend _blend;
    private readonly List<AnimatorConstraint> _constraints = [];
    private ConstrainedPose? _constrained;
    private bool _swung;
    private RootTrack? _root;

    public Animator(ModelInstance model)
    {
        Model = model;
        _blend = new PoseBlend(model.Rig);
        Base = new AnimatorLayer(this, "Base", additive: false);
        _layers.Add(Base);
    }

    public ModelInstance Model { get; }

    /// <summary>The layer under all others.</summary>
    public AnimatorLayer Base { get; }

    /// <summary>The base layer and the ones over it, in the order they apply.</summary>
    public IReadOnlyList<AnimatorLayer> Layers => _layers;

    public int ClipIndex => Base.ClipIndex;
    public BlendSpace? BlendSpace => Base.BlendSpace;
    public float Position => Base.Position;
    public bool Playing { get; set; }
    public bool Loop { get => Base.Loop; set => Base.Loop = value; }
    /// <summary>Playback rate of every layer. A negative one plays backwards.</summary>
    public float Speed { get; set; } = 1;

    /// <summary>Raised on the main thread at the end of <see cref="Advance"/>. Behaviours on the node get <see cref="Behaviour.OnAnimationEvent"/> instead.</summary>
    public event Action<AnimationEvent>? EventRaised;

    /// <summary>The events of the last <see cref="Advance"/>.</summary>
    public IReadOnlyList<AnimationEvent> RaisedEvents => _raised;

    /// <summary>Shows clip <paramref name="index"/> at a time, or the rest pose for -1, without changing <see cref="Playing"/>.</summary>
    public void Select(int index, float seconds = 0)
    {
        if (index < -1 || index >= Model.Clips.Count) throw new ArgumentOutOfRangeException(nameof(index));
        if (!float.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        Base.Set(index);
        Seek(seconds);
    }

    public void Seek(float seconds) => Base.Seek(seconds);

    /// <summary>Starts a clip or blend space on the base layer and sets <see cref="Playing"/>. See <see cref="AnimatorLayer.Play(string, float, bool)"/>.</summary>
    public void Play(string motion, float fade = 0, bool sync = false)
    {
        Base.Play(motion, fade, sync);
        Playing = true;
    }

    /// <inheritdoc cref="Play(string, float, bool)"/>
    public void Play(int clip, float fade = 0, bool sync = false)
    {
        Base.Play(clip, fade, sync);
        Playing = true;
    }

    /// <summary>Moves every layer on, poses the model and raises the events passed. Does nothing while <see cref="Playing"/> is false.</summary>
    public void Advance(float seconds) => Advance(seconds, evaluate: true);

    private void Advance(float seconds, bool evaluate)
    {
        _raised.Clear();
        _changes.Clear();
        RootMotion = RootMotionDelta.None;
        if (!Playing || !_layers.Exists(static layer => layer.Active || layer.Machine is not null)) return;
        StepMachines(seconds);
        for (var i = 0; i < _layers.Count; i++)
        {
            var moved = _layers[i].Advance(seconds, seconds * Speed, _raised, i == 0 ? _root : null);
            if (i == 0) RootMotion = moved;
            _layers[i].Machine?.Elapse(seconds);
        }
        _moved = true;
        if (evaluate) Evaluate();
        if (RootMotionMode == RootMotionMode.Node) Move(Model.Root, RootMotion);
        if (StateChanged is { } changed)
            for (var i = 0; i < _changes.Count; i++) changed(_changes[i]);
        if (EventRaised is { } handler)
            for (var i = 0; i < _raised.Count; i++) handler(_raised[i]);
    }

    /// <summary>Poses the model as it stands, for example after a parameter or weight changed while paused.</summary>
    public void Evaluate()
    {
        Compute();
        Model.ApplyPose();
    }

    /// <summary>Works out the pose of the clips without giving it to the nodes and skins.</summary>
    private void Compute()
    {
        Model.ResetPose();
        foreach (var layer in _layers) layer.Pose(Model, _blend, _root);
        (_moved, _solved) = (false, false);
    }

    /// <summary>
    /// Index of the clip named <paramref name="name"/>, or -1. The first use of a name of <see cref="AppServices.AnimationLibrary"/>
    /// makes the clip for this model, which takes some milliseconds; ask for it early to have it ready.
    /// </summary>
    public int FindClip(string name) => Own(name) is >= 0 and var index ? index : Share(name);

    /// <summary>The values the blend spaces and the <see cref="Controller"/> read. A bool or trigger that is on is 1.</summary>
    public IReadOnlyDictionary<string, float> Parameters => _parameters;

    public void SetFloat(string name, float value) =>
        _parameters[name] = float.IsFinite(value) ? value : throw new ArgumentOutOfRangeException(nameof(value));

    /// <summary>The value of a parameter, 0 when nothing set it.</summary>
    public float GetFloat(string name) => _parameters.GetValueOrDefault(name);

    public IReadOnlyList<BlendSpace> BlendSpaces => _blendSpaces;

    /// <summary>Adds a blend space that <see cref="Play(string, float, bool)"/> starts by name.</summary>
    /// <exception cref="ArgumentException">The name is taken, or the space has no points or names a clip the model lacks.</exception>
    public BlendSpace AddBlendSpace(BlendSpaceSettings settings)
    {
        if (FindBlendSpace(settings.Name) is not null) throw new ArgumentException($"There is already a blend space '{settings.Name}'.", nameof(settings));
        var space = new BlendSpace(settings, Model.Clips, RequireClip);
        _blendSpaces.Add(space);
        return space;
    }

    public BlendSpace? FindBlendSpace(string name)
    {
        foreach (var space in _blendSpaces)
            if (space.Name == name) return space;
        return null;
    }

    /// <summary>Removes a blend space. A layer that was playing it is left with nothing.</summary>
    public bool RemoveBlendSpace(BlendSpace space)
    {
        foreach (var layer in _layers) layer.Forget(space);
        return _blendSpaces.Remove(space);
    }

    /// <summary>Adds an empty layer over the others.</summary>
    public AnimatorLayer AddLayer(string name, bool additive = false)
    {
        if (FindLayer(name) is not null) throw new ArgumentException($"There is already a layer '{name}'.", nameof(name));
        var layer = new AnimatorLayer(this, name, additive);
        _layers.Add(layer);
        return layer;
    }

    /// <summary>Adds an authored layer and starts its motion.</summary>
    /// <exception cref="ArgumentException">The name is taken, or the model lacks a bone of the mask or the motion.</exception>
    public AnimatorLayer AddLayer(AnimatorLayerSettings settings)
    {
        var mask = settings.Mask is { Length: > 0 } bones ? Model.CreateMask(bones) : null;
        if (!string.IsNullOrEmpty(settings.Motion) && FindClip(settings.Motion) < 0 && FindBlendSpace(settings.Motion) is null)
            throw new ArgumentException($"Layer '{settings.Name}' plays the missing clip or blend space '{settings.Motion}'.", nameof(settings));
        var layer = AddLayer(settings.Name, settings.Additive);
        (layer.Mask, layer.Weight, layer.Loop, layer.Speed) = (mask, Math.Clamp(settings.Weight, 0, 1), settings.Loop, settings.Speed);
        if (!string.IsNullOrEmpty(settings.Motion)) layer.Play(settings.Motion);
        return layer;
    }

    public AnimatorLayer? FindLayer(string name) => _layers.Find(layer => layer.Name == name);

    /// <summary>Removes a layer other than the base one and poses the model without it.</summary>
    public bool RemoveLayer(AnimatorLayer layer)
    {
        if (layer == Base) throw new ArgumentException("The base layer stays.", nameof(layer));
        if (!_layers.Remove(layer)) return false;
        Evaluate();
        return true;
    }

    /// <summary>The constraints over the animated pose, in the order they apply.</summary>
    public IReadOnlyList<AnimatorConstraint> Constraints => _constraints;

    /// <summary>Adds a constraint after the others: a <see cref="TwoBoneIk"/>, <see cref="LookAtConstraint"/> or <see cref="FootPlacement"/>.</summary>
    /// <exception cref="ArgumentException">The name is taken, the model lacks a bone it names, or it was added before.</exception>
    public T AddConstraint<T>(T constraint) where T : AnimatorConstraint
    {
        if (_constraints.Exists(other => other.Name == constraint.Name))
            throw new ArgumentException($"There is already a constraint '{constraint.Name}'.", nameof(constraint));
        constraint.Bind(Model.Rig);
        _constraints.Add(constraint);
        return constraint;
    }

    /// <summary>The constraint called <paramref name="name"/>, or null when there is none of this type.</summary>
    public T? FindConstraint<T>(string name) where T : AnimatorConstraint => _constraints.Find(constraint => constraint.Name == name) as T;

    /// <summary>Removes a constraint and poses the model without it.</summary>
    public bool RemoveConstraint(AnimatorConstraint constraint)
    {
        if (!_constraints.Remove(constraint)) return false;
        Evaluate();
        SolveConstraints();
        return true;
    }

    /// <summary>
    /// Applies the constraints to the animated pose. The scene does it every frame before the scripts' LateUpdate: call it
    /// only after moving a target there, or after <see cref="Evaluate"/>, which shows the pose without them.
    /// <paramref name="seconds"/> is the time the smoothing moves on. Spring bones swing over the result.
    /// </summary>
    public void SolveConstraints(float seconds = 0) => Solve(seconds, MathF.Min(seconds, SwingStep));

    private void Solve(float seconds, float swing)
    {
        var limp = Ragdoll is { Shows: true };
        if (_constraints.Count == 0 && Springs.Count == 0 && !_swung && !limp) return;
        _constrained ??= new(Model);
        if (!_constrained.Begin(Ground)) return;
        if (!limp || !Ragdoll!.Covers)
            for (var index = 0; index < _constraints.Count; index++) _constraints[index].Solve(_constrained, seconds);
        if (limp) Ragdoll!.Apply(_constrained);
        for (var index = 0; index < Springs.Count; index++) Springs[index].Solve(_constrained, swing);
        _constrained.End();
        _solved = true;
        // Without springs the next solve still has to take the last swing off, and so it is with a ragdoll.
        _swung = Springs.Count > 0 || limp;
    }

    /// <summary>The Spring bones components that swing this model's bones, given by the scene that runs the animator.</summary>
    internal List<SpringBones> Springs { get; } = [];

    /// <summary>The Ragdoll component that takes bones over from the clips, given by the scene that runs the animator.</summary>
    internal CharacterRagdoll? Ragdoll { get; set; }

    /// <summary>What a <see cref="FootPlacement"/> stands on, given by the scene that runs the animator.</summary>
    internal GroundProbe? Ground { get; set; }

    /// <summary>The markers of a clip in order of time: those of its import settings and those added here.</summary>
    public IReadOnlyList<AnimationMarker> Events(int clip)
    {
        while (_events.Count < Model.Clips.Count) _events.Add(Marked(Model.Clips[_events.Count]));
        if (_events[clip].Clip != Model.Clips[clip].Name) _events[clip] = Marked(Model.Clips[clip]);
        return _events[clip].Markers;

        static (string, IReadOnlyList<AnimationMarker>) Marked(AnimationClip clip) => (clip.Name, [.. clip.Events.OrderBy(static marker => marker.Time)]);
    }

    /// <summary>Marks a moment of a clip on this animator only.</summary>
    public void AddEvent(string clip, float seconds, string name)
    {
        var index = RequireClip(clip);
        if (!(seconds >= 0 && seconds <= Model.Clips[index].Duration)) throw new ArgumentOutOfRangeException(nameof(seconds));
        ArgumentException.ThrowIfNullOrEmpty(name);
        _events[index] = (clip, [.. Events(index).Append(new(name, seconds)).OrderBy(marker => marker.Time)]);
    }

    /// <summary>Removes the markers called <paramref name="name"/>, or all of them when null, from a clip on this animator. Returns how many.</summary>
    public int RemoveEvents(string clip, string? name = null)
    {
        var index = RequireClip(clip);
        var before = Events(index).Count;
        _events[index] = (clip, [.. Events(index).Where(marker => name is not null && marker.Name != name)]);
        return before - _events[index].Markers.Count;
    }

    /// <summary>
    /// The movement the base layer's root bone made in the last <see cref="Advance"/>, in the space of the Animator's node:
    /// over the ground and about Y, and up and down when asked for. A character's gravity moves it up and down, so with
    /// <see cref="RootMotionMode.Character"/> a climb stays in the pose.
    /// </summary>
    public RootMotionDelta RootMotion { get; private set; } = RootMotionDelta.None;

    public RootMotionMode RootMotionMode { get; private set; }

    /// <summary>
    /// Takes the motion of <paramref name="bone"/> out of the pose and uses it as <paramref name="mode"/> says. A null bone is
    /// the topmost joint of the first skin.
    /// </summary>
    /// <exception cref="ArgumentException">The model has no such bone, or no skin to take the default from, or the bone's parent has a zero or skewed scale.</exception>
    public void UseRootMotion(RootMotionMode mode, string? bone = null, bool vertical = false)
    {
        RootTrack? track = null;
        if (mode != RootMotionMode.Off)
        {
            var index = string.IsNullOrEmpty(bone) ? Model.Rig.RootBone : Model.Rig.Find(bone);
            if (index < 0) throw new ArgumentException(string.IsNullOrEmpty(bone)
                ? "The model has no skin, so name the root bone." : $"The model has no bone '{bone}'.", nameof(bone));
            track = new RootTrack(Model.Rig, index, vertical && mode != RootMotionMode.Character);
        }
        (_root, RootMotionMode, RootMotion) = (track, mode, RootMotionDelta.None);
        Evaluate();
    }

    internal static void Move(Node node, RootMotionDelta motion)
    {
        var transform = node.Transform;
        transform.Position += System.Numerics.Vector3.Transform(motion.Translation * transform.Scale, transform.Rotation);
        transform.Rotation = System.Numerics.Quaternion.Normalize(transform.Rotation * motion.Rotation);
    }

    private int RequireClip(string name) => FindClip(name) is >= 0 and var index ? index
        : throw new ArgumentException($"The model has no clip '{name}'.{Refusal(name)}", nameof(name));
}
