using System.Numerics;

namespace Vultured;

/// <summary>What an <see cref="Animator"/> does with the motion of the root bone.</summary>
public enum RootMotionMode
{
    /// <summary>The root bone moves inside the pose, as the clip was made.</summary>
    Off,
    /// <summary>The root bone stays in place and a script reads <see cref="Animator.RootMotion"/>.</summary>
    Script,
    /// <summary>The root bone stays in place and its motion moves the Animator's node.</summary>
    Node,
    /// <summary>
    /// The root bone stays in place and its motion walks the character controller on the Animator's node or its nearest
    /// ancestor that has one. The controller keeps gravity, steps and collisions. Turn its Keyboard setting off.
    /// </summary>
    Character,
}

/// <summary>A movement in the space of the node it moves: turn by <see cref="Rotation"/>, then shift by <see cref="Translation"/>.</summary>
public readonly record struct RootMotionDelta(Vector3 Translation, Quaternion Rotation)
{
    public static RootMotionDelta None { get; } = new(Vector3.Zero, Quaternion.Identity);

    /// <summary>This movement made from where <paramref name="previous"/> ended.</summary>
    public RootMotionDelta After(RootMotionDelta previous) => new(
        Vector3.Transform(Translation, previous.Rotation) + previous.Translation, Quaternion.Normalize(previous.Rotation * Rotation));

    internal RootMotionDelta Inverse()
    {
        var back = Quaternion.Inverse(Rotation);
        return new(-Vector3.Transform(Translation, back), back);
    }

    internal static RootMotionDelta Lerp(RootMotionDelta a, RootMotionDelta b, float amount) => new(
        Vector3.Lerp(a.Translation, b.Translation, amount), Quaternion.Normalize(Quaternion.Slerp(a.Rotation, b.Rotation, amount)));
}

/// <summary>
/// Splits the motion of the root bone from the pose: the path over the ground and the turn about the model's Y axis are
/// root motion, and the rest (bob, lean) stays in the bone. The bone's ancestors count as still.
/// </summary>
internal sealed class RootTrack
{
    private readonly Dictionary<AnimationClip, (VectorChannel? Translation, RotationChannel? Rotation)> _channels = new(ReferenceEqualityComparer.Instance);
    private readonly Matrix4x4 _toModel;
    private readonly Matrix4x4 _fromModel;
    private readonly Quaternion _parentRotation;
    private readonly Vector3 _restPosition;
    private readonly Quaternion _restRotation;
    private readonly bool _vertical;

    public RootTrack(AnimationRig rig, int bone, bool vertical)
    {
        Bone = bone;
        _vertical = vertical;
        _restPosition = rig.Translation[bone];
        _restRotation = rig.Rotation[bone];
        _toModel = rig.ParentRest(bone);
        if (!Matrix4x4.Invert(_toModel, out _fromModel) || !Matrix4x4.Decompose(_toModel, out _, out _parentRotation, out _))
            throw new ArgumentException($"Root bone '{rig.Names[bone]}' has a parent with a zero or skewed scale.");
    }

    public int Bone { get; }
    public bool Vertical => _vertical;

    public bool Animates(AnimationClip clip) => Channels(clip) is not (null, null);

    private (VectorChannel? Translation, RotationChannel? Rotation) Channels(AnimationClip clip)
    {
        if (_channels.TryGetValue(clip, out var known)) return known;
        var (translation, rotation) = ((VectorChannel?)null, (RotationChannel?)null);
        foreach (var channel in clip.Channels)
        {
            if (channel.TargetNode != Bone || channel.Times.Length == 0) continue;
            if (channel is VectorChannel { Path: AnimationPath.Translation } moves) translation ??= moves;
            rotation ??= channel as RotationChannel;
        }
        return _channels[clip] = (translation, rotation);
    }

    /// <summary>The motion from <paramref name="from"/> to <paramref name="to"/> seconds, past <paramref name="loops"/> ends of the clip.</summary>
    public RootMotionDelta Between(AnimationClip clip, float from, float to, int loops, bool forward)
    {
        if (!Animates(clip)) return RootMotionDelta.None;
        var start = Travelled(clip, from).Inverse();
        var end = Travelled(clip, to);
        if (loops == 0) return end.After(start);
        var pass = Travelled(clip, clip.Duration);
        if (!forward) pass = pass.Inverse();
        var moved = forward ? pass.After(start) : start;
        for (var loop = 1; loop < loops; loop++) moved = pass.After(moved);
        return forward ? end.After(moved) : end.After(pass.After(moved));
    }

    /// <summary>The bone's local position and rotation with the motion since the start of the clip taken out.</summary>
    public (Vector3 Position, Quaternion Rotation) InPlace(AnimationClip clip, float time)
    {
        var (position, rotation) = Model(clip, time);
        var (startPosition, startRotation) = Model(clip, 0);
        var back = Quaternion.Inverse(Turn(rotation, startRotation));
        position = Vector3.Transform(position - Ground(position), back) + Ground(startPosition);
        return (Vector3.Transform(position, _fromModel), Quaternion.Normalize(Quaternion.Inverse(_parentRotation) * back * rotation));
    }

    /// <summary>How far the clip has carried the model since its first frame.</summary>
    private RootMotionDelta Travelled(AnimationClip clip, float time)
    {
        var (position, rotation) = Model(clip, time);
        var (startPosition, startRotation) = Model(clip, 0);
        var turn = Turn(rotation, startRotation);
        return new(Ground(position) - Vector3.Transform(Ground(startPosition), turn), turn);
    }

    private (Vector3 Position, Quaternion Rotation) Model(AnimationClip clip, float time)
    {
        var (translation, rotation) = Channels(clip);
        return (Vector3.Transform(translation?.Sample(time) ?? _restPosition, _toModel),
            Quaternion.Normalize(_parentRotation * (rotation?.Sample(time) ?? _restRotation)));
    }

    private Vector3 Ground(Vector3 position) => _vertical ? position : position with { Y = 0 };

    private static Quaternion Turn(Quaternion rotation, Quaternion start)
    {
        var change = rotation * Quaternion.Inverse(start);
        var twist = new Quaternion(0, change.Y, 0, change.W);
        return twist.LengthSquared() < 1e-12f ? Quaternion.Identity : Quaternion.Normalize(twist);
    }
}
