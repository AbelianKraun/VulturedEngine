using System.Numerics;

namespace Vultured.Splines;

/// <summary>What a <see cref="SplineFollower"/> does at the end of the curve.</summary>
public enum FollowMode
{
    /// <summary>Stops at the end and reports <see cref="SplineFollower.Finished"/>.</summary>
    Once,

    /// <summary>Starts again from the other end. On a closed spline this is a seamless lap.</summary>
    Loop,

    /// <summary>Turns around at each end.</summary>
    PingPong,
}

/// <summary>
/// Moves along a spline at a constant speed in meters per second. Read <see cref="Frame"/> or <see cref="Pose"/>, or
/// give it a <see cref="Target"/> node or call <see cref="ApplyTo(Camera)"/> and it writes the result each
/// <see cref="Update(float)"/>. The target's parent is assumed to be the world, or at least not to move it.
/// </summary>
public sealed class SplineFollower(Spline spline)
{
    public Spline Spline { get; set; } = spline;

    /// <summary>Node moved by <see cref="Update(float)"/>; leave null to read <see cref="Pose"/> yourself.</summary>
    public Node? Target { get; set; }

    /// <summary>Meters per second along the curve. Negative runs backwards.</summary>
    public float Speed { get; set; } = 1f;

    public FollowMode Mode { get; set; } = FollowMode.Loop;

    /// <summary>Turn the target to face along the curve (not the direction of travel when going backwards), with the frame's up as its up.</summary>
    public bool OrientToTangent { get; set; } = true;

    /// <summary>Offset in the frame: X to the right, Y up, Z ahead of the point on the curve. Multiplied by the point's scale when <see cref="UseScale"/>.</summary>
    public Vector3 Offset { get; set; }

    public bool UseScale { get; set; }

    /// <summary>Meters travelled from the start of the curve.</summary>
    public float Distance { get; set; }

    /// <summary>True once a <see cref="FollowMode.Once"/> follower reached the end it was heading to.</summary>
    public bool Finished { get; private set; }

    /// <summary>1 when moving along the curve, -1 when a ping-pong follower is coming back.</summary>
    public int Direction { get; private set; } = 1;

    /// <summary>Distance as a fraction of the curve's length.</summary>
    public float NormalizedDistance
    {
        get => Spline.Length > 0 ? Distance / Spline.Length : 0;
        set => Distance = value * Spline.Length;
    }

    public void Restart()
    {
        Distance = Speed < 0 ? Spline.Length : 0;
        Direction = 1;
        Finished = false;
    }

    /// <summary>Goes back to where a recording has it.</summary>
    internal void Return(float distance, int direction, bool finished) => (Distance, Direction, Finished) = (distance, direction, finished);

    /// <summary>The curve's frame at the current distance.</summary>
    public SplineFrame Frame => Spline.GetFrameAtDistance(Distance);

    /// <summary>World position (with <see cref="Offset"/> applied) and orientation at the current distance.</summary>
    public (Vector3 Position, Quaternion Rotation) Pose
    {
        get
        {
            var frame = Frame;
            var offset = UseScale ? Offset * frame.Scale : Offset;
            return (frame.ToWorld(offset), frame.Rotation);
        }
    }

    public void Update(Time time) => Update(time.Delta);

    public void Update(float deltaSeconds)
    {
        Advance(deltaSeconds);
        if (Target is null) return;
        var (position, rotation) = Pose;
        Target.Transform.Position = position;
        if (OrientToTangent) Target.Transform.Rotation = rotation;
    }

    /// <summary>Moves the distance without touching any node.</summary>
    public void Advance(float deltaSeconds)
    {
        var length = Spline.Length;
        if (length <= 0 || Finished) return;
        var travel = Speed * deltaSeconds * Direction;
        var next = Distance + travel;
        switch (Mode)
        {
            case FollowMode.Loop:
                next = next - MathF.Floor(next / length) * length;
                break;
            case FollowMode.Once:
                if ((travel > 0 && next >= length) || (travel < 0 && next <= 0))
                {
                    next = Math.Clamp(next, 0, length);
                    Finished = true;
                }
                break;
            case FollowMode.PingPong:
                // Fold the distance into the 0..length range, flipping direction at every end it crosses.
                var folds = 0;
                while (next > length || next < 0)
                {
                    next = next > length ? 2 * length - next : -next;
                    folds++;
                    if (folds > 1000) { next = Math.Clamp(next, 0, length); break; }
                }
                if ((folds & 1) == 1) Direction = -Direction;
                break;
        }
        Distance = next;
    }

    /// <summary>Puts a camera at the pose, looking along the curve. <see cref="Camera"/> has no roll, so the frame's up is ignored.</summary>
    public void ApplyTo(Camera camera)
    {
        var frame = Frame;
        var offset = UseScale ? Offset * frame.Scale : Offset;
        camera.Position = frame.ToWorld(offset);
        var forward = frame.Tangent * (Speed < 0 ? -1 : 1) * Direction;
        camera.Pitch = MathF.Asin(Math.Clamp(forward.Y, -1, 1));
        camera.Yaw = MathF.Atan2(forward.X, -forward.Z);
    }
}
