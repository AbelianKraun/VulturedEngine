using System.Numerics;

namespace Vultured;

/// <summary>
/// Turns a bone, such as the head, to face <see cref="Target"/>, and shares the turn with the bones above it. The limits
/// are measured from straight ahead of the body, which is where the parent of the highest bone that turns is facing. Past
/// a limit the bone stops there. When the target goes away the pose eases back to the animation.
/// </summary>
/// <param name="name">Name to find the constraint by.</param>
/// <param name="bone">The bone that faces the target.</param>
/// <param name="bones">How many bones turn: 1 is <paramref name="bone"/> alone, 3 could be the head, neck and chest.</param>
public sealed class LookAtConstraint(string name, string bone, int bones = 1) : AnimatorConstraint(name)
{
    private int[] _chain = [];
    private int _body;
    private bool _flat;
    // The smoothed gaze: left and up of straight ahead in radians, and how much of it shows.
    private Vector2 _gaze;
    private float _presence;
    private bool _started;

    /// <summary>The bone that faces the target.</summary>
    public string Bone { get; } = bone;

    /// <summary>How many bones share the turn, counting <see cref="Bone"/> and going up.</summary>
    public int Bones { get; } = bones >= 1 ? bones : throw new ArgumentOutOfRangeException(nameof(bones));

    /// <summary>The node to look at.</summary>
    public Node? Target { get; set; }

    /// <summary>
    /// Where the bone faces with the model at rest, in the model's space. glTF models face +Z. A sprite rig turns in its plane,
    /// within <see cref="MaxPitch"/>, and faces +X unless this has an X or a Y.
    /// </summary>
    public Vector3 Forward { get; set => field = Direction(value, nameof(Forward)); } = Vector3.UnitZ;

    /// <summary>The furthest turn to either side, in degrees.</summary>
    public float MaxYaw
    {
        get;
        set => field = value is >= 0 and <= 180 ? value : throw new ArgumentOutOfRangeException(nameof(MaxYaw));
    } = 80;

    /// <summary>The furthest turn up or down, in degrees.</summary>
    public float MaxPitch
    {
        get;
        set => field = value is >= 0 and <= 89 ? value : throw new ArgumentOutOfRangeException(nameof(MaxPitch));
    } = 50;

    /// <summary>Seconds the gaze takes to cover about two thirds of the way to a new place. 0 turns at once.</summary>
    public float Smoothing { get; set => field = NotNegative(value, nameof(Smoothing)); } = 0.15f;

    private protected override void BindBones(AnimationRig rig)
    {
        var chain = new int[Bones];
        var node = Require(rig, Bone);
        for (var index = Bones - 1; index >= 0; index--, node = rig.Parents[node])
        {
            if (node < 0) throw new ArgumentException($"Bone '{Bone}' has fewer than {Bones - 1} bones above it.");
            chain[index] = node;
            if (index == 0) _body = rig.Parents[node];
        }
        _chain = chain;
        _flat = rig.Flat;
    }

    internal override void Solve(ConstrainedPose pose, float seconds)
    {
        if (Weight == 0)
        {
            _started = false;
            return;
        }
        var end = _chain[^1];
        var body = pose.Turn(_body);
        var forward = !_flat ? Forward : Forward with { Z = 0 } is var inPlane && inPlane.LengthSquared() > 1e-6f ? Vector3.Normalize(inPlane) : Vector3.UnitX;
        var ahead = Vector3.Transform(forward, body);
        var up = _flat ? new(-ahead.Y, ahead.X, 0) : ConstrainedPose.Reject(Vector3.Transform(Vector3.UnitY, body), ahead);
        up = Vector3.Normalize(up.LengthSquared() > 1e-6f ? up : ConstrainedPose.Reject(Vector3.Transform(Vector3.UnitZ, body), ahead));
        var left = Vector3.Cross(up, ahead);
        var limit = new Vector2(MaxYaw, MaxPitch) * (MathF.PI / 180);

        var holds = pose.Holds(Target);
        var target = holds ? Vector3.Transform(Target!.WorldMatrix.Translation, pose.FromWorld) : default;
        var step = _started ? Approach(seconds, Smoothing) : 1;
        if (holds && Gaze(pose.Position(end)) is { } seen) _gaze = _presence < 1e-3f ? seen : Turn(_gaze + Turn(seen - _gaze) * step);
        _presence = float.Lerp(_presence, holds ? 1 : 0, step);
        _started = true;
        if (_presence < 1e-3f) return;

        // The end bone moves while the ones above it turn, so each aims again from where that left it.
        var behind = holds && Gaze(pose.Position(end)) is { } start ? Turn(_gaze - start) : default;
        var facing = Vector3.Transform(forward, pose.Turn(end));
        for (var index = 0; index < _chain.Length; index++)
        {
            var gaze = holds && Gaze(pose.Position(end)) is { } now ? Vector2.Clamp(Turn(now + behind), -limit, limit) : _gaze;
            var (sine, cosine) = MathF.SinCos(gaze.X);
            var (rise, level) = MathF.SinCos(gaze.Y);
            var wanted = level * (cosine * ahead + sine * left) + rise * up;
            var part = Quaternion.Slerp(Quaternion.Identity, Aim(facing, wanted), Weight * _presence);
            var turn = Aim(Vector3.Transform(forward, pose.Turn(end)), Vector3.Transform(facing, part));
            pose.Rotate(_chain[index], Quaternion.Slerp(Quaternion.Identity, turn, 1f / (_chain.Length - index)));
        }

        Quaternion Aim(Vector3 from, Vector3 to) => _flat ? ConstrainedPose.Between(from, to) : ConstrainedPose.Frame(from, up, to, up);

        // A neck without a limit may turn through straight behind, the short way round.
        Vector2 Turn(Vector2 gaze) => MaxYaw < 180 ? gaze : gaze with { X = MathF.IEEERemainder(gaze.X, MathF.Tau) };

        // Left and up of straight ahead, held to the limits; null when the target is at the eye.
        Vector2? Gaze(Vector3 eye)
        {
            var direction = target - eye;
            if (!(direction.LengthSquared() > 1e-10f)) return null;
            if (_flat) return new(0, Math.Clamp(MathF.Atan2(Vector3.Dot(direction, up), Vector3.Dot(direction, ahead)), -limit.Y, limit.Y));
            direction = Vector3.Normalize(direction);
            return Vector2.Clamp(new(MathF.Atan2(Vector3.Dot(direction, left), Vector3.Dot(direction, ahead)),
                MathF.Asin(Math.Clamp(Vector3.Dot(direction, up), -1, 1))), -limit, limit);
        }
    }
}
