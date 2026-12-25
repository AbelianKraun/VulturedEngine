using System.Numerics;
using System.Text.Json.Nodes;
using Vultured.Physics;

namespace Vultured;

public enum RagdollState
{
    /// <summary>The Animator has the character.</summary>
    Animated,
    /// <summary>Something hit it: some limbs swing and come back while the Animator goes on.</summary>
    Reacting,
    /// <summary>It fell. Physics carries every bone and the clips stand still.</summary>
    Ragdoll,
    /// <summary>On its way from the lying pose back to the Animator.</summary>
    GettingUp,
}

/// <summary>How much of a character a hit moves.</summary>
public enum RagdollReach
{
    /// <summary>The arm, the leg or the head that was hit; everything above the pelvis for the trunk.</summary>
    Automatic,
    /// <summary>The bone and those it carries.</summary>
    Bone,
    /// <summary>Everything above the pelvis, wherever the hit was.</summary>
    UpperBody,
}

/// <summary>A blow that a ragdoll felt.</summary>
/// <param name="Node">The character.</param>
/// <param name="Bone">The bone it landed on.</param>
/// <param name="Impulse">In N·s, on the character.</param>
/// <param name="By">The node of the body that hit, or null for a blow from a script or a body without a node.</param>
/// <param name="Fell">Whether it knocked the character over, rather than make it flinch.</param>
public readonly record struct RagdollImpact(Node Node, string Bone, Vector3 Point, Vector3 Impulse, Node? By, bool Fell);

/// <summary>
/// The Ragdoll component of a character at runtime, from <c>App.GetCharacterRagdoll</c>: lets it fall, gets it up again and
/// makes parts of it flinch. The browser player has no rigid bodies: there every member exists, the character stays
/// animated and the methods return false.
/// </summary>
public sealed partial class CharacterRagdoll
{
    /// <summary>Seconds in which physics takes over a bone, which hides what constraints added to the clips.</summary>
    private const float TakeOver = 0.06f;
    /// <summary>The share of a flinch that leads back to the animation.</summary>
    private const float Return = 0.45f;
    /// <summary>Metres per second below which a lying character counts as still, and seconds it has to be.</summary>
    private const float Still = 0.12f, StillFor = 0.4f;
    /// <summary>Faster than any animation: the character was put somewhere else.</summary>
    private const float Teleport = 40;
    /// <summary>What pulls a flinching limb back, per second squared, and how much of the damping that stops it from swinging.</summary>
    private const float Pull = 320, Damping = 0.75f;

    private readonly Node _node;
    private Animator? _animator;
    private AnimationRig? _rig;
    private RagdollProfile? _profile;
    private RagdollSettings? _settings, _faulty;
    private RagdollLimb[] _limbs = [];
    /// <summary>The bones that hold a limb or carry one, those above first, with the limb on each or -1.</summary>
    private (int Node, int Above, int Limb)[] _chain = [];
    private IRagdollRig? _bodies;
    private float _scale = 1;

    private BonePose[] _clip = [], _shown = [];
    private Vector3[] _linear = [], _angular = [];
    private float[] _weight = [], _left = [], _length = [];
    private Matrix4x4[] _matrices = [];
    private Quaternion[] _turns = [], _loose = [];
    private Quaternion[] _lying = [];
    private BonePose _lyingRoot;
    private bool _tracked;
    private float _rising, _riseTime, _still;
    private (int Clip, BlendSpace? Space, bool Loop, bool Playing)? _resume;
    private bool _started;

    internal CharacterRagdoll(Node node) => _node = node;

    /// <summary>The ragdolls of the scene that runs it, or null.</summary>
    internal SceneRagdolls? Scene { get; set; }

    public Node Node => _node;
    public RagdollSettings Settings => _node.Components?.CharacterRagdoll ?? new();
    public RagdollState State { get; private set; }

    /// <summary>The bodies and joints in use, or null before the scene found the model.</summary>
    public RagdollProfile? Profile => _profile;

    /// <summary>Whether this player can make the character fall. False in the browser, and while the component has no Animator or a wrong profile.</summary>
    public bool Available => Scene?.World is not null && Ready();

    /// <summary>Where the topmost bone is in the world: where a lying character lies, while its node stays where it fell.</summary>
    public Vector3 Position => _bodies is not null && State == RagdollState.Ragdoll ? _bodies.Read(0).Position
        : _limbs.Length > 0 && _animator is not null ? BoneNode(0)?.WorldMatrix.Translation ?? _node.WorldMatrix.Translation : _node.WorldMatrix.Translation;

    /// <summary>Whether a character that fell has come to rest.</summary>
    public bool IsSettled => State == RagdollState.Ragdoll && _still >= StillFor;

    /// <summary>Whether it lies with its face up. True for one that stands upright.</summary>
    public bool IsFaceUp
    {
        get
        {
            if (_limbs.Length == 0 || _profile is null) return true;
            var trunk = Math.Max(0, Array.FindIndex(_limbs, static limb => limb.Settings.Part == RagdollPart.Chest));
            var rotation = _bodies is not null && State == RagdollState.Ragdoll ? _bodies.Read(trunk).Rotation : _clip[trunk].Rotation;
            var ahead = Vector3.Transform(Vector3.Transform(_profile.Forward, Quaternion.Inverse(_limbs[trunk].Rest.Rotation)), rotation);
            return ahead.Y >= -0.01f * _profile.Forward.Length();
        }
    }

    /// <summary>Something hit the character hard enough to matter, or a script did with <see cref="Hit(string, Vector3, Vector3?, float?, RagdollReach)"/>.</summary>
    public event Action<RagdollImpact>? Struck;

    /// <summary>The state changed; the argument is the one before.</summary>
    public event Action<RagdollState>? StateChanged;

    /// <summary>
    /// Lets the character fall from its pose, with the speed the animation gave every bone. A Character component on the
    /// node or above it stands aside until it gets up.
    /// </summary>
    /// <returns>False when it lies already or cannot fall.</returns>
    public bool Fall()
    {
        if (!Topple(out var before)) return false;
        Tell(before);
        return true;
    }

    /// <summary>Lets it fall without a word: a handler of <see cref="StateChanged"/> may destroy the character, so it hears of it last.</summary>
    private bool Topple(out RagdollState before)
    {
        before = State;
        if (State == RagdollState.Ragdoll || !Prepare()) return false;
        // Whoever flinches or rises shows the bodies already.
        var shown = State != RagdollState.Animated;
        for (var limb = 0; limb < _limbs.Length; limb++)
        {
            if (!_bodies!.IsFree(limb)) _bodies.Free(limb, _linear[limb], _angular[limb]);
            _bodies.Drive(limb, 0, Settings.JointFriction);
            if (State == RagdollState.GettingUp) _weight[limb] = 1;
            else if (!shown) _weight[limb] = 0;
            _left[limb] = 0;
        }
        _bodies!.Solid = true;
        _bodies.CapsuleAway = true;
        _still = 0;
        Resume(0);
        State = RagdollState.Ragdoll;
        return true;
    }

    /// <summary>As <see cref="Fall()"/>, pushed at a bone.</summary>
    /// <param name="impulse">In N·s, along the axes of the world.</param>
    /// <param name="bone">The bone that takes it, or null for the topmost one.</param>
    /// <param name="point">Where, in the world. Null pushes the middle of the bone.</param>
    public bool Fall(Vector3 impulse, string? bone = null, Vector3? point = null)
    {
        if (!Topple(out var before)) return false;
        var limb = bone is null ? 0 : LimbOf(bone);
        if (limb < 0)
        {
            Tell(before);
            return true;
        }
        _bodies!.Push(limb, impulse, point);
        var impact = new RagdollImpact(_node, _limbs[limb].Settings.Bone, point ?? _bodies.Read(limb).Position, impulse, null, true);
        Tell(before);
        Struck?.Invoke(impact);
        return true;
    }

    /// <summary>
    /// Makes the part of the character that was hit swing with the blow and come back to the animation. A character that
    /// lies is pushed. A bone without a body passes the blow to the one that carries it.
    /// </summary>
    /// <param name="bone">The bone that was hit, such as <see cref="HitboxHit.Bone"/>.</param>
    /// <param name="impulse">In N·s, along the axes of the world. A punch has about 10, a thrown ball 5.</param>
    /// <param name="point">Where, in the world. Null pushes the middle of the bone.</param>
    /// <param name="seconds">How long it lasts, or null for <see cref="RagdollSettings.ReactionTime"/>.</param>
    /// <returns>False when the model has no such bone or the character cannot react.</returns>
    public bool Hit(string bone, Vector3 impulse, Vector3? point = null, float? seconds = null, RagdollReach reach = RagdollReach.Automatic)
    {
        ArgumentNullException.ThrowIfNull(bone);
        if (seconds is { } time && !(time > 0 && float.IsFinite(time))) throw new ArgumentOutOfRangeException(nameof(seconds));
        if (!float.IsFinite(impulse.LengthSquared())) throw new ArgumentOutOfRangeException(nameof(impulse));
        if (!Ready() || LimbOf(bone) is not (>= 0 and var limb) || State == RagdollState.GettingUp) return false;
        if (!Flinch(limb, impulse, point, seconds ?? Settings.ReactionTime, reach, out var before)) return false;
        var impact = new RagdollImpact(_node, _limbs[limb].Settings.Bone, point ?? _bodies!.Read(limb).Position, impulse, null, false);
        Tell(before);
        Struck?.Invoke(impact);
        return true;
    }

    /// <summary>As <see cref="Hit(string, Vector3, Vector3?, float?, RagdollReach)"/>, where a hitbox query found the character.</summary>
    public bool Hit(in HitboxHit hit, Vector3 impulse, float? seconds = null, RagdollReach reach = RagdollReach.Automatic) => Hit(hit.Bone, impulse, hit.Point, seconds, reach);

    private bool Flinch(int limb, Vector3 impulse, Vector3? point, float seconds, RagdollReach reach, out RagdollState before)
    {
        before = State;
        if (!Prepare()) return false;
        if (State != RagdollState.Ragdoll)
        {
            var top = Root(limb, reach);
            var any = false;
            for (var index = 1; index < _limbs.Length; index++)
            {
                if (top == 0 ? IsLeg(index) : !Carries(top, index)) continue;
                any = true;
                if (!_bodies!.IsFree(index))
                {
                    _bodies.Free(index, _linear[index], _angular[index]);
                    _weight[index] = 0;
                }
                if (seconds > _left[index]) (_left[index], _length[index]) = (seconds, seconds);
            }
            if (!any) return false;
            State = RagdollState.Reacting;
        }
        // The pelvis stays with the animation, so what sits on it takes the blow.
        if (!_bodies!.IsFree(limb)) limb = Array.FindIndex(_limbs, other => other.Parent == limb && _bodies.IsFree(Array.IndexOf(_limbs, other)));
        if (limb >= 0) _bodies.Push(limb, impulse, point);
        return true;
    }

    /// <summary>The limb whose branch a hit moves; 0 for all but the legs.</summary>
    private int Root(int limb, RagdollReach reach)
    {
        if (reach == RagdollReach.UpperBody) return 0;
        if (reach == RagdollReach.Bone) return limb;
        var top = limb;
        for (var above = limb; above > 0; above = _limbs[above].Parent)
        {
            switch (_limbs[above].Settings.Part)
            {
                case RagdollPart.Spine or RagdollPart.Chest: return above == limb ? 0 : top;
                case RagdollPart.Pelvis: return top;
            }
            top = above;
            if (_limbs[above].Settings.Part == RagdollPart.Other) return limb;
        }
        return top;
    }

    private bool IsLeg(int limb)
    {
        for (var above = limb; above >= 0; above = _limbs[above].Parent)
            if (_limbs[above].Settings.Part is RagdollPart.LeftUpperLeg or RagdollPart.RightUpperLeg) return true;
        return false;
    }

    private bool Carries(int above, int limb)
    {
        for (; limb >= 0; limb = _limbs[limb].Parent)
            if (limb == above) return true;
        return false;
    }

    /// <summary>
    /// Gets the character up from where it lies: moves its node there, turns it the way the body points, and blends from the
    /// lying pose into the animation. With a clip for its side, or <paramref name="clip"/>, it plays that first and then
    /// goes back to what the base layer played. A state machine goes on in the state it was in when the character fell, or at
    /// its entry when that state plays once, like an attack that the fall cut short.
    /// </summary>
    /// <param name="seconds">How long the blend takes, or null for <see cref="RagdollSettings.GetUpTime"/>.</param>
    /// <returns>False when it does not lie.</returns>
    public bool GetUp(float? seconds = null, string? clip = null)
    {
        if (seconds is { } time && !(time > 0 && float.IsFinite(time))) throw new ArgumentOutOfRangeException(nameof(seconds));
        if (State != RagdollState.Ragdoll || _bodies is null || _animator is null) return false;
        var faceUp = IsFaceUp;
        var root = _bodies.Read(0);
        var head = Array.FindIndex(_limbs, static limb => limb.Settings.Part == RagdollPart.Head);
        if (head < 0) head = Array.FindIndex(_limbs, static limb => limb.Settings.Part == RagdollPart.Chest);
        var up = head < 0 ? default : Flat(_bodies.Read(head).Position - root.Position);
        _lyingRoot = root;
        for (var limb = 1; limb < _limbs.Length; limb++)
            _lying[limb] = Quaternion.Normalize(Quaternion.Inverse(_bodies.Read(_limbs[limb].Parent).Rotation) * _bodies.Read(limb).Rotation);

        var name = clip ?? (faceUp ? Settings.FaceUpClip : Settings.FaceDownClip);
        _animator.StateMachine?.Settle();
        if (name.Length > 0)
        {
            var layer = _animator.Base;
            if (_animator.FindClip(name) < 0) Log.Write(LogLevel.Warning, $"Ragdoll on '{_node.Name}': the model has no clip '{name}' to get up with.", new(LogTopic.Game, _node));
            else
            {
                _resume = (layer.ClipIndex, layer.BlendSpace, layer.Loop, _animator.Playing);
                layer.Loop = false;
                _animator.Play(name);
            }
        }

        _bodies.Solid = false;
        ReadClip();
        Move(root.Position, up, faceUp, head);
        ReadClip();
        for (var limb = 0; limb < _limbs.Length; limb++)
        {
            _shown[limb] = _bodies.Read(limb);
            _bodies.Hold(limb);
            _weight[limb] = 1;
            _left[limb] = 0;
        }
        Array.Clear(_linear);
        Array.Clear(_angular);
        (_rising, _riseTime, _tracked) = (0, seconds ?? Settings.GetUpTime, false);
        Enter(RagdollState.GettingUp);
        return true;

        static Vector3 Flat(Vector3 value) => value with { Y = 0 };
    }

    /// <summary>Puts the node under the body and turns it so that the animation starts along it.</summary>
    private void Move(Vector3 lies, Vector3 up, bool faceUp, int head)
    {
        var animated = _clip[0].Position;
        var along = head < 0 ? default : (_clip[head].Position - animated) with { Y = 0 };
        var tall = head < 0 ? 1 : Vector3.Distance(_clip[head].Position, animated);
        // A clip that starts on the ground lies along the body. One that stands looks to the feet from the back, as if it sat up, and past the head from the front.
        var from = along.Length() > 0.5f * tall ? along
            : Vector3.TransformNormal(_profile!.Forward, _animator!.Model.Root.WorldMatrix) with { Y = 0 };
        var to = along.Length() > 0.5f * tall || !faceUp ? up : -up;
        var yaw = from.LengthSquared() > 1e-8f && to.Length() > 0.1f * tall ? MathF.Atan2(from.Z * to.X - from.X * to.Z, from.X * to.X + from.Z * to.Z) : 0;
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);

        var (mover, character) = Scene?.CharacterAbove?.Invoke(_node) ?? (_node, null);
        var world = mover.WorldMatrix;
        var place = Vector3.Transform(world.Translation - animated, turn) + lies;
        place.Y = _bodies!.Ground(lies, 3 * MathF.Max(1, _scale)) ?? Lowest();
        var parent = mover.Parent?.WorldMatrix ?? Matrix4x4.Identity;
        if (Matrix4x4.Invert(parent, out var inverse) && Matrix4x4.Decompose(parent, out _, out var above, out _))
        {
            var local = Quaternion.Inverse(above) * turn * above;
            mover.Transform.Rotation = Quaternion.Normalize(local * mover.Transform.Rotation);
            mover.Transform.Position = Vector3.Transform(place, inverse);
        }
        _bodies.CapsuleAway = false;
        if (character is { IsDestroyed: false }) character.FootPosition = place;

        float Lowest()
        {
            var low = float.PositiveInfinity;
            for (var limb = 0; limb < _limbs.Length; limb++) low = MathF.Min(low, _bodies.Read(limb).Position.Y);
            return low - 0.05f * _scale;
        }
    }

    /// <summary>Gives the character back to the Animator at once, where its node is.</summary>
    public void Reset()
    {
        Resume(0);
        if (_bodies is not null)
        {
            for (var limb = 0; limb < _limbs.Length; limb++) _bodies.Hold(limb);
            _bodies.Solid = false;
            _bodies.CapsuleAway = false;
        }
        Array.Clear(_weight);
        Array.Clear(_left);
        _tracked = false;
        Enter(RagdollState.Animated);
    }

    /// <summary>The body on a bone, or on the nearest one above it, or null while there is none.</summary>
    public PhysicsBody? GetBody(string bone) => _bodies is not null && LimbOf(bone) is >= 0 and var limb ? _bodies.Body(limb) : null;

    /// <summary>The bone that <paramref name="body"/> is on, as a ray or a collision found it, or null for a body of something else.</summary>
    public string? BoneOf(PhysicsBody body)
    {
        for (var limb = 0; _bodies is not null && limb < _limbs.Length; limb++)
            if (ReferenceEquals(_bodies.Body(limb), body)) return _limbs[limb].Settings.Bone;
        return null;
    }

    /// <summary>Draws the bodies and how far each joint reaches as debug lines in this frame.</summary>
    public void Draw()
    {
        if (!Ready()) return;
        var shown = Shows && _bodies is not null;
        if (!shown && !_tracked) ReadClip();
        RagdollGizmo.Draw(_profile!, _rig!, bone => LimbOf(bone) is >= 0 and var limb ? shown ? _bodies!.Read(limb) : _clip[limb] : null, ScaleOf(_animator!.Model.Root));
    }

    private void Enter(RagdollState state)
    {
        var before = State;
        State = state;
        Tell(before);
    }

    private void Tell(RagdollState before)
    {
        if (State != before) StateChanged?.Invoke(before);
    }

    // What the scene calls

    /// <summary>Looks again for a profile it could not find, now that there is one of this name.</summary>
    internal void Retry(string profile)
    {
        if (_faulty?.Profile == profile) _faulty = null;
    }

    internal bool HasBodies => _bodies is not null;

    /// <summary>The bodies move bones and no nodes, so a session that looks for a difference has to ask for them.</summary>
    internal void AddTo(SessionSum sum)
    {
        sum.Add((ulong)State);
        if (_bodies is null || State == RagdollState.Animated) return;
        for (var limb = 0; limb < _limbs.Length; limb++)
        {
            var (place, turn) = _bodies.Read(limb);
            sum.Add(place);
            sum.Add(turn.X, turn.Y);
            sum.Add(turn.Z, turn.W);
        }
    }

    /// <summary>The clips stand still while the character lies.</summary>
    internal bool HoldsClips => State == RagdollState.Ragdoll;
    /// <summary>A clip that gets the character up has the base layer, so a state machine there waits for its end.</summary>
    internal bool HoldsMachine => State == RagdollState.GettingUp && _resume is not null;
    /// <summary>Physics moves the bones, so the model takes a pose in every frame whoever looks.</summary>
    internal bool Moves => State is RagdollState.Reacting or RagdollState.GettingUp || State == RagdollState.Ragdoll && !(_bodies?.Asleep ?? true);
    /// <summary>The bodies need the bones to go on, seen or not.</summary>
    internal bool NeedsPose => _bodies is not null && State == RagdollState.Animated;
    internal bool Shows => State != RagdollState.Animated;
    /// <summary>Whether nothing of the animation is left for constraints to correct.</summary>
    internal bool Covers => State == RagdollState.Ragdoll && _weight.Length > 0 && _weight[0] >= 1;

    /// <summary>The ball around the bodies while physics has them.</summary>
    internal BoundingSphere? Ball
    {
        get
        {
            if (!Shows || _bodies is null) return null;
            var center = _bodies.Read(0).Position;
            var radius = 0f;
            for (var limb = 0; limb < _limbs.Length; limb++)
            {
                var shape = _limbs[limb].Settings.Rounded.Bounds;
                radius = MathF.Max(radius, Vector3.Distance(center, _bodies.Read(limb).Position) + (shape.Center.Length() + shape.Radius) * _scale);
            }
            // Skin stands out of the bodies, and hands without one of their own out of the arms.
            return new(center, radius * 1.35f);
        }
    }

    /// <summary>Once a frame before the physics: tells the bodies where the animation goes, and moves the flinches, the wait and the rise on.</summary>
    internal void Update(float seconds)
    {
        if (!Ready())
        {
            if (_bodies is not null || State != RagdollState.Animated) Release();
            return;
        }
        if (Scene?.World is null) return;
        if (!_started)
        {
            _started = true;
            if (Settings.StartLimp && State == RagdollState.Animated)
            {
                Track(0);
                Fall();
                // There is no animation yet that physics could take over from.
                Array.Fill(_weight, 1);
            }
        }
        if (seconds <= 0) return;
        switch (State)
        {
            case RagdollState.Animated:
                Track(seconds);
                if (Settings.FollowAnimation) Prepare();
                else if (_bodies is not null) Drop();
                break;
            case RagdollState.Reacting:
                Track(seconds);
                React(seconds);
                break;
            case RagdollState.Ragdoll:
                for (var limb = 0; limb < _limbs.Length; limb++) _weight[limb] = MathF.Min(1, _weight[limb] + seconds / TakeOver);
                _still = _bodies!.Asleep || _bodies.Speed < Still * MathF.Max(1, _scale) ? _still + seconds : 0;
                if (Settings.GetUpAfter > 0 && _still >= StillFor + Settings.GetUpAfter) GetUp();
                break;
            case RagdollState.GettingUp:
                Rise(seconds);
                break;
        }
        if (State != RagdollState.Ragdoll) _bodies?.Follow(State == RagdollState.GettingUp ? _shown : _clip);
    }

    private void React(float seconds)
    {
        var busy = false;
        var strength = Settings.ReactionStrength;
        for (var limb = 1; limb < _limbs.Length; limb++)
        {
            if (_left[limb] <= 0) continue;
            _left[limb] -= seconds;
            if (_left[limb] <= 0)
            {
                _bodies!.Hold(limb);
                (_left[limb], _weight[limb]) = (0, 0);
                continue;
            }
            busy = true;
            var passed = 1 - _left[limb] / _length[limb];
            // First it gives way, then the muscles take hold.
            var pull = Pull * strength * float.Lerp(0.25f, 1, Smooth(passed / (1 - Return)));
            _bodies!.Drive(limb, pull, Settings.JointFriction + 2 * Damping * MathF.Sqrt(pull));
            _weight[limb] = MathF.Min(MathF.Min(1, _weight[limb] + seconds / TakeOver), Smooth(_left[limb] / (_length[limb] * Return)));
        }
        if (!busy) Enter(RagdollState.Animated);
    }

    private void Rise(float seconds)
    {
        _rising += seconds;
        Array.Fill(_weight, 1 - Smooth(_rising / _riseTime));
        if (_rising < _riseTime || _resume is not null && !_animator!.Base.Finished && _animator.Playing) return;
        Resume(0.25f);
        Array.Clear(_weight);
        _tracked = false;
        ReadClip();
        Enter(RagdollState.Animated);
    }

    /// <summary>Goes back to what the base layer played before the clip that got the character up.</summary>
    private void Resume(float fade)
    {
        if (_resume is not var (clip, space, loop, playing) || _animator is null) return;
        _resume = null;
        _animator.Base.Loop = loop;
        if (_animator.StateMachine is { State.Length: > 0 } machine) machine.Resume(fade);
        else if (space is not null && _animator.BlendSpaces.Contains(space)) _animator.Base.Play(space.Name, fade);
        else if (clip >= 0) _animator.Base.Play(clip, fade);
        else _animator.Base.Stop(fade);
        _animator.Playing = playing || fade > 0;
    }

    /// <summary>Lays what physics did over the pose of the clips and the constraints.</summary>
    internal void Apply(ConstrainedPose pose)
    {
        if (!Shows || _bodies is null) return;
        var toModel = Quaternion.Inverse(pose.WorldRotation);
        var rising = State == RagdollState.GettingUp;
        var local = pose.Local;
        for (var index = 0; index < _chain.Length; index++)
        {
            var (node, above, limb) = _chain[index];
            var carried = above < 0 ? Quaternion.Identity : _loose[above];
            if (limb < 0)
            {
                _loose[index] = Quaternion.Normalize(carried * local.Rotation[node]);
                continue;
            }
            var parent = _limbs[limb].Parent;
            var world = !rising ? _bodies.Read(limb) : limb == 0 ? _lyingRoot : default;
            var turn = Quaternion.Normalize(rising && limb > 0 ? _loose[ChainOf(parent)] * _lying[limb] : toModel * world.Rotation);
            _loose[index] = turn;
            if (_weight[limb] <= 0) continue;
            var wanted = Quaternion.Normalize(Quaternion.Inverse(carried) * turn);
            pose.SetRotation(node, _weight[limb] >= 1 ? wanted : Quaternion.Normalize(Quaternion.Slerp(local.Rotation[node], wanted, _weight[limb])));
            // The skeleton keeps its lengths, so only the topmost bone moves.
            if (limb > 0) continue;
            var place = Vector3.Transform(world.Position, pose.FromWorld);
            var over = above < 0 ? Matrix4x4.Identity : pose.Matrix(_chain[above].Node);
            if (Matrix4x4.Invert(over, out var back)) pose.SetPosition(node, Vector3.Lerp(local.Translation[node], Vector3.Transform(place, back), _weight[limb]));
        }
        if (!rising) return;
        for (var limb = 0; limb < _limbs.Length; limb++)
            _shown[limb] = new(Vector3.Transform(pose.Position(_limbs[limb].Node), pose.ToWorld), Quaternion.Normalize(pose.WorldRotation * pose.Rotation(_limbs[limb].Node)));
    }

    private int ChainOf(int limb)
    {
        for (var index = 0; index < _chain.Length; index++)
            if (_chain[index].Limb == limb) return index;
        return -1;
    }

    /// <summary>A moving body hit a held limb.</summary>
    /// <returns>Whether the limb is free now and takes the blow.</returns>
    internal bool Feel(int limb, Vector3 impulse, Vector3 point, Node? by)
    {
        var settings = Settings;
        var strength = impulse.Length();
        var bone = _limbs[limb].Settings.Bone;
        if (settings.KnockdownImpulse > 0 && strength >= settings.KnockdownImpulse)
        {
            if (!Topple(out var stood)) return false;
            _bodies!.Push(limb, impulse, point);
            Tell(stood);
            Struck?.Invoke(new(_node, bone, point, impulse, by, true));
            return true;
        }
        if (!(settings.ReactionImpulse > 0 && strength >= settings.ReactionImpulse) || State is not (RagdollState.Animated or RagdollState.Reacting)) return false;
        if (!Flinch(limb, impulse, point, settings.ReactionTime, RagdollReach.Automatic, out var before)) return false;
        Tell(before);
        Struck?.Invoke(new(_node, bone, point, impulse, by, false));
        return true;
    }

    /// <summary>An explosion reached a limb. A character that it knocks over is then pushed with everything else around.</summary>
    internal void FeelBlast(int limb, Vector3 impulse)
    {
        var settings = Settings;
        if (State is not (RagdollState.Animated or RagdollState.Reacting)) return;
        var fell = settings.KnockdownImpulse > 0 && impulse.Length() >= settings.KnockdownImpulse;
        if (!fell && !(settings.ReactionImpulse > 0 && impulse.Length() >= settings.ReactionImpulse)) return;
        var point = _bodies!.Read(limb).Position;
        var bone = _limbs[limb].Settings.Bone;
        if (!(fell ? Topple(out var before) : Flinch(limb, impulse, null, settings.ReactionTime, RagdollReach.Automatic, out before))) return;
        Tell(before);
        Struck?.Invoke(new(_node, bone, point, impulse, null, fell));
    }

    /// <summary>Lets go of the bodies and of the Animator, as when the node leaves the scene.</summary>
    internal void Release()
    {
        Resume(0);
        Drop();
        Array.Clear(_weight);
        Array.Clear(_left);
        if (_animator is not null && _animator.Ragdoll == this) _animator.Ragdoll = null;
        (_animator, _rig, _profile, _settings, _faulty, _limbs, _chain, _tracked, _started) = (null, null, null, null, null, [], [], false, false);
        // Nobody is left who could do something about it.
        State = RagdollState.Animated;
    }

    private void Drop()
    {
        _bodies?.Dispose();
        _bodies = null;
    }

    /// <summary>Makes the bodies when there are none yet, at the pose of the clips.</summary>
    private bool Prepare()
    {
        if (!Ready() || Scene?.World is not { } world) return false;
        var scale = ScaleOf(_animator!.Model.Root);
        if (_bodies is not null && State == RagdollState.Animated && MathF.Abs(scale / _scale - 1) > 0.01f) Drop();
        if (_bodies is not null) return true;
        if (!(scale > 1e-3f)) return false;
        _scale = scale;
        if (!_tracked) ReadClip();
        _bodies = world.Create(this, _profile!, _limbs, _clip, scale, Scene.CharacterAbove?.Invoke(_node)?.Character);
        return true;
    }

    /// <summary>Finds the Animator, the profile and the bones, again whenever one of them changed.</summary>
    private bool Ready()
    {
        var settings = _node.Components?.CharacterRagdoll;
        if (Scene is null || settings is null) return false;
        var animator = Scene.AnimatorOf(_node);
        if (animator is null) return false;
        if (ReferenceEquals(settings, _faulty) && ReferenceEquals(animator, _animator)) return false;
        try
        {
            if (!ReferenceEquals(settings, _settings)) settings.Validate();
            var profile = Scene.ProfileOf(settings, animator);
            if (profile is null)
            {
                _animator = animator;
                return false;
            }
            if (ReferenceEquals(profile, _profile) && ReferenceEquals(animator, _animator))
            {
                if (_settings is { } old && !ReferenceEquals(old, settings) && old.Layer != settings.Layer && _bodies is not null) _bodies.Layer = settings.Layer;
                _settings = settings;
                return true;
            }
            // Bones of another skeleton cannot take over halfway.
            var before = State;
            if (_bodies is not null || State != RagdollState.Animated)
            {
                Resume(0);
                Drop();
                State = RagdollState.Animated;
            }
            Bind(animator, profile);
            (_settings, _faulty) = (settings, null);
            Tell(before);
            return Scene is not null;
        }
        catch (Exception error) when (error is ArgumentException or KeyNotFoundException or IOException or InvalidDataException)
        {
            (_faulty, _animator, _profile) = (settings, animator, null);
            Log.Write(LogLevel.Warning, $"Ragdoll on '{_node.Name}': {error.Message}", new(LogTopic.Game, _node));
            return false;
        }
    }

    private void Bind(Animator animator, RagdollProfile profile)
    {
        profile.Validate();
        var rig = animator.Model.Rig;
        var bones = profile.Bones.Select(bone => (Bone: bone, Node: rig.Find(bone.Bone))).ToArray();
        if (Array.Find(bones, static entry => entry.Node < 0).Bone is { } missing) throw new ArgumentException($"the model has no bone '{missing.Bone}'.");
        var limbs = new List<RagdollLimb>();
        foreach (var (bone, node) in bones.OrderBy(entry => Up(rig, entry.Node).Count()))
        {
            var parent = Up(rig, node).Skip(1).Select(above => limbs.FindIndex(limb => limb.Node == above)).Where(static limb => limb >= 0).DefaultIfEmpty(-1).First();
            if (parent < 0 && limbs.Count > 0) throw new ArgumentException($"no bone of the ragdoll carries both '{limbs[0].Settings.Bone}' and '{bone.Bone}'.");
            limbs.Add(new(node, parent, bone, new(rig.RestPosition(node), rig.RestRotation(node))));
        }
        var chain = new List<(int Node, int Above, int Limb)>();
        foreach (var node in limbs.SelectMany(limb => Up(rig, limb.Node)).Distinct().OrderBy(node => Up(rig, node).Count()).ToArray())
            chain.Add((node, chain.FindIndex(entry => entry.Node == rig.Parents[node]), limbs.FindIndex(limb => limb.Node == node)));

        if (_animator is not null && _animator != animator && _animator.Ragdoll == this) _animator.Ragdoll = null;
        (_animator, _rig, _profile, _limbs, _chain, _tracked) = (animator, rig, profile, [.. limbs], [.. chain], false);
        animator.Ragdoll = this;
        var count = limbs.Count;
        (_clip, _shown, _linear, _angular) = (new BonePose[count], new BonePose[count], new Vector3[count], new Vector3[count]);
        (_weight, _left, _length, _lying) = (new float[count], new float[count], new float[count], new Quaternion[count]);
        (_matrices, _turns, _loose) = (new Matrix4x4[chain.Count], new Quaternion[chain.Count], new Quaternion[chain.Count]);

        static IEnumerable<int> Up(AnimationRig rig, int node)
        {
            for (; node >= 0; node = rig.Parents[node]) yield return node;
        }
    }

    /// <summary>The limb on a bone of the model, or on the nearest one above it that has a body; -1 for a name the model lacks.</summary>
    private int LimbOf(string bone)
    {
        if (_rig is null) return -1;
        for (var node = _rig.Find(bone); node >= 0; node = _rig.Parents[node])
            for (var limb = 0; limb < _limbs.Length; limb++)
                if (_limbs[limb].Node == node) return limb;
        return -1;
    }

    private Node? BoneNode(int limb) => _animator!.Model.Root.Find(_limbs[limb].Settings.Bone);

    /// <summary>Follows the bones of the clips and how fast they go.</summary>
    private void Track(float seconds)
    {
        if (!_tracked)
        {
            ReadClip();
            Array.Clear(_linear);
            Array.Clear(_angular);
            _tracked = true;
            return;
        }
        _clip.CopyTo(_shown, 0);
        ReadClip();
        if (seconds <= 0) return;
        var jumped = Vector3.Distance(_clip[0].Position, _shown[0].Position) > Teleport * MathF.Max(1, _scale) * seconds;
        for (var limb = 0; limb < _limbs.Length; limb++)
        {
            _linear[limb] = jumped ? default : (_clip[limb].Position - _shown[limb].Position) / seconds;
            _angular[limb] = jumped ? default : Spin(_shown[limb].Rotation, _clip[limb].Rotation, seconds);
        }
    }

    private static Vector3 Spin(Quaternion from, Quaternion to, float seconds)
    {
        var turn = Quaternion.Normalize(to * Quaternion.Conjugate(from));
        var axis = new Vector3(turn.X, turn.Y, turn.Z);
        var length = axis.Length();
        return length < 1e-6f ? default : axis * (MathF.CopySign(2 * MathF.Atan2(length, MathF.Abs(turn.W)), turn.W) / (length * seconds));
    }

    /// <summary>Where the clips have the limbs in the world, before constraints and springs.</summary>
    private void ReadClip()
    {
        var pose = _animator!.ClipPose;
        var world = _animator.Model.Root.WorldMatrix;
        if (!Matrix4x4.Decompose(world, out _, out var rotation, out _)) return;
        for (var index = 0; index < _chain.Length; index++)
        {
            var (node, above, limb) = _chain[index];
            _matrices[index] = Matrix4x4.CreateScale(pose.Scale[node]) * Matrix4x4.CreateFromQuaternion(pose.Rotation[node]) * Matrix4x4.CreateTranslation(pose.Translation[node])
                * (above < 0 ? world : _matrices[above]);
            _turns[index] = (above < 0 ? rotation : _turns[above]) * pose.Rotation[node];
            if (limb >= 0) _clip[limb] = new(_matrices[index].Translation, Quaternion.Normalize(_turns[index]));
        }
    }

    /// <summary>The size of a character whose axes may differ, as bodies cannot be stretched.</summary>
    internal static float ScaleOf(Node node)
    {
        var axes = HitboxFit.AxisLengths(node.WorldMatrix);
        return MathF.Cbrt(axes.X * axes.Y * axes.Z);
    }

    private static float Smooth(float value)
    {
        value = Math.Clamp(value, 0, 1);
        return value * value * (3 - 2 * value);
    }

    // Saves

    /// <summary>The pose and speed of a character that lies, or null for any other: those come back animated.</summary>
    internal JsonObject? WriteState()
    {
        if (State != RagdollState.Ragdoll || _bodies is null) return null;
        var bones = new JsonArray();
        for (var limb = 0; limb < _limbs.Length; limb++)
        {
            var (pose, motion) = (_bodies.Read(limb), _bodies.Velocity(limb));
            bones.Add((JsonNode)new JsonObject
            {
                ["bone"] = _limbs[limb].Settings.Bone,
                ["position"] = ScriptValue.Write(ScriptFieldKind.Vector3, pose.Position), ["rotation"] = ScriptValue.Write(ScriptFieldKind.Rotation, pose.Rotation),
                ["linearVelocity"] = ScriptValue.Write(ScriptFieldKind.Vector3, motion.Linear), ["angularVelocity"] = ScriptValue.Write(ScriptFieldKind.Vector3, motion.Angular),
            });
        }
        return new() { ["bones"] = bones };
    }

    /// <summary>Puts the character where <see cref="WriteState"/> found it.</summary>
    internal void ReadState(JsonObject? state)
    {
        // Whatever the scene starts with, the save says how it stands.
        _started = true;
        if (state?["bones"] is not JsonArray bones)
        {
            Reset();
            return;
        }
        Reset();
        if (!Topple(out var before)) return;
        foreach (var entry in bones.OfType<JsonObject>())
        {
            if ((string?)entry["bone"] is not { } bone || Array.FindIndex(_limbs, limb => limb.Settings.Bone == bone) is not (>= 0 and var limb)) continue;
            _bodies!.Place(limb, new((Vector3)ScriptValue.Read(ScriptFieldKind.Vector3, entry["position"]), (Quaternion)ScriptValue.Read(ScriptFieldKind.Rotation, entry["rotation"])));
            _bodies.Hold(limb);
            _bodies.Free(limb, (Vector3)ScriptValue.Read(ScriptFieldKind.Vector3, entry["linearVelocity"]), (Vector3)ScriptValue.Read(ScriptFieldKind.Vector3, entry["angularVelocity"]));
            _bodies.Drive(limb, 0, Settings.JointFriction);
        }
        Array.Fill(_weight, 1);
        Tell(before);
    }
}
