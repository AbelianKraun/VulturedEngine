using System.Numerics;

namespace Vultured;

/// <summary>
/// Bends a chain of bones, such as a tail, a tentacle or a rope of links, so that its last bone reaches <see cref="Target"/>.
/// Every bone of the chain turns, starting from the animated pose. A target out of reach straightens the chain towards it.
/// </summary>
/// <remarks>The solver moves the joints forwards and backwards along the chain (FABRIK), then turns the bones to them.</remarks>
/// <param name="name">Name to find the constraint by.</param>
/// <param name="bone">The bone that reaches the target: the tip of the chain.</param>
/// <param name="bones">How many bones above <paramref name="bone"/> turn.</param>
public sealed class ChainIk(string name, string bone, int bones = 3) : AnimatorConstraint(name)
{
    private const int MaxPasses = 24;

    private int[] _chain = [];
    private Vector3[] _joints = [];
    private float[] _lengths = [];
    private bool _flat;

    /// <summary>The bone that reaches the target.</summary>
    public string Bone { get; } = bone;

    /// <summary>How many bones above <see cref="Bone"/> turn.</summary>
    public int Bones { get; } = bones is >= 1 and <= 64 ? bones : throw new ArgumentOutOfRangeException(nameof(bones));

    /// <summary>The node whose origin the bone goes to.</summary>
    public Node? Target { get; set; }

    /// <summary>The side a straight chain bends to when the target comes near, in the model's space with the model at rest.</summary>
    public Vector3 Bend { get; set => field = Direction(value, nameof(Bend)); } = Vector3.UnitZ;

    private protected override void BindBones(AnimationRig rig)
    {
        var chain = new int[Bones + 1];
        var node = Require(rig, Bone);
        for (var index = Bones; index >= 0; index--, node = rig.Parents[node])
        {
            if (node < 0) throw new ArgumentException($"Bone '{Bone}' has fewer than {Bones} bones above it.");
            chain[index] = node;
        }
        (_chain, _joints, _lengths, _flat) = (chain, new Vector3[chain.Length], new float[Bones], rig.Flat);
    }

    internal override void Solve(ConstrainedPose pose, float seconds)
    {
        if (Weight == 0 || !pose.Holds(Target)) return;
        for (var index = 0; index < _chain.Length; index++) _joints[index] = pose.Position(_chain[index]);
        var goal = Vector3.Lerp(_joints[^1], Vector3.Transform(Target!.WorldMatrix.Translation, pose.FromWorld), Weight);
        if (_flat) goal.Z = _joints[^1].Z;
        var length = 0f;
        for (var index = 0; index < _lengths.Length; index++) length += _lengths[index] = Vector3.Distance(_joints[index], _joints[index + 1]);
        if (!(length > 1e-6f) || !float.IsFinite(goal.LengthSquared())) return;

        var root = _joints[0];
        var away = goal - root;
        if (away.Length() >= length)
        {
            var direction = Vector3.Normalize(away);
            for (var index = 0; index < _lengths.Length; index++) _joints[index + 1] = _joints[index] + direction * _lengths[index];
        }
        else
        {
            Loosen(pose, goal, length);
            for (var pass = 0; pass < MaxPasses && Vector3.DistanceSquared(_joints[^1], goal) > 1e-8f * length * length; pass++)
            {
                _joints[^1] = goal;
                for (var index = _lengths.Length - 1; index >= 0; index--) _joints[index] = Along(_joints[index + 1], _joints[index], _lengths[index]);
                _joints[0] = root;
                for (var index = 0; index < _lengths.Length; index++) _joints[index + 1] = Along(_joints[index], _joints[index + 1], _lengths[index]);
            }
        }

        for (var index = 0; index < _lengths.Length; index++)
        {
            var now = pose.Position(_chain[index + 1]) - pose.Position(_chain[index]);
            var wanted = _joints[index + 1] - _joints[index];
            if (now.LengthSquared() < 1e-12f || wanted.LengthSquared() < 1e-12f) continue;
            pose.Rotate(_chain[index], ConstrainedPose.Between(Vector3.Normalize(now), Vector3.Normalize(wanted)));
        }

        static Vector3 Along(Vector3 from, Vector3 to, float distance) =>
            from + (Vector3.DistanceSquared(from, to) > 1e-16f ? Vector3.Normalize(to - from) : Vector3.UnitX) * distance;
    }

    /// <summary>A straight chain on the line to its goal has no side to bend to, so it takes a slight one.</summary>
    private void Loosen(ConstrainedPose pose, Vector3 goal, float length)
    {
        var axis = _joints[^1] - _joints[0];
        axis = axis.LengthSquared() > 1e-12f ? Vector3.Normalize(axis) : Vector3.Normalize(_joints[1] - _joints[0]);
        foreach (var joint in _joints)
            if (ConstrainedPose.Reject(joint - _joints[0], axis).Length() > 1e-3f * length) return;
        if (ConstrainedPose.Reject(goal - _joints[0], axis).Length() > 1e-3f * length) return;
        var side = Vector3.Transform(Bend, pose.Turn(_chain[0]));
        if (_flat) side.Z = 0;
        side = ConstrainedPose.Reject(side, axis);
        side = side.LengthSquared() > 1e-10f ? Vector3.Normalize(side) : _flat ? new(-axis.Y, axis.X, 0) : ConstrainedPose.Across(axis);
        for (var index = 1; index < _joints.Length - 1; index++)
            _joints[index] += side * (0.05f * length * MathF.Sin(MathF.PI * index / (_joints.Length - 1)));
    }
}
