using System.Numerics;

namespace Vultured;

/// <summary>The camera of the photo mode, moved by the player or a script: <c>App.PhotoMode.Camera</c>. Angles are in radians.</summary>
public sealed class PhotoCamera
{
    private const float MaxPitch = 89f * MathF.PI / 180f, Nearest = 0.3f;
    internal const float MinFieldOfView = MathF.PI / 18, MaxFieldOfView = 11 * MathF.PI / 18;

    private CameraPose _start;
    private float _radius = 0.2f;
    private uint _layers = uint.MaxValue;
    private Node? _subject;
    private float _height, _distance = 3;
    private Vector3 _middle, _position;

    internal CameraClearance? Clearance { get; set; }

    /// <summary>What the camera may not go further from than <see cref="MaxDistance"/>.</summary>
    public Vector3 Anchor { get; private set; }
    public float MaxDistance { get; private set; } = 10;

    public PhotoCameraMode Mode
    {
        get;
        set
        {
            if (value == field) return;
            field = value;
            if (value != PhotoCameraMode.Orbit) return;
            // It keeps its place and turns to the pivot.
            var way = Pivot - Position;
            _distance = Math.Clamp(way.Length(), Nearest, MaxDistance);
            if (way.LengthSquared() < 1e-4f) return;
            way = Vector3.Normalize(way);
            (Yaw, Pitch) = (CameraAim.YawOf(way), MathF.Asin(Math.Clamp(way.Y, -1, 1)));
        }
    }

    /// <summary>Where it stands. Setting it stops at <see cref="MaxDistance"/>, but not at walls, and ends an orbit.</summary>
    public Vector3 Position
    {
        get => _position;
        set
        {
            Mode = PhotoCameraMode.Fly;
            _position = Within(value);
        }
    }

    public float Yaw { get; set; }
    public float Pitch { get; set => field = Math.Clamp(value, -MaxPitch, MaxPitch); }
    /// <summary>Leans the picture, clockwise when positive.</summary>
    public float Roll { get; set => field = Math.Clamp(value, -MathF.PI, MathF.PI); }
    /// <summary>Vertical, from 10 to 110 degrees.</summary>
    public float FieldOfView { get; set => field = Math.Clamp(value, MinFieldOfView, MaxFieldOfView); }
    /// <summary>Half the height of the picture of an orthographic camera, in place of <see cref="FieldOfView"/>.</summary>
    public float OrthographicSize { get; set => field = Math.Clamp(value, _start.OrthographicSize / 8, _start.OrthographicSize * 4); }
    /// <summary>How much larger an orthographic picture is than the game's, from 0.25 to 8.</summary>
    public float Magnification { get => _start.OrthographicSize / OrthographicSize; set => OrthographicSize = _start.OrthographicSize / Math.Clamp(value, 0.25f, 8); }
    public bool IsOrthographic => _start.Projection == ProjectionMode.Orthographic;

    /// <summary>Metres from the pivot in an orbit.</summary>
    public float Distance { get => _distance; set => _distance = Math.Clamp(value, Nearest, MaxDistance); }

    /// <summary>What an orbit turns around: the subject, or what was in the middle of the picture.</summary>
    public Vector3 Pivot => (_subject is { } node ? node.WorldMatrix.Translation + Vector3.UnitY * _height : _middle) + _lifted;
    private Vector3 _lifted;

    public Vector3 Forward => Vector3.Transform(-Vector3.UnitZ, Rotation);
    public Quaternion Rotation => Quaternion.Normalize(Camera.Orientation(Yaw, Pitch) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -Roll));

    /// <summary>Turns to a point of the world.</summary>
    public void LookAt(Vector3 target)
    {
        var way = target - Position;
        if (way.LengthSquared() < 1e-8f) return;
        way = Vector3.Normalize(way);
        (Yaw, Pitch) = (CameraAim.YawOf(way), MathF.Asin(Math.Clamp(way.Y, -1, 1)));
    }

    /// <summary>Back to the game's own picture.</summary>
    public void Reset()
    {
        Mode = PhotoCameraMode.Fly;
        _lifted = default;
        Place(_start);
    }

    internal void Begin(CameraPose pose, PhotoModeSettings settings, Node? subject, float ahead)
    {
        (_start, _subject, _height, _radius, _layers, MaxDistance) = (pose, subject, settings.SubjectHeight, settings.CollisionRadius, settings.CollisionLayers, settings.MaxDistance);
        _middle = pose.Position + pose.Forward * ahead;
        _lifted = default;
        // A camera that starts further out than allowed may go as far as it is, not further.
        Anchor = subject is null ? pose.Position : Pivot;
        MaxDistance = MathF.Max(MaxDistance, Vector3.Distance(Anchor, pose.Position));
        Reset();
    }

    private void Place(CameraPose pose)
    {
        Position = pose.Position;
        var forward = pose.Forward;
        (Yaw, Pitch) = (CameraAim.YawOf(forward), MathF.Asin(Math.Clamp(forward.Y, -1, 1)));
        var flat = Vector3.Transform(Vector3.UnitY, Quaternion.Inverse(Camera.Orientation(Yaw, Pitch)) * pose.Rotation);
        Roll = MathF.Atan2(flat.X, flat.Y);
        FieldOfView = pose.FieldOfView;
        OrthographicSize = pose.OrthographicSize;
    }

    internal CameraPose Pose => _start with { Position = Position, Rotation = Rotation, FieldOfView = FieldOfView, OrthographicSize = OrthographicSize };

    /// <summary>Turns by a drag or a stick. X goes right and Y up.</summary>
    /// <param name="amount">Radians at a normal lens; a long one turns slower.</param>
    internal void Turn(Vector2 amount)
    {
        if (IsOrthographic)
        {
            Go(Vector3.Transform(new Vector3(amount, 0) * (OrthographicSize * 2), Rotation));
            return;
        }
        amount *= Math.Clamp(FieldOfView / (MathF.PI / 3), 0.2f, 1.2f);
        Yaw = MathF.IEEERemainder(Yaw + amount.X, MathF.Tau);
        Pitch += amount.Y;
    }

    /// <param name="input">Right, up and forward, each from -1 to 1.</param>
    /// <param name="step">Metres that 1 stands for.</param>
    internal void Move(Vector3 input, float step)
    {
        if (Mode == PhotoCameraMode.Orbit)
        {
            Yaw = MathF.IEEERemainder(Yaw - input.X * step / MathF.Max(Distance, 0.5f), MathF.Tau);
            Distance -= input.Z * step;
            _lifted = Vector3.UnitY * Math.Clamp(_lifted.Y + input.Y * step, -2, 2);
        }
        else if (input != Vector3.Zero)
        {
            // A flat game has no depth to move into.
            var way = IsOrthographic ? new Vector3(input.X, input.Y + input.Z, 0) : new(input.X, 0, -input.Z);
            Go((Vector3.Transform(way, Rotation) + (IsOrthographic ? default : Vector3.UnitY * input.Y)) * step);
        }
    }

    /// <summary>Puts an orbiting camera behind its pivot, in front of what is in the way.</summary>
    internal void Follow()
    {
        if (Mode != PhotoCameraMode.Orbit) return;
        var back = -Forward;
        var place = Pivot + back * (_radius > 0 && Clearance is { } room ? room(Pivot, back, Distance, _radius, _layers, _subject) : Distance);
        _position = Within(place);
    }

    private void Go(Vector3 way)
    {
        // Along a wall it goes on with what is left of each axis.
        if (Try(way)) return;
        Try(new(way.X, 0, 0));
        Try(new(0, way.Y, 0));
        Try(new(0, 0, way.Z));
    }

    /// <summary>Moves as far as the walls and the distance allow. False when a wall stopped it.</summary>
    private bool Try(Vector3 way)
    {
        var goal = Within(Position + way);
        var (step, length) = (goal - Position, Vector3.Distance(goal, Position));
        if (length < 1e-6f) return true;
        var direction = step / length;
        var free = _radius > 0 && Clearance is { } room ? room(Position, direction, length, _radius, _layers, _subject) : length;
        // Blocked both ways means it stands in something already, which it may leave.
        if (free <= 0 && Clearance!(Position, -direction, length, _radius, _layers, _subject) <= 0) free = length;
        if (free < length)
        {
            if (free > 0.01f) _position += direction * (free - 0.01f);
            return false;
        }
        _position = goal;
        return true;
    }

    private Vector3 Within(Vector3 place)
    {
        var way = place - Anchor;
        return way.Length() > MaxDistance ? Anchor + Vector3.Normalize(way) * MaxDistance : place;
    }
}
