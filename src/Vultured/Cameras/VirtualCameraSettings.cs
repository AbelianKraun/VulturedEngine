using System.Numerics;

namespace Vultured;

/// <summary>Where a Virtual camera stands.</summary>
public enum VirtualCameraBody
{
    /// <summary>At its node.</summary>
    Fixed,
    /// <summary>At <see cref="VirtualCameraSettings.FollowOffset"/> from the target.</summary>
    Follow,
    /// <summary>
    /// On an orbit around the target: <see cref="VirtualCameraSettings.Distance"/> behind a pivot at
    /// <see cref="VirtualCameraSettings.FollowOffset"/>, turned by yaw and pitch and kept out of walls.
    /// </summary>
    ThirdPerson,
    /// <summary>In the target's head, at <see cref="VirtualCameraSettings.FollowOffset"/>, turned by yaw and pitch.</summary>
    FirstPerson,
    /// <summary>On a Spline path, or on the line between two points.</summary>
    Dolly,
}

/// <summary>What a Virtual camera's offset, yaw and shoulder are measured from.</summary>
public enum VirtualCameraSpace
{
    /// <summary>The world's axes, whichever way the target turns.</summary>
    World,
    /// <summary>The way the target faces on the ground (its local -Z), so the camera swings round behind it.</summary>
    TargetHeading,
}

/// <summary>
/// The Virtual camera component: a description of a shot. The scene's <see cref="CameraDirector"/> shows the enabled one
/// with the highest priority through the main camera and blends when that changes. Hide the node or clear
/// <see cref="Enabled"/> to take it out. Scripts reach it with <c>App.GetVirtualCamera(node)</c>.
/// </summary>
public sealed record VirtualCameraSettings
{
    /// <summary>The largest pitch either way of an orbit or first-person camera, in radians.</summary>
    internal const float MaxPitch = 89f * MathF.PI / 180f;

    public bool Enabled { get; init; } = true;

    /// <summary>The highest one is live. Between equals the live camera stays, else the first in tree order wins.</summary>
    public int Priority { get; init; } = 10;

    public ProjectionMode Projection { get; init; }
    /// <summary>Vertical field of view in radians.</summary>
    public float FieldOfView { get; init; } = MathF.PI / 3;
    public float OrthographicSize { get; init; } = 5;
    public float Near { get; init; } = 0.1f;
    public float Far { get; init; } = 500;

    public VirtualCameraBody Body { get; init; }

    /// <summary>The ID of the node to follow.</summary>
    public string? FollowNode { get; init; }

    /// <summary>
    /// Metres from the target's origin in <see cref="Space"/>: the camera of a Follow body, the pivot of a third-person one
    /// and the eyes of a first-person one.
    /// </summary>
    public Vector3 FollowOffset { get; init; } = new(0, 1.6f, 0);
    public VirtualCameraSpace Space { get; init; }

    /// <summary>
    /// Seconds to make up 99% of the distance when the target moves, sideways, upwards and forwards in <see cref="Space"/>.
    /// Zero follows at once. A dolly uses Z along its path, and a first-person camera none.
    /// </summary>
    public Vector3 Damping { get; init; } = new(0.4f, 0.4f, 0.4f);

    /// <summary>Seconds to make up 99% of the target's turn in <see cref="VirtualCameraSpace.TargetHeading"/>.</summary>
    public float HeadingDamping { get; init; } = 0.8f;

    /// <summary>Radians to the right of the world's -Z, or of the target's heading.</summary>
    public float Yaw { get; init; }
    /// <summary>Radians upwards. Below zero the third-person camera looks down on the target.</summary>
    public float Pitch { get; init; } = -0.25f;
    /// <summary>Metres from the pivot to the third-person camera.</summary>
    public float Distance { get; init; } = 4;
    /// <summary>Metres the third-person camera stands to the right of the pivot.</summary>
    public float Shoulder { get; init; } = 0.45f;
    /// <summary>The radius in metres of the sphere that has to fit between the pivot and the third-person camera. Zero goes through walls.</summary>
    public float CollisionRadius { get; init; } = 0.2f;
    /// <summary>The body layers that stop the third-person camera.</summary>
    public uint CollisionLayers { get; init; } = uint.MaxValue;
    /// <summary>Seconds to make up 99% of the distance once nothing is in the way any more.</summary>
    public float CollisionReturn { get; init; } = 0.5f;

    /// <summary>The ID of the node with the Spline path to ride. Without one the dolly runs from <see cref="DollyStart"/> to <see cref="DollyEnd"/>.</summary>
    public string? PathNode { get; init; }
    /// <summary>One end of a dolly without a path, in the space of the node's parent.</summary>
    public Vector3 DollyStart { get; init; }
    public Vector3 DollyEnd { get; init; } = new(5, 0, 0);
    /// <summary>How far along the camera is: 0 at the start and 1 at the end.</summary>
    public float DollyPosition { get; init; }
    /// <summary>Metres per second the dolly moves by itself while the camera is shown, round and round on a closed path.</summary>
    public float DollySpeed { get; init; }
    /// <summary>Rides to the point nearest the followed node instead of to <see cref="DollyPosition"/>.</summary>
    public bool DollyToTarget { get; init; }

    /// <summary>The ID of the node to keep in the picture. Without one the node, or the yaw and pitch, aim the camera.</summary>
    public string? LookAtNode { get; init; }
    /// <summary>Metres from that node's origin along the world's axes.</summary>
    public Vector3 LookAtOffset { get; init; }
    /// <summary>Where on the screen the target belongs: 0,0 is the top-left corner and 1,1 the bottom-right.</summary>
    public Vector2 ScreenPosition { get; init; } = new(0.5f);
    /// <summary>The share of the screen around <see cref="ScreenPosition"/> in which the target moves without turning the camera.</summary>
    public Vector2 DeadZone { get; init; }
    /// <summary>The share of the screen the target never leaves. Between the two zones the camera turns after it with <see cref="AimDamping"/>.</summary>
    public Vector2 SoftZone { get; init; } = new(0.8f);
    /// <summary>Seconds to make up 99% of the turn.</summary>
    public float AimDamping { get; init; } = 0.5f;

    /// <summary>How much of a camera shake reaches this camera. Zero holds it still.</summary>
    public float ShakeGain { get; init; } = 1;

    /// <exception cref="ArgumentException">A value is out of range; the message says which.</exception>
    public void Validate()
    {
        if (!Enum.IsDefined(Projection) || !Enum.IsDefined(Body) || !Enum.IsDefined(Space)) throw new ArgumentException("Choose a projection, a body and a space.");
        if (!(FieldOfView > 0 && FieldOfView < MathF.PI) || !(OrthographicSize > 0 && float.IsFinite(OrthographicSize))
            || !(Near > 0 && Far > Near && float.IsFinite(Far)))
            throw new ArgumentException("Choose a valid field of view, orthographic size and clipping range.");
        if (!Finite(FollowOffset) || !Finite(DollyStart) || !Finite(DollyEnd) || !Finite(LookAtOffset) || !float.IsFinite(Yaw) || !float.IsFinite(Shoulder)
            || !float.IsFinite(DollySpeed))
            throw new ArgumentException("Offsets, dolly points, yaw, shoulder and dolly speed must be finite numbers.");
        if (!(MathF.Abs(Pitch) <= MaxPitch + 1e-4f)) throw new ArgumentException("Pitch must be within 89 degrees.");
        if (!NotNegative(Damping.X) || !NotNegative(Damping.Y) || !NotNegative(Damping.Z) || !NotNegative(HeadingDamping) || !NotNegative(AimDamping)
            || !NotNegative(CollisionReturn))
            throw new ArgumentException("Damping times must be zero or positive.");
        if (!NotNegative(Distance) || !NotNegative(CollisionRadius)) throw new ArgumentException("Distance and collision radius must be zero or positive.");
        if (!(DollyPosition is >= 0 and <= 1)) throw new ArgumentException("Dolly position must be within 0–1.");
        if (!Share(ScreenPosition) || !Share(DeadZone) || !Share(SoftZone)) throw new ArgumentException("Screen position and zones must be within 0–1.");
        if (DeadZone.X > SoftZone.X || DeadZone.Y > SoftZone.Y) throw new ArgumentException("The dead zone must fit in the soft zone.");
        if (!NotNegative(ShakeGain)) throw new ArgumentException("Shake gain must be zero or positive.");
        foreach (var id in new[] { FollowNode, LookAtNode, PathNode })
            if (id is not null && !Guid.TryParse(id, out _)) throw new ArgumentException($"'{id}' is not the ID of a node.");

        static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
        static bool NotNegative(float value) => value >= 0 && float.IsFinite(value);
        static bool Share(Vector2 value) => value.X is >= 0 and <= 1 && value.Y is >= 0 and <= 1;
    }
}
