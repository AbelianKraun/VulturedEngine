using System.Numerics;

namespace Vultured;

/// <summary>What an <see cref="Animator"/> does while no camera sees its model, its shadow or its reflection.</summary>
public enum AnimatorCulling
{
    /// <summary>
    /// <see cref="Pose"/>, unless something other than a mesh hangs from a bone, such as a light, a collider, a sound or a
    /// script, which needs the bone to keep moving.
    /// </summary>
    Automatic,
    /// <summary>Poses the model as if it were seen, for bones that something else in the scene follows.</summary>
    Always,
    /// <summary>Leaves the bones as they are. Time, fades, events and root motion go on, and the pose is right again in the frame that shows the model.</summary>
    Pose,
    /// <summary>Stops the clips too: no events and no root motion until a camera sees the model again.</summary>
    Completely,
}

/// <summary>How often a model takes a new pose beyond a distance.</summary>
/// <param name="Distance">Metres from the camera to the model. A lens that zooms in brings the model nearer.</param>
/// <param name="Rate">Poses per second. The frames between two poses blend them, or hold the last one with <see cref="Animator.HoldPose"/>.</param>
public readonly record struct AnimatorUpdateRate(float Distance, float Rate);

/// <summary>What an <see cref="Animator"/> did with the pose in the last frame.</summary>
public enum AnimatorUpdate
{
    /// <summary>A new pose every frame.</summary>
    Full,
    /// <summary>A new pose now and then, by <see cref="Animator.UpdateRates"/> or because the frame's budget went to others.</summary>
    Reduced,
    /// <summary>Not seen: the time went on without a pose.</summary>
    Culled,
    /// <summary>Not seen, and stopped by <see cref="AnimatorCulling.Completely"/>.</summary>
    Stopped,
}

public sealed partial class Animator
{
    /// <summary>The most time spring bones make up for in one pose, and what they get to settle when a model comes back.</summary>
    private const float MaxSwing = 0.5f, Settling = 0.5f, SwingStep = 0.1f;
    /// <summary>How fast the delay of blended poses shrinks when a model may take one every frame again, in seconds per second.</summary>
    private const float CatchUp = 0.25f;

    /// <summary>The poses that a reduced rate blends between.</summary>
    private sealed class PoseTween(ModelInstance model)
    {
        public readonly PosePair From = new(model), To = new(model), Shown = new(model);
        /// <summary>Seconds the blend takes, and those it has run.</summary>
        public float Length, Age;
    }

    /// <summary>A pose for the skins and one for the nodes, the same object where the model keeps one.</summary>
    private sealed class PosePair
    {
        public readonly AnimationPose Skin, Nodes;

        public PosePair(ModelInstance model)
        {
            Skin = new(model.Rig);
            Nodes = model.NodePose == model.Pose ? Skin : new(model.Rig);
        }

        public void Copy(AnimationPose skin, AnimationPose nodes)
        {
            Skin.CopyFrom(skin);
            if (Nodes != Skin) Nodes.CopyFrom(nodes);
        }

        public void Copy(PosePair other) => Copy(other.Skin, other.Nodes);

        public void Blend(PosePair from, PosePair to, float amount)
        {
            Skin.Blend(from.Skin, to.Skin, amount);
            if (Nodes != Skin) Nodes.Blend(from.Nodes, to.Nodes, amount);
        }
    }

    private AnimatorUpdateRate[] _rates = [];
    private PoseTween? _tween;
    private bool _tweening;
    // The clips moved on, or the constraints were not applied, since the pose was made.
    private bool _moved, _unsolved;
    // The springs were not run while nobody saw the model.
    private bool _hung;
    private bool _posesNow = true;
    private bool _solved;
    // A rate holds the poses back, by distance.
    private bool _limited;
    // Seconds since the last pose, and until the next one is due.
    private float _waited, _next;
    private (long Edits, bool Free, float Reach) _hanging = (-1, false, 0);
    /// <summary>The <see cref="Node.Edits"/> from which scripts that are gathered may change <see cref="_hanging"/>, or none.</summary>
    private long? _hangingAwaits;
    private readonly Dictionary<AnimationClip, BoundingSphere> _reach = new(ReferenceEqualityComparer.Instance);
    private RootTrack? _reachRoot;

    /// <summary>What happens while no camera sees the model.</summary>
    public AnimatorCulling Culling { get; set => field = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(Culling)); }

    /// <summary>How often the model takes a new pose, by distance from the camera. Empty takes one every frame at any distance.</summary>
    /// <exception cref="ArgumentException">A distance is negative or a rate is not positive.</exception>
    public IReadOnlyList<AnimatorUpdateRate> UpdateRates
    {
        get => _rates;
        set
        {
            Validate(value);
            _rates = [.. value.OrderBy(rate => rate.Distance)];
        }
    }

    /// <summary>Holds each pose until the next one instead of blending to it: cheaper, and jerky on purpose or very far away.</summary>
    public bool HoldPose { get; set; }

    /// <summary>What the animator did with the pose in the last frame.</summary>
    public AnimatorUpdate UpdateState { get; private set; }

    /// <summary>
    /// Metres from the nearest camera to the model in the last frame drawn, as the update rates count them: with a narrow
    /// lens, the distance at which a normal one would show the model as large.
    /// </summary>
    public float ViewDistance { get; private set; }

    /// <summary>Whether a camera saw the model, its shadow or its reflection in the last frame drawn. True before the first one.</summary>
    public bool Visible { get; private set; } = true;

    /// <summary>Whether the bones are where the clips are now. False while culled, and between two poses of a reduced rate.</summary>
    public bool PoseIsCurrent => !_moved && !_unsolved && !_tweening;

    /// <summary>The box in the world around the skinned meshes in the pose they show, from the bones. Empty for a model without skins.</summary>
    public Aabb Bounds => Model.Reach is { IsEmpty: false } reach ? reach.Box(ShownPose.Skin, Model.Root.WorldMatrix) : Aabb.Empty;

    /// <summary>
    /// The ball in the world that holds the model whatever moment of the clips now playing it shows. Culling tests this one,
    /// because it stays right while the pose is not updated.
    /// </summary>
    public BoundingSphere MotionBounds
    {
        get
        {
            var sphere = LocalReach;
            if (Ragdoll?.Ball is { } ball) return ball with { Radius = ball.Radius + Hanging.Reach * AnimationReach.Margin };
            var margin = _constraints.Count > 0 || Springs.Count > 0 ? AnimationReach.Margin * AnimationReach.Margin : AnimationReach.Margin;
            return (sphere with { Radius = sphere.Radius * margin + Hanging.Reach }).Transform(Model.Root.WorldMatrix);
        }
    }

    /// <summary>
    /// Brings a pose that culling or a reduced rate left behind up to this moment, constraints included, so that a script
    /// can read the bones. Does nothing when the pose is current.
    /// </summary>
    public void RefreshPose() => Refresh(springs: true);

    internal void Refresh(bool springs)
    {
        if (PoseIsCurrent && !(springs && _hung)) return;
        _tweening = false;
        if (_moved) Evaluate();
        if (_hung)
            for (var index = 0; index < Springs.Count; index++) Springs[index].Reset();
        // Hair that nobody saw settles before it is seen, instead of falling into place.
        Solve(0, springs && _hung ? Settling : 0);
        (_unsolved, _waited) = (false, 0);
        if (springs) _hung = false;
    }

    internal static void Validate(IEnumerable<AnimatorUpdateRate>? rates)
    {
        foreach (var rate in rates ?? [])
        {
            if (!(rate.Distance >= 0 && float.IsFinite(rate.Distance))) throw new ArgumentException("An update rate starts at a distance of 0 or more.");
            if (!(rate.Rate > 0 && float.IsFinite(rate.Rate))) throw new ArgumentException("An update rate needs at least some poses per second.");
        }
    }

    /// <summary>Whether this frame may leave the pose alone while nobody sees the model.</summary>
    private bool MayCull => Culling != AnimatorCulling.Always && Model.Reach is { IsEmpty: false } && Model.FollowsRig
        && (Culling != AnimatorCulling.Automatic || Hanging.Free && Ragdoll is not { NeedsPose: true });

    private BoundingSphere LocalReach
    {
        get
        {
            if (Model.Reach is not { } shared) return default;
            if (!ReferenceEquals(_reachRoot, _root)) _reach.Clear();
            _reachRoot = _root;
            var whole = default(BoundingSphere?);
            foreach (var layer in _layers)
                foreach (var clip in layer.Clips)
                {
                    if (!_reach.TryGetValue(clip, out var sphere)) _reach[clip] = sphere = shared.Of(clip, layer.Additive ? null : _root);
                    whole = whole is { } so ? AnimationReach.Union(so, sphere) : sphere;
                }
            // A clip that does not move every bone leaves the others at rest, and it has them there in its own ball.
            return whole ?? shared.Of(null, null);
        }
    }

    /// <summary>The nodes with a behaviour, from whoever runs the scene.</summary>
    internal IReadOnlySet<Node>? Scripted { get; set; }
    /// <summary>The <see cref="Node.Edits"/> that <see cref="Scripted"/> was gathered at.</summary>
    internal long ScriptedAt { get; set; }
    private static readonly NodeComponents Bare = new();

    /// <summary>What the scene hung on the bones: whether it is only drawn, and how far its meshes stand out.</summary>
    private (long Edits, bool Free, float Reach) Hanging
    {
        get
        {
            // Only what changed on this model counts, or a game that spawns something every frame would look at every model again.
            if (_hanging.Edits != Model.Root.BranchEdits || _hangingAwaits <= ScriptedAt)
            {
                var (free, reach) = (true, 0f);
                foreach (var child in Model.Root.Children) Look(child, 1, -1, ref free, ref reach);
                _hanging = (Model.Root.BranchEdits, free, reach);
                // A script that came since the scripts were gathered is not known yet, so the next gathering is worth another look.
                _hangingAwaits = Scripted is null || ScriptedAt == Node.Edits ? null : Node.Edits;
            }
            return _hanging;
        }
    }

    /// <param name="away">How far the node is from the bone it hangs from, or below 0 for one that no bone carries.</param>
    private void Look(Node node, float scale, float away, ref bool free, ref float reach)
    {
        if (Model.IsBone(node)) away = 0;
        else if (away >= 0) away += node.Transform.Position.Length() * scale;
        scale *= Largest(node.Transform.Scale);
        if (away >= 0 && (node.Behaviours.Count > 0 || Scripted?.Contains(node) == true)) free = false;
        if (away >= 0 && node.Components is { } components)
        {
            if (free && components with
                {
                    MeshRenderer = null, Surface = null, Hitboxes = null, SpringBones = null, MorphTargets = null, DynamicLayers = null, Paint = null,
                    BakeStatic = false, BakeOccluder = false,
                } != Bare) free = false;
            if (node.MeshRenderer is { Skin: null, Mesh: { } mesh })
                reach = MathF.Max(reach, (mesh.Bounds.Center.Length() + mesh.Bounds.Radius + (mesh.Morphs?.TotalReach ?? 0)) * scale + away);
        }
        var children = node.Children;
        for (var index = 0; index < children.Count; index++) Look(children[index], scale, away, ref free, ref reach);

        static float Largest(Vector3 value) => MathF.Max(MathF.Abs(value.X), MathF.Max(MathF.Abs(value.Y), MathF.Abs(value.Z)));
    }

    /// <summary>
    /// Decides how the frame treats the model, from what the last one showed. <paramref name="phase"/>, 0 to 1, spreads the
    /// poses of a crowd over the frames.
    /// </summary>
    internal void Plan(float seconds, bool culls, float distance, float phase)
    {
        if (Ragdoll is { Moves: true })
        {
            // Physics moves the bones, and what they hit or carry goes with them, seen or not.
            (_posesNow, _tweening, _limited, UpdateState) = (true, false, false, AnimatorUpdate.Full);
            return;
        }
        if (culls && !Visible && MayCull)
        {
            UpdateState = Culling == AnimatorCulling.Completely ? AnimatorUpdate.Stopped : AnimatorUpdate.Culled;
            (_posesNow, _tweening, _limited) = (false, false, false);
            return;
        }
        var interval = culls ? Interval(distance) : 0;
        if (interval > 0 && !_limited) _next = interval * phase;
        _limited = interval > 0;
        UpdateState = _limited || _tweening ? AnimatorUpdate.Reduced : AnimatorUpdate.Full;
        _posesNow = true;
        if (_limited)
        {
            _next -= seconds;
            // Half a millisecond early beats a whole frame late.
            _posesNow = _next <= 0.0005f;
            if (_posesNow) _next = MathF.Max(0, _next + interval);
            StartTween();
        }
    }

    /// <summary>Whether the frame is to give the model a new pose that the budget counts.</summary>
    internal bool WantsPose => _posesNow && Playing;
    internal bool Unlimited => Culling == AnimatorCulling.Always || Ragdoll is { Moves: true };
    /// <summary>How long the model has waited for a pose, more for one that is near.</summary>
    internal float Urgency(float seconds) => (_waited + seconds) / (1 + ViewDistance * 0.1f);

    /// <summary>The frame's budget went to others: the pose blends on and is due again in the next frame.</summary>
    internal void Postpone()
    {
        (_posesNow, _next) = (false, 0);
        UpdateState = AnimatorUpdate.Reduced;
        StartTween();
    }

    private void StartTween()
    {
        if (_tweening) return;
        _tween ??= new(Model);
        var (skin, nodes) = FinalPose;
        _tween.Shown.Copy(skin, nodes);
        _tween.To.Copy(_tween.Shown);
        (_tween.Length, _tween.Age, _waited, _tweening) = (0, 0, 0, true);
    }

    /// <summary>The pose the constraints left, or the clips where there are none.</summary>
    private (AnimationPose Skin, AnimationPose Nodes) FinalPose =>
        _solved && _constrained is { } solved ? (Model.HasSkins ? solved.Local : solved.Nodes, solved.Nodes) : (Model.Pose, Model.NodePose);

    private (AnimationPose Skin, AnimationPose Nodes) ShownPose => _tweening ? (_tween!.Shown.Skin, _tween.Shown.Nodes) : FinalPose;

    /// <summary>The pose of the clips, or between two of them, without what constraints, springs or a ragdoll made of it.</summary>
    internal AnimationPose ClipPose => _tweening ? _tween!.Shown.Skin : Model.HasSkins ? Model.Pose : Model.NodePose;

    private float Interval(float distance)
    {
        var rate = 0f;
        foreach (var step in _rates)
            if (distance >= step.Distance) rate = step.Rate;
        return rate > 0 ? 1 / rate : 0;
    }

    /// <summary>
    /// As <see cref="Advance(float)"/> for an animator in a scene: poses the model at once when it takes a pose every frame,
    /// and leaves it to <see cref="Settle"/> otherwise.
    /// </summary>
    internal void AdvancePlanned(float seconds)
    {
        if (UpdateState == AnimatorUpdate.Stopped || Ragdoll is { HoldsClips: true })
        {
            _raised.Clear();
            _changes.Clear();
            RootMotion = RootMotionDelta.None;
            return;
        }
        Advance(seconds, evaluate: _posesNow && !_tweening);
    }

    /// <summary>The part of the frame after physics: the constraints and springs of a new pose, or the blend towards the last one.</summary>
    internal void Settle(float seconds)
    {
        if (UpdateState is AnimatorUpdate.Culled or AnimatorUpdate.Stopped)
        {
            _unsolved = _hung = true;
            return;
        }
        if (!_tweening)
        {
            SolveConstraints(seconds);
            _unsolved = false;
            return;
        }
        var tween = _tween!;
        _waited += seconds;
        if (_posesNow)
        {
            tween.From.Copy(tween.Shown);
            if (_moved) Compute();
            Solve(_waited, MathF.Min(_waited, MaxSwing));
            _unsolved = false;
            var (skin, nodes) = FinalPose;
            tween.To.Copy(skin, nodes);
            // The blend lasts as long as the pose took to come. That shrinks bit by bit when they come faster again.
            (tween.Length, tween.Age) = (MathF.Max(_waited, tween.Length - _waited * CatchUp), 0);
            var caughtUp = !_limited && _waited <= seconds && (HoldPose || tween.Length <= _waited);
            _waited = 0;
            if (caughtUp || HoldPose)
            {
                tween.Shown.Copy(tween.To);
                Show(tween.Shown);
                _tweening = !caughtUp;
                return;
            }
        }
        if (HoldPose) return;
        tween.Age += seconds;
        var amount = tween.Length > 0 ? MathF.Min(1, tween.Age / tween.Length) : 1;
        if (amount >= 0.9999f) tween.Shown.Copy(tween.To);
        else tween.Shown.Blend(tween.From, tween.To, amount);
        Show(tween.Shown);
    }

    private void Show(PosePair pose)
    {
        Model.ApplyNodes(pose.Nodes);
        Model.ApplySkins(pose.Skin);
    }

    /// <summary>
    /// What the frame about to be drawn makes of the model. One that comes into view with an old pose gets the right one now,
    /// before anybody sees it. Returns whether it did.
    /// </summary>
    internal bool See(bool visible, float distance)
    {
        (Visible, ViewDistance) = (visible, distance);
        if (!visible || UpdateState is not (AnimatorUpdate.Culled or AnimatorUpdate.Stopped) || PoseIsCurrent && !_hung) return false;
        Refresh(springs: true);
        return true;
    }
}
