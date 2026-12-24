using System.IO.Enumeration;
using System.Numerics;
using Vultured.Animation;
using Vultured.Physics;

namespace Vultured;

/// <summary>
/// The runtime half of the Spring bones component, from <c>App.GetSpringBones(node)</c>. It exists while the node has
/// <see cref="NodeComponents.SpringBones"/> settings. The chains move in steps of 1/120 s of game time whatever the frame
/// rate, after the Animator's constraints and before the scripts' LateUpdate.
/// </summary>
public sealed class SpringBones
{
    private const float Step = 1f / 120;
    // A tenth of a second: a longer frame swings as if it had lasted that.
    private const int MaxSteps = 12;
    private const int Passes = 4;
    private const float DefaultLength = 0.1f;

    /// <summary>
    /// The far end of a swinging bone, which is the head of the next one, or a tip past the last. A chain hangs from an
    /// anchor, which is the head of its first bone and has no <see cref="Parent"/>. The children of a joint are
    /// neighbours in the array and come after it.
    /// </summary>
    private struct Joint
    {
        public int Parent;
        public int FirstChild, Children;
        /// <summary>The bone that starts here; -1 for a tip.</summary>
        public int Bone;
        /// <summary>The settings of the bone that ends here.</summary>
        public int Chain;
        public float Along;
        /// <summary>Where a tip is from the bone before it, along that bone's axes and in model metres.</summary>
        public Vector3 Tip;

        // What the settings come to here.
        public float Pull, Brake, Drag, Radius;
        public Vector3 Gravity;

        // The simulation, in the world.
        public Vector3 Position, Velocity, Goal;
        /// <summary>From the animated pose to the simulated one, after the last two steps.</summary>
        public Vector3 Before, Now;
        /// <summary>The animated pose at the frame before, this frame and the step being taken.</summary>
        public Vector3 From, To, Target;
        /// <summary>From the animated direction of the bone that starts here to the simulated one.</summary>
        public Quaternion Turn;
        public Vector3 Shown;
    }

    private struct Collider
    {
        public int Settings, Bone, End;
        public float Radius;
        public Vector3 FromA, FromB, ToA, ToB, A, B;
    }

    private struct BonePose
    {
        public Matrix4x4 World;
        public Quaternion Rotation;
        public Vector3 Translation, Scale;
        public Quaternion Local;
    }

    private readonly FixedTimestep _clock = new(Step, MaxSteps);
    private SpringBonesSettings? _checked;
    private SpringBonesSettings _current = new();
    private bool _valid;
    private SpringRig? _rig;
    private SpringBonesSettings? _built;
    /// <summary>The nodes the joints were found on, when others joined or left them since.</summary>
    private NodeSpringRig? _before;
    private (long Edits, int Animators) _attached;
    private SpringChainSettings[]? _attachedChains;
    private Joint[] _joints = [];
    private Collider[] _colliders = [];
    // The bones that have to be known, each after the one above it, and their poses by bone.
    private int[] _needed = [];
    private BonePose[] _poses = [];
    private bool _moving;
    private Vector3 _wind;
    // The node at the last frame and at the last step.
    private (Vector3 Position, Quaternion Rotation) _frame, _step;

    internal SpringBones(Node node) => Node = node;

    public Node Node { get; }

    /// <summary>
    /// The component's settings on the node. Assigning replaces them, as editing the component does. The chains keep
    /// swinging through a change unless it picks other bones.
    /// </summary>
    public SpringBonesSettings Settings
    {
        get => Node.Components?.SpringBones ?? _current;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            Node.Components = (Node.Components ?? new()) with { SpringBones = value };
        }
    }

    /// <summary>How much of the swing shows, from 0 to 1: <see cref="SpringBonesSettings.Weight"/>.</summary>
    public float Weight { get => Settings.Weight; set => Settings = Settings with { Weight = value }; }

    /// <summary>The names of the bones that swing, each after the one above it. Empty until the first frame has found them.</summary>
    public IReadOnlyList<string> Bones { get; private set; } = [];

    /// <summary>The wind the chains felt in the last frame, in m/s: the scene's and the component's own.</summary>
    public Vector3 Wind => _wind;

    /// <summary>
    /// Starts the chains over from the animated pose, at rest. Call it after moving a character to another place by less
    /// than <see cref="SpringBonesSettings.TeleportDistance"/>, where the jump would swing its hair.
    /// </summary>
    public void Reset() => _moving = false;

    /// <summary>Follows the settings. False when there is nothing to swing.</summary>
    internal bool Refresh()
    {
        if (Node.Components?.SpringBones is not { } settings) return false;
        if (!ReferenceEquals(settings, _checked))
        {
            _checked = settings;
            try
            {
                settings.Validate();
                (_valid, _current) = (true, settings);
            }
            catch (ArgumentException error)
            {
                _valid = false;
                Log.Write(LogLevel.Warning, $"Spring bones on '{Node.Name}': {error.Message}", new(LogTopic.Game, Node));
            }
        }
        return _valid && !_current.IsEmpty;
    }

    /// <summary>The Animator whose model has the bones, or null when plain nodes do.</summary>
    internal Animator? Host { get; private set; }

    /// <summary>
    /// Finds what the chains are made of: the model of an Animator on the node, above it or below it, whichever has the
    /// bones, else the nodes below the component.
    /// </summary>
    internal void Attach(IReadOnlyDictionary<Node, Animator> animators)
    {
        var state = (Node.Edits, animators.Count);
        if (_rig is not null && state == _attached && ReferenceEquals(_attachedChains, _current.Chains)
            && (Host is not { } host || animators.TryGetValue(host.Model.Root, out var current) && current == host)) return;
        (_attached, _attachedChains) = (state, _current.Chains);
        Animator? found = null;
        for (var node = Node; node is not null && found is null; node = node.Parent) found = Holding(node);
        found ??= animators.Count > 0 ? Below(Node) : null;
        if (found is not null)
        {
            if (Host != found) Use(new PoseSpringRig(found.Model), found);
        }
        else if (_rig is not NodeSpringRig nodes || !nodes.Matches())
        {
            var before = _rig as NodeSpringRig;
            before?.Restore();
            Use(new NodeSpringRig(Node), null);
            _before = before;
        }

        Animator? Holding(Node node) => animators.TryGetValue(node, out var animator)
            && _current.Chains!.Any(chain => animator.Model.Bones.Any(bone => Fits(chain.Root, bone))) ? animator : null;

        Animator? Below(Node node)
        {
            foreach (var child in node.Children)
                if ((Holding(child) ?? Below(child)) is { } animator) return animator;
            return null;
        }
    }

    private void Use(SpringRig rig, Animator? host) => (_rig, Host, _built, _before) = (rig, host, null, null);

    /// <summary>Whether the bones are nodes that <see cref="SolveNodes"/> moves, rather than an Animator's.</summary>
    internal bool OnNodes => _rig is NodeSpringRig;

    /// <summary>The wind for the next frames, from whoever runs the scene.</summary>
    internal void Blow(Vector3 scene) => _wind = _current.Wind + scene * _current.WindInfluence;

    /// <summary>
    /// Swings the bones of an Animator over the pose its constraints left. More time than one frame may take, which a model
    /// that is posed now and then asks for, passes in full, with the pose at rest after the first part.
    /// </summary>
    internal void Solve(ConstrainedPose pose, float seconds)
    {
        if (_rig is not PoseSpringRig rig) return;
        rig.Pose = pose;
        Solve(rig, seconds);
    }

    /// <summary>Swings plain nodes.</summary>
    internal void SolveNodes(float seconds)
    {
        if (_rig is not NodeSpringRig rig) return;
        rig.Restore();
        Solve(rig, seconds);
    }

    /// <summary>Reads where the bones and colliders are without moving anything, for <see cref="Draw"/>.</summary>
    internal void Look()
    {
        if (_rig is not NodeSpringRig rig) return;
        if (!ReferenceEquals(_built, _current)) Build(rig);
        if (Matrix4x4.Decompose(rig.ToWorld, out _, out var space, out _)) ReadPose(rig, space);
    }

    /// <summary>Takes the swing off nodes and forgets it. An Animator poses its model without it by itself.</summary>
    internal void Release()
    {
        Restore();
        _moving = false;
    }

    /// <summary>Takes the swing off nodes until the next solve, so that scripts and tweens find their own pose.</summary>
    internal void Restore() => (_rig as NodeSpringRig)?.Restore();

    private void Solve(SpringRig rig, float seconds)
    {
        if (!ReferenceEquals(_built, _current)) Build(rig);
        if (_joints.Length == 0) return;
        if (!Matrix4x4.Decompose(Node.WorldMatrix, out _, out var rotation, out _) || !Matrix4x4.Decompose(rig.ToWorld, out _, out var space, out _))
        {
            _moving = false;
            return;
        }
        var node = (Position: Node.WorldMatrix.Translation, Rotation: Quaternion.Normalize(rotation));
        // Without weight too: the editor draws the chains and colliders where the pose has them.
        ReadPose(rig, space);
        if (_current.Weight == 0)
        {
            _moving = false;
            return;
        }
        if (_moving && _current.TeleportDistance > 0 && Vector3.Distance(node.Position, _frame.Position) > _current.TeleportDistance)
            _moving = false;
        // Nodes move once a frame, and a long frame is a slow one.
        const float most = MaxSteps * Step;
        var first = _moving ? rig is PoseSpringRig ? MathF.Min(seconds, most) : seconds : 0;
        if (!_moving) Rest(node);
        else if (first > 0) Simulate(first, node);
        if (seconds > 0 || _frame == default)
        {
            // Between two calls at the same time, as when LateUpdate solves again, the pose changes but no time passes.
            foreach (ref var joint in _joints.AsSpan()) joint.From = joint.To;
            foreach (ref var collider in _colliders.AsSpan()) (collider.FromA, collider.FromB) = (collider.ToA, collider.ToB);
            _frame = node;
        }
        for (var left = seconds > most && rig is PoseSpringRig ? seconds - first : 0; left > 1e-4f; left -= most) Simulate(MathF.Min(left, most), node);
        Show(rig, space);
    }

    private static float Unit(in Matrix4x4 world) => Vector3.TransformNormal(Vector3.UnitY, world).Length();

    private static bool Fits(string pattern, string name) => name.Length > 0 && FileSystemName.MatchesSimpleExpression(pattern, name, ignoreCase: false);

    /// <summary>Finds the bones and turns the settings into what each joint needs. Joints that stay the same keep swinging.</summary>
    private void Build(SpringRig rig)
    {
        var (previous, old) = (_built, _joints);
        _built = _current;
        var chains = _current.Chains!;
        if (previous is null || !ReferenceEquals(previous.Chains, _current.Chains))
        {
            _joints = FindJoints(rig, chains, report: previous is null || !previous.Chains!.Select(chain => chain.Root).SequenceEqual(chains.Select(chain => chain.Root)));
            if ((previous is not null || _before is not null) && old.Length == _joints.Length
                && Enumerable.Range(0, old.Length).All(index => IsSame(old[index].Bone, _joints[index].Bone) && old[index].Parent == _joints[index].Parent))
                for (var index = 0; index < old.Length; index++)
                {
                    var fresh = _joints[index];
                    _joints[index] = old[index];
                    ref var joint = ref _joints[index];
                    (joint.Bone, joint.Chain, joint.Along, joint.Tip) = (fresh.Bone, fresh.Chain, fresh.Along, fresh.Tip);
                    (joint.Pull, joint.Brake, joint.Drag, joint.Radius, joint.Gravity) = (fresh.Pull, fresh.Brake, fresh.Drag, fresh.Radius, fresh.Gravity);
                }
            else _moving = false;
            Bones = [.. _joints.Where(joint => joint.Bone >= 0).Select(joint => rig.Name(joint.Bone))];
        }

        if (previous is null || !ReferenceEquals(previous.Colliders, _current.Colliders))
        {
            // The next pose gives a new collider its place, and the frame before had it there too.
            var colliders = new List<Collider>();
            foreach (var (settings, index) in (_current.Colliders ?? []).Select((settings, index) => (settings, index)))
            {
                if (!Find(settings.Bone, out var bone) || !Find(settings.EndBone ?? settings.Bone, out var end)) continue;
                colliders.Add(new() { Settings = index, Bone = bone, End = end, FromA = new(float.NaN) });
            }
            _colliders = [.. colliders];
        }

        _before = null;

        var needed = new List<int>();
        var known = new HashSet<int>();
        foreach (var joint in _joints) Need(joint.Bone);
        foreach (var collider in _colliders)
        {
            Need(collider.Bone);
            Need(collider.End);
        }
        _needed = [.. needed];
        if (_poses.Length != rig.Count) _poses = new BonePose[rig.Count];

        bool IsSame(int was, int now) => _before is null || was < 0 || now < 0 ? was == now : _before.NodeOf(was) == ((NodeSpringRig)rig).NodeOf(now);

        void Need(int bone)
        {
            if (bone < 0 || !known.Add(bone)) return;
            Need(rig.Parent(bone));
            needed.Add(bone);
        }

        bool Find(string name, out int bone)
        {
            bone = -1;
            if (name.Length == 0) return true;
            for (var index = 0; index < rig.Count; index++)
                if (rig.Name(index) == name)
                {
                    bone = index;
                    return true;
                }
            Log.Write(LogLevel.Warning, $"Spring bones on '{Node.Name}': there is no bone '{name}' for a collider.", new(LogTopic.Game, Node));
            return false;
        }
    }

    private Joint[] FindJoints(SpringRig rig, SpringChainSettings[] chains, bool report)
    {
        var below = new List<int>?[rig.Count];
        for (var bone = 0; bone < rig.Count; bone++)
            if (rig.Parent(bone) is >= 0 and var parent) (below[parent] ??= []).Add(bone);
        // The chain whose root each bone is. The first one in the list wins, and a pattern takes only the topmost of a line.
        var starts = new int[rig.Count];
        Array.Fill(starts, -1);
        for (var chain = 0; chain < chains.Length; chain++)
        {
            var found = false;
            for (var bone = 0; bone < rig.Count; bone++)
            {
                if (!Fits(chains[chain].Root, rig.Name(bone)) || AboveFits(bone, chains[chain].Root)) continue;
                found = true;
                if (starts[bone] < 0) starts[bone] = chain;
            }
            if (!found && report) Log.Write(LogLevel.Warning, $"Spring bones on '{Node.Name}': there is no bone '{chains[chain].Root}'.", new(LogTopic.Game, Node));
        }

        var joints = new List<Joint>();
        for (var bone = 0; bone < rig.Count; bone++)
            if (starts[bone] >= 0 && !Swings(rig.Parent(bone)))
                joints.Add(new() { Parent = -1, Bone = bone, Chain = starts[bone] });
        // Breadth first, so that the ends of one bone are neighbours. Depth counts from the root of the settings in force.
        var depths = new List<int>(new int[joints.Count]);
        for (var index = 0; index < joints.Count; index++)
        {
            var joint = joints[index];
            if (joint.Bone < 0) continue;
            var chain = starts[joint.Bone] >= 0 ? starts[joint.Bone] : joint.Chain;
            var depth = starts[joint.Bone] >= 0 ? 0 : depths[index];
            joint.FirstChild = joints.Count;
            foreach (var child in below[joint.Bone] ?? [])
                if (rig.Continues(joint.Bone, child) && !Excluded(chain, child))
                {
                    joints.Add(new() { Parent = index, Bone = child, Chain = chain });
                    depths.Add(depth + 1);
                }
            if (joints.Count == joint.FirstChild)
            {
                joints.Add(new() { Parent = index, Bone = -1, Chain = chain, Tip = Tip(joint.Bone, chains[chain].EndLength) });
                depths.Add(depth + 1);
            }
            joint.Children = joints.Count - joint.FirstChild;
            joints[index] = joint;
        }

        // How far along its chain each bone is: 0 for the first and 1 for the end of the longest branch it is on. A joint
        // where other settings start is the end of the chain above.
        var result = joints.ToArray();
        var longest = depths.ToArray();
        for (var index = result.Length - 1; index >= 0; index--)
            if (depths[index] > 1) longest[result[index].Parent] = Math.Max(longest[result[index].Parent], longest[index]);
        for (var index = 0; index < result.Length; index++)
        {
            if (depths[index] <= 1) continue;
            longest[index] = longest[result[index].Parent];
            result[index].Along = (depths[index] - 1f) / (longest[index] - 1f);
        }
        var curves = chains.Select(chain => chain.Curves.Select(curve => curve.Keys is { Length: > 0 } keys ? new AnimationCurve(keys) : null).ToArray()).ToArray();
        foreach (ref var joint in result.AsSpan())
        {
            var (settings, shares, along) = (chains[joint.Chain], curves[joint.Chain], joint.Along);
            var swing = MathF.Tau * settings.Stiffness * Share(0);
            joint.Pull = swing * swing;
            joint.Brake = 2 * settings.Damping * Share(1) * swing;
            joint.Drag = settings.Drag * Share(2);
            joint.Gravity = Vector3.Normalize(settings.GravityDirection) * (settings.Gravity * (shares[3]?.Evaluate(along) ?? 1));
            joint.Radius = settings.Radius * Share(4);

            float Share(int curve) => MathF.Max(0, shares[curve]?.Evaluate(along) ?? 1);
        }
        return result;

        bool AboveFits(int bone, string pattern)
        {
            for (var parent = rig.Parent(bone); parent >= 0; parent = rig.Parent(parent))
                if (Fits(pattern, rig.Name(parent))) return true;
            return false;
        }

        // Whether a chain that starts at this bone or above it reaches it.
        bool Swings(int bone)
        {
            for (var (at, from) = (bone, -1); at >= 0; from = at, at = rig.Parent(at))
                if (starts[at] >= 0) return Reaches(at, bone);
            return false;
        }

        bool Reaches(int start, int bone)
        {
            for (var at = bone; at != start; at = rig.Parent(at))
                if (Excluded(starts[start], at) || !rig.Continues(rig.Parent(at), at)) return Swings(rig.Parent(start));
            return true;
        }

        bool Excluded(int chain, int bone) => starts[bone] < 0 && chains[chain].Exclude is { } names && names.Any(name => Fits(name, rig.Name(bone)));

        Vector3 Tip(int bone, float length)
        {
            var along = rig.Parent(bone) is >= 0 and var parent ? rig.RestPosition(bone) - rig.RestPosition(parent) : default;
            var reach = along.Length();
            var direction = reach > 1e-5f ? Vector3.Transform(along / reach, Quaternion.Inverse(rig.RestRotation(bone))) : Vector3.UnitY;
            return direction * (length > 0 ? length : reach > 1e-5f ? reach : DefaultLength);
        }
    }

    private void ReadPose(SpringRig rig, Quaternion space)
    {
        var world = rig.ToWorld;
        foreach (var bone in _needed)
        {
            ref var pose = ref _poses[bone];
            rig.Read(bone, out pose.Translation, out pose.Local, out pose.Scale);
            var parent = rig.Parent(bone);
            pose.World = Matrix4x4.CreateScale(pose.Scale) * Matrix4x4.CreateFromQuaternion(pose.Local) * Matrix4x4.CreateTranslation(pose.Translation)
                * (parent < 0 ? world : _poses[parent].World);
            pose.Rotation = Quaternion.Normalize((parent < 0 ? space : _poses[parent].Rotation) * pose.Local);
        }
        var unit = Unit(world);
        foreach (ref var joint in _joints.AsSpan())
        {
            if (joint.Bone >= 0) joint.To = _poses[joint.Bone].World.Translation;
            else
            {
                ref var last = ref _poses[_joints[joint.Parent].Bone];
                joint.To = last.World.Translation + Vector3.Transform(joint.Tip * unit, last.Rotation);
            }
        }

        var node = Node.WorldMatrix;
        var size = Unit(node);
        var turned = Matrix4x4.Decompose(node, out _, out var rotation, out _) ? rotation : Quaternion.Identity;
        foreach (ref var collider in _colliders.AsSpan())
        {
            var settings = _current.Colliders![collider.Settings];
            collider.Radius = settings.Radius * size;
            collider.ToA = At(collider.Bone, settings.Offset);
            collider.ToB = settings.Shape == SpringColliderShape.Sphere ? collider.ToA : At(collider.End, settings.EndOffset);
            if (float.IsNaN(collider.FromA.X)) (collider.FromA, collider.FromB) = (collider.ToA, collider.ToB);
        }

        Vector3 At(int bone, Vector3 offset) => bone < 0 ? node.Translation + Vector3.Transform(offset * size, turned)
            : _poses[bone].World.Translation + Vector3.Transform(offset * size, _poses[bone].Rotation);
    }

    private void Rest((Vector3 Position, Quaternion Rotation) node)
    {
        _clock.Reset();
        foreach (ref var joint in _joints.AsSpan())
        {
            joint.Position = joint.Goal = joint.From = joint.Target = joint.To;
            joint.Velocity = joint.Before = joint.Now = default;
            joint.Turn = Quaternion.Identity;
        }
        foreach (ref var collider in _colliders.AsSpan()) (collider.FromA, collider.FromB) = (collider.ToA, collider.ToB);
        _frame = _step = node;
        _moving = true;
    }

    private void Simulate(float seconds, (Vector3 Position, Quaternion Rotation) node)
    {
        var steps = _clock.Advance(seconds);
        // A frame too long for its steps spreads them over the whole move, which then only looks faster.
        var dropped = seconds > MaxSteps * Step + 1e-4f;
        var left = _clock.Alpha * Step;
        for (var step = 1; step <= steps; step++)
        {
            var share = Math.Clamp(dropped ? (float)step / steps : 1 - (left + (steps - step) * Step) / seconds, 0, 1);
            Advance(share, (Vector3.Lerp(_frame.Position, node.Position, share), Quaternion.Slerp(_frame.Rotation, node.Rotation, share)));
        }
    }

    /// <summary>One step of the simulation, to the place <paramref name="share"/> of the way from the last frame to this one.</summary>
    private void Advance(float share, (Vector3 Position, Quaternion Rotation) node)
    {
        foreach (ref var joint in _joints.AsSpan()) joint.Target = Vector3.Lerp(joint.From, joint.To, share);
        foreach (ref var collider in _colliders.AsSpan())
            (collider.A, collider.B) = (Vector3.Lerp(collider.FromA, collider.ToA, share), Vector3.Lerp(collider.FromB, collider.ToB, share));
        var unit = Unit(Node.WorldMatrix);
        var floor = Floor(node.Position.Y, unit);
        var moved = node.Position - _step.Position;
        var turned = Quaternion.Normalize(node.Rotation * Quaternion.Inverse(_step.Rotation));
        var broken = false;

        for (var index = 0; index < _joints.Length; index++)
        {
            ref var from = ref _joints[index];
            if (from.Parent < 0)
            {
                from.Velocity = (from.Target - from.Position) / Step;
                from.Position = from.Target;
            }
            if (from.Children == 0) continue;
            // A bone carries the next one round with it, so each springs back to its pose relative to the one above.
            var above = from.Parent < 0 ? Quaternion.Identity : _joints[from.Parent].Turn;
            var (animated, simulated) = (Vector3.Zero, Vector3.Zero);
            for (var child = from.FirstChild; child < from.FirstChild + from.Children; child++)
            {
                ref var joint = ref _joints[child];
                var settings = _current.Chains![joint.Chain];
                var length = float.Lerp(Vector3.Distance(joint.From, from.From), Vector3.Distance(joint.To, from.To), share);
                var way = joint.Target - from.Target;
                // Half a turn in one frame passes through the middle.
                if (way.LengthSquared() < 1e-6f * length * length) way = joint.To - from.To;
                if (length < 1e-6f)
                {
                    (joint.Position, joint.Goal, joint.Velocity) = (from.Position, from.Position, from.Velocity);
                    continue;
                }
                way = Vector3.Transform(Vector3.Normalize(way), above);
                var goal = from.Position + way * length;

                // What the chain does not feel of the node's movement it makes along with it.
                var (start, before, speed) = (joint.Position, joint.Goal, joint.Velocity);
                if (settings.TurnInertia < 1)
                {
                    var carry = Quaternion.Slerp(Quaternion.Identity, turned, 1 - settings.TurnInertia);
                    start = _step.Position + Vector3.Transform(start - _step.Position, carry);
                    before = _step.Position + Vector3.Transform(before - _step.Position, carry);
                    speed = Vector3.Transform(speed, carry);
                }
                if (settings.MoveInertia < 1)
                {
                    start += moved * (1 - settings.MoveInertia);
                    before += moved * (1 - settings.MoveInertia);
                }

                // Backward Euler, which no stiffness or drag can make blow up.
                var push = joint.Pull * (goal - start) + joint.Brake * (goal - before) / Step + joint.Drag * _wind + joint.Gravity;
                speed = (speed + Step * push) / (1 + Step * (joint.Brake + joint.Drag) + Step * Step * joint.Pull);
                var at = start + Step * speed;

                var radius = joint.Radius * unit;
                at = Hold(at);
                for (var pass = 0; settings.Collides && pass < Passes && Collide(ref at, radius, floor); pass++) at = Hold(at);

                joint.Velocity = (at - start) / Step;
                (joint.Position, joint.Goal) = (at, goal);
                broken |= !float.IsFinite(at.LengthSquared() + joint.Velocity.LengthSquared());
                animated += way * length;
                simulated += at - from.Position;

                // The point on the reach of the bone and within its cone that is nearest to a point.
                Vector3 Hold(Vector3 point)
                {
                    var offset = point - _joints[index].Position;
                    var distance = offset.Length();
                    var direction = distance > 1e-6f ? offset / distance : way;
                    if (settings.MaxAngle < 180)
                    {
                        var limit = settings.MaxAngle * (MathF.PI / 180);
                        var angle = MathF.Acos(Math.Clamp(Vector3.Dot(direction, way), -1, 1));
                        if (angle > limit)
                            direction = Vector3.Transform(way, Quaternion.Slerp(Quaternion.Identity, ConstrainedPose.Between(way, direction), limit / angle));
                    }
                    return _joints[index].Position + direction * Math.Clamp(distance, length * (1 - settings.Stretch), length * (1 + settings.Stretch));
                }
            }
            from.Turn = Aim(animated, simulated, above);
        }

        foreach (ref var joint in _joints.AsSpan()) (joint.Before, joint.Now) = (joint.Now, joint.Position - joint.Target);
        _step = node;
        // A pose with infinities in it must not stay in the hair for good.
        if (broken) _moving = false;
    }

    private float Floor(float node, float unit) => _current.Ground ? node + _current.GroundHeight * unit : float.NegativeInfinity;

    /// <summary>Moves a point out of the colliders and up to the floor. False when it was clear of them.</summary>
    private bool Collide(ref Vector3 point, float radius, float floor)
    {
        var hit = false;
        foreach (ref var collider in _colliders.AsSpan())
        {
            var axis = collider.B - collider.A;
            var length = axis.LengthSquared();
            var nearest = length > 1e-12f ? collider.A + axis * Math.Clamp(Vector3.Dot(point - collider.A, axis) / length, 0, 1) : collider.A;
            var away = point - nearest;
            var (distance, reach) = (away.Length(), collider.Radius + radius);
            if (!(distance < reach)) continue;
            point = nearest + (distance > 1e-6f ? away / distance : Vector3.UnitY) * reach;
            hit = true;
        }
        if (point.Y < floor + radius)
        {
            point.Y = floor + radius;
            hit = true;
        }
        return hit;
    }

    private static Quaternion Aim(Vector3 animated, Vector3 simulated, Quaternion above) =>
        animated.LengthSquared() > 1e-12f && simulated.LengthSquared() > 1e-12f
            ? Quaternion.Normalize(ConstrainedPose.Between(Vector3.Normalize(animated), Vector3.Normalize(simulated)) * above) : above;

    /// <summary>
    /// Turns the bones to where the chains are. Between two steps the way off the animated pose is blended, so the chains
    /// stay with a character that moves every frame, and out of the colliders where those are now.
    /// </summary>
    private void Show(SpringRig rig, Quaternion space)
    {
        var alpha = _clock.Alpha;
        var weight = _current.Weight;
        var world = rig.ToWorld;
        var unit = Unit(Node.WorldMatrix);
        var floor = Floor(Node.WorldMatrix.Translation.Y, unit);
        foreach (ref var collider in _colliders.AsSpan()) (collider.A, collider.B) = (collider.ToA, collider.ToB);
        for (var index = 0; index < _joints.Length; index++)
        {
            ref var from = ref _joints[index];
            if (from.Parent < 0) from.Shown = from.To;
            if (from.Bone < 0) continue;
            var above = from.Parent < 0 ? Quaternion.Identity : _joints[from.Parent].Turn;
            var (animated, simulated) = (Vector3.Zero, Vector3.Zero);
            for (var child = from.FirstChild; child < from.FirstChild + from.Children; child++)
            {
                ref var joint = ref _joints[child];
                var way = joint.To - from.To;
                var length = way.Length();
                var at = joint.To + Vector3.Lerp(joint.Before, joint.Now, alpha);
                if (_current.Chains![joint.Chain].Collides) Collide(ref at, joint.Radius * unit, floor);
                var offset = at - from.Shown;
                var distance = offset.Length();
                var stretch = _current.Chains![joint.Chain].Stretch;
                joint.Shown = distance > 1e-6f ? from.Shown + offset * (Math.Clamp(distance, length * (1 - stretch), length * (1 + stretch)) / distance) : from.Shown;
                animated += Vector3.Transform(way, above);
                simulated += joint.Shown - from.Shown;
            }
            from.Turn = Aim(animated, simulated, above);

            ref var pose = ref _poses[from.Bone];
            var bone = rig.Parent(from.Bone);
            // The bones above are already where they show, and the others where they were animated.
            var parent = bone < 0 ? space : _poses[bone].Rotation;
            var rotation = Quaternion.Normalize(from.Turn * pose.Rotation);
            var local = Quaternion.Slerp(pose.Local, Quaternion.Normalize(Quaternion.Inverse(parent) * rotation), weight);
            Vector3? moved = null;
            var parentWorld = bone < 0 ? world : _poses[bone].World;
            if (from.Parent >= 0 && _current.Chains![from.Chain].Stretch > 0 && Matrix4x4.Invert(parentWorld, out var inverse))
                moved = Vector3.Lerp(pose.Translation, Vector3.Transform(from.Shown, inverse), weight);
            rig.Write(from.Bone, local, moved);
            pose.Rotation = Quaternion.Normalize(parent * local);
            pose.World = Matrix4x4.CreateScale(pose.Scale) * Matrix4x4.CreateFromQuaternion(local) * Matrix4x4.CreateTranslation(moved ?? pose.Translation) * parentWorld;
        }
    }

    /// <summary>Draws the bones that swing and the volumes they avoid, as they stood in the last solve.</summary>
    internal void Draw(Vector4 chains, Vector4 colliders)
    {
        foreach (var joint in _joints)
        {
            if (joint.Parent < 0) continue;
            DebugDraw.OverlayLine(End(_joints[joint.Parent]), End(joint), chains);
            if (joint.Radius > 0) DebugDraw.Sphere(End(joint), joint.Radius * Unit(Node.WorldMatrix), chains with { W = chains.W * 0.5f });
        }
        foreach (var collider in _colliders) DebugDraw.Capsule(collider.ToA, collider.ToB, collider.Radius, colliders);

        Vector3 End(Joint joint) => joint.Bone >= 0 ? _poses[joint.Bone].World.Translation
            : _poses[_joints[joint.Parent].Bone].World.Translation
                + Vector3.Transform(joint.Tip * (_rig is null ? 1 : Unit(_rig.ToWorld)), _poses[_joints[joint.Parent].Bone].Rotation);
    }
}
