using System.Numerics;

namespace Vultured;

/// <summary>
/// A rule that changes the pose after the clips, blends and layers made it: reach a point, look at one, stand on the
/// ground. Add it with <see cref="Animator.AddConstraint{T}"/>. Constraints apply in the order they were added, once a
/// frame, after physics and before the scripts' LateUpdate.
/// </summary>
public abstract class AnimatorConstraint
{
    private AnimationRig? _rig;

    private protected AnimatorConstraint(string name)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        Name = name;
    }

    public string Name { get; }

    /// <summary>How much of the change to apply, from 0, which keeps the animated pose, to 1.</summary>
    public float Weight
    {
        get;
        set => field = value is >= 0 and <= 1 ? value : throw new ArgumentOutOfRangeException(nameof(Weight));
    } = 1;

    /// <summary>Looks the bones up by name. A constraint stays with the model it was added to.</summary>
    internal void Bind(AnimationRig rig)
    {
        if (_rig is not null) throw new ArgumentException($"Constraint '{Name}' was already added to an animator. Make a new one.");
        BindBones(rig);
        _rig = rig;
    }

    private protected abstract void BindBones(AnimationRig rig);

    /// <summary>Changes the pose by <see cref="Weight"/>. Also called at weight 0, so that a constraint can forget its state.</summary>
    internal abstract void Solve(ConstrainedPose pose, float seconds);

    private protected static int Require(AnimationRig rig, string bone) => rig.Find(bone) is >= 0 and var index ? index
        : throw new ArgumentException($"The model has no bone '{bone}'.");

    /// <summary>The share of the way to a new value that smoothing over <paramref name="time"/> seconds covers in one step.</summary>
    private protected static float Approach(float seconds, float time) => time <= 0 ? 1 : 1 - MathF.Exp(-seconds / time);

    private protected static float NotNegative(float value, string name) =>
        value >= 0 && float.IsFinite(value) ? value : throw new ArgumentOutOfRangeException(name);

    private protected static Vector3 Direction(Vector3 value, string name) => value.LengthSquared() is > 1e-12f and < float.PositiveInfinity
        ? Vector3.Normalize(value) : throw new ArgumentOutOfRangeException(name, "Give a direction.");
}

/// <summary>Finds the first ground below <paramref name="origin"/> within <paramref name="distance"/> metres, leaving out what is under <paramref name="self"/>.</summary>
internal delegate bool GroundProbe(Vector3 origin, float distance, uint layers, Node self, out Vector3 point, out Vector3 normal);

/// <summary>
/// The pose of a model while its constraints change it. Positions and turns are in the model's space, that of
/// <see cref="ModelInstance.Root"/>. A change reaches the scene nodes at once, so a target below a bone moves with it for
/// the constraints that follow.
/// </summary>
internal sealed class ConstrainedPose(ModelInstance model)
{
    private readonly AnimationRig _rig = model.Rig;
    private readonly AnimationPose _pose = new(model.Rig);
    private readonly AnimationPose _nodes = new(model.Rig);
    private Node _scene = model.Root;

    public Node Root => model.Root;
    public Matrix4x4 ToWorld { get; private set; }
    public Matrix4x4 FromWorld { get; private set; }
    public Quaternion WorldRotation { get; private set; }

    /// <summary>What the feet stand on, or null where nothing can be asked, as in a unit test.</summary>
    public GroundProbe? Ground { get; private set; }

    /// <summary>Starts over from the animated pose. False when the model is squashed flat and has no space to solve in.</summary>
    public bool Begin(GroundProbe? ground)
    {
        Ground = ground;
        ToWorld = model.Root.WorldMatrix;
        if (!Matrix4x4.Invert(ToWorld, out var inverse) || !Matrix4x4.Decompose(ToWorld, out _, out var rotation, out _)) return false;
        (FromWorld, WorldRotation) = (inverse, rotation);
        _scene = Top(model.Root);
        _pose.CopyFrom(model.HasSkins ? model.Pose : model.NodePose);
        _nodes.CopyFrom(model.NodePose);
        model.ApplyNodes(_nodes);
        return true;
    }

    public void End() => model.ApplySkins(_pose);

    /// <summary>The local transforms of the bones as they stand.</summary>
    public AnimationPose Local => _pose;

    /// <summary>As <see cref="Local"/>, for the scene nodes of the bones.</summary>
    public AnimationPose Nodes => _nodes;

    /// <summary>Whether <paramref name="target"/> is there to follow: a node that left the scene no longer is.</summary>
    public bool Holds(Node? target) => target is not null && Top(target) == _scene;

    public Matrix4x4 Matrix(int bone)
    {
        var world = Matrix4x4.Identity;
        for (var node = bone; node >= 0; node = _rig.Parents[node])
            world *= Matrix4x4.CreateScale(_pose.Scale[node]) * Matrix4x4.CreateFromQuaternion(_pose.Rotation[node])
                * Matrix4x4.CreateTranslation(_pose.Translation[node]);
        return world;
    }

    public Vector3 Position(int bone) => Matrix(bone).Translation;

    public Quaternion Rotation(int bone)
    {
        var rotation = Quaternion.Identity;
        for (var node = bone; node >= 0; node = _rig.Parents[node]) rotation = _pose.Rotation[node] * rotation;
        return Quaternion.Normalize(rotation);
    }

    /// <summary>How far a bone has turned from the rest pose; none for -1, the model itself.</summary>
    public Quaternion Turn(int bone) => bone < 0 ? Quaternion.Identity
        : Quaternion.Normalize(Rotation(bone) * Quaternion.Inverse(_rig.RestRotation(bone)));

    /// <summary>Turns a bone, with everything below it, about its own origin.</summary>
    public void Rotate(int bone, Quaternion turn)
    {
        var parent = _rig.Parents[bone] is >= 0 and var above ? Rotation(above) : Quaternion.Identity;
        SetRotation(bone, Quaternion.Normalize(Quaternion.Inverse(parent) * turn * parent * _pose.Rotation[bone]));
    }

    /// <summary>Gives a bone a rotation relative to the bone above it.</summary>
    public void SetRotation(int bone, Quaternion local)
    {
        _pose.Rotation[bone] = _nodes.Rotation[bone] = local;
        _pose.Animated[bone] |= PoseParts.Rotation;
        _nodes.Animated[bone] |= PoseParts.Rotation;
        model.WriteRotation(bone, local);
    }

    /// <summary>Gives a bone a position relative to the bone above it.</summary>
    public void SetPosition(int bone, Vector3 local)
    {
        _pose.Translation[bone] = _nodes.Translation[bone] = local;
        _pose.Animated[bone] |= PoseParts.Translation;
        _nodes.Animated[bone] |= PoseParts.Translation;
        model.WritePosition(bone, local);
    }

    /// <summary>Moves a bone with everything below it.</summary>
    public void Shift(int bone, Vector3 offset)
    {
        if (_rig.Parents[bone] is >= 0 and var above)
        {
            if (!Matrix4x4.Invert(Matrix(above), out var inverse)) return;
            offset = Vector3.TransformNormal(offset, inverse);
        }
        SetPosition(bone, _pose.Translation[bone] + offset);
    }

    /// <summary>
    /// Bends the limb <paramref name="upper"/>, <paramref name="middle"/>, <paramref name="end"/> so that its end is at
    /// <paramref name="goal"/>, or as near as its length allows. The middle joint keeps the side it bends to, or turns to
    /// <paramref name="pole"/> by <paramref name="poleWeight"/>. A straight limb bends towards <paramref name="bend"/>,
    /// given for the rest pose.
    /// </summary>
    public void Reach(int upper, int middle, int end, Vector3 goal, Vector3 bend, Vector3? pole = null, float poleWeight = 1)
    {
        if (_rig.Flat)
        {
            ReachFlat(upper, middle, end, goal, bend, pole);
            return;
        }
        var (a, b, c) = (Position(upper), Position(middle), Position(end));
        var (first, second) = (Vector3.Distance(a, b), Vector3.Distance(b, c));
        var length = first + second;
        if (first < 1e-6f || second < 1e-6f || !float.IsFinite(goal.LengthSquared())) return;

        var axis = Vector3.Normalize(Vector3.DistanceSquared(a, c) > 1e-10f * length * length ? c - a : b - a);
        var side = Reject(b - a, axis);
        // Under about a degree the side is noise, and a knee must not flip on it.
        if (side.Length() < 0.02f * first) side = Reject(Vector3.Transform(bend, Turn(upper)), axis);
        side = side.LengthSquared() > 1e-10f ? Vector3.Normalize(side) : Across(axis);

        var reach = Vector3.Distance(a, goal);
        var towards = reach > 1e-6f * length ? (goal - a) / reach : axis;
        // Just short of straight, so the limb always has a side to bend to.
        reach = Math.Clamp(reach, MathF.Max(MathF.Abs(first - second), 1e-4f * length), 0.9999f * length);
        var turned = Vector3.Normalize(Reject(Vector3.Transform(side, Between(axis, towards)), towards));
        if (pole is { } point && Reject(point - a, towards) is var wanted && wanted.LengthSquared() > 1e-10f * length * length)
        {
            wanted = Vector3.Normalize(wanted);
            var angle = MathF.Atan2(Vector3.Dot(Vector3.Cross(turned, wanted), towards), Vector3.Dot(turned, wanted));
            turned = Vector3.Transform(turned, Quaternion.CreateFromAxisAngle(towards, angle * poleWeight));
        }

        var cosine = Math.Clamp((first * first + reach * reach - second * second) / (2 * first * reach), -1, 1);
        var joint = a + first * (cosine * towards + MathF.Sqrt(1 - cosine * cosine) * turned);
        var hinge = Vector3.Cross(towards, turned);
        Rotate(upper, Frame(b - a, Vector3.Cross(axis, side), joint - a, hinge));
        Rotate(middle, Frame(Position(end) - Position(middle), hinge, a + reach * towards - joint, hinge));
    }

    /// <summary>As <see cref="Reach"/> in the plane of a sprite rig, where a limb has two ways to bend: about Z alone, so no part turns its back.</summary>
    private void ReachFlat(int upper, int middle, int end, Vector3 goal, Vector3 bend, Vector3? pole)
    {
        var (a, b, c) = (Flat(Position(upper)), Flat(Position(middle)), Flat(Position(end)));
        var (first, second) = (Vector2.Distance(a, b), Vector2.Distance(b, c));
        var length = first + second;
        if (first < 1e-6f || second < 1e-6f || !float.IsFinite(goal.LengthSquared())) return;
        var target = Flat(goal);
        var reach = Vector2.Distance(a, target);
        var towards = reach > 1e-6f * length ? (target - a) / reach : Vector2.Normalize(Vector2.DistanceSquared(a, c) > 1e-10f * length * length ? c - a : b - a);
        // Which side of the line to the goal the joint is on: the pole's, the animation's, or the one it is told to bend to.
        var side = pole is { } point ? Cross(towards, Flat(point) - a) : 0;
        if (MathF.Abs(side) < 1e-5f * length)
        {
            var axis = Vector2.DistanceSquared(a, c) > 1e-10f * length * length ? Vector2.Normalize(c - a) : towards;
            side = Cross(axis, b - a);
            if (MathF.Abs(side) < 0.02f * first) side = Cross(axis, Flat(Vector3.Transform(bend, Turn(upper))));
        }
        reach = Math.Clamp(reach, MathF.Max(MathF.Abs(first - second), 1e-4f * length), 0.9999f * length);
        var cosine = Math.Clamp((first * first + reach * reach - second * second) / (2 * first * reach), -1, 1);
        var across = new Vector2(-towards.Y, towards.X) * (side < 0 ? -1 : 1);
        var joint = a + first * (cosine * towards + MathF.Sqrt(1 - cosine * cosine) * across);
        Aim(upper, b - a, joint - a);
        Aim(middle, Flat(Position(end) - Position(middle)), a + reach * towards - joint);

        void Aim(int bone, Vector2 from, Vector2 to) =>
            Rotate(bone, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.Atan2(Cross(from, to), Vector2.Dot(from, to))));

        static Vector2 Flat(Vector3 value) => new(value.X, value.Y);
        static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
    }

    /// <summary>The turn that takes the direction <paramref name="from"/> to <paramref name="to"/> and, as far as that leaves free, <paramref name="up"/> to <paramref name="newUp"/>.</summary>
    public static Quaternion Frame(Vector3 from, Vector3 up, Vector3 to, Vector3 newUp) =>
        Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(Matrix4x4.Transpose(Axes(from, up)) * Axes(to, newUp)));

    /// <summary>The shortest turn between two unit directions.</summary>
    public static Quaternion Between(Vector3 from, Vector3 to)
    {
        var cosine = Vector3.Dot(from, to);
        return cosine < -0.99999f ? Quaternion.CreateFromAxisAngle(Across(from), MathF.PI)
            : Quaternion.Normalize(new Quaternion(Vector3.Cross(from, to), 1 + cosine));
    }

    public static Vector3 Reject(Vector3 vector, Vector3 axis) => vector - Vector3.Dot(vector, axis) * axis;

    private static Matrix4x4 Axes(Vector3 direction, Vector3 up)
    {
        var x = Vector3.Normalize(direction);
        var y = Reject(up, x);
        y = y.LengthSquared() > 1e-10f ? Vector3.Normalize(y) : Across(x);
        var z = Vector3.Cross(x, y);
        return new(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
    }

    internal static Vector3 Across(Vector3 unit) =>
        Vector3.Normalize(Vector3.Cross(unit, MathF.Abs(unit.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));

    /// <summary>Whether <paramref name="node"/> is <paramref name="top"/> or below it.</summary>
    public static bool IsWithin(Node? node, Node top)
    {
        for (; node is not null; node = node.Parent)
            if (node == top) return true;
        return false;
    }

    private static Node Top(Node node)
    {
        while (node.Parent is { } parent) node = parent;
        return node;
    }
}
