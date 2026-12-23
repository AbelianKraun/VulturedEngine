using System.Numerics;
using Vultured.Splines;

namespace Vultured;

/// <summary>
/// The runtime half of the Virtual camera component, from <c>App.GetVirtualCamera(node)</c>. It exists while the node has
/// <see cref="NodeComponents.VirtualCamera"/> settings. Its properties read and write those settings, so a script and the
/// inspector see the same values.
/// </summary>
public sealed class VirtualCamera
{
    private VirtualCameraSettings? _checked;
    private bool _valid;
    private NodeLink _follow, _lookAt, _path;
    private PathSettings? _curveOf;
    private Spline? _curve, _line;

    // What the damping remembers from the last frame. Not started, the next one goes straight to the ideal pose.
    private bool _started, _aimed;
    private Vector3 _tracked;
    private float _heading;
    private float _ridden;
    private (float Yaw, float Pitch) _aim;
    private CameraBoom _boom;

    internal VirtualCamera(Node node) => Node = node;

    public Node Node { get; }

    /// <summary>The component's settings on the node. Assigning replaces them, as editing the component does.</summary>
    /// <exception cref="ArgumentException">A value is out of range.</exception>
    public VirtualCameraSettings Settings
    {
        get => Node.Components?.VirtualCamera ?? Current;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            Node.Components = (Node.Components ?? new()) with { VirtualCamera = value };
        }
    }

    public bool Enabled { get => Settings.Enabled; set => Settings = Settings with { Enabled = value }; }
    public int Priority { get => Settings.Priority; set => Settings = Settings with { Priority = value }; }

    /// <summary>The node the camera follows, or null when it has none or the scene does not hold it.</summary>
    public Node? Follow
    {
        get => _follow.Find(Root(Node), Settings.FollowNode);
        set => Settings = Settings with { FollowNode = _follow.Set(value) };
    }

    /// <summary>The node the camera keeps in the picture, or null when it has none or the scene does not hold it.</summary>
    public Node? LookAt
    {
        get => _lookAt.Find(Root(Node), Settings.LookAtNode);
        set => Settings = Settings with { LookAtNode = _lookAt.Set(value) };
    }

    /// <summary>Radians round a third-person or first-person camera's target.</summary>
    public float Yaw { get => Settings.Yaw; set => Settings = Settings with { Yaw = value }; }

    /// <summary>Radians upwards, held within 89 degrees either way.</summary>
    public float Pitch
    {
        get => Settings.Pitch;
        set => Settings = Settings with { Pitch = Math.Clamp(value, -VirtualCameraSettings.MaxPitch, VirtualCameraSettings.MaxPitch) };
    }

    /// <summary>How far along its path a dolly is, from 0 to 1.</summary>
    public float DollyPosition { get => Settings.DollyPosition; set => Settings = Settings with { DollyPosition = Math.Clamp(value, 0, 1) }; }

    /// <summary>Turns a third-person or first-person camera by a mouse or stick movement, in radians.</summary>
    /// <param name="minPitch">The lowest pitch it may reach.</param>
    /// <param name="maxPitch">The highest pitch it may reach.</param>
    public void Orbit(float yaw, float pitch, float minPitch = -1.2f, float maxPitch = 0.9f)
    {
        var settings = Settings;
        Settings = settings with { Yaw = CameraAim.Turn(0, settings.Yaw + yaw), Pitch = Math.Clamp(settings.Pitch + pitch, minPitch, maxPitch) };
    }

    /// <summary>The shot when the director last took it, before blending and shake.</summary>
    public CameraPose Pose { get; private set; }

    /// <summary>Forgets the damping, so the next frame shows the ideal shot. Call it after teleporting the target.</summary>
    public void Snap()
    {
        _started = _aimed = false;
        _boom.Reset();
    }

    internal VirtualCameraSettings Current { get; private set; } = new();

    /// <summary>The director's count when it last came across this camera in the tree.</summary>
    internal long Seen { get; set; } = -1;

    /// <summary>Takes changed settings over. False when the node has none or they make no camera.</summary>
    internal bool Refresh()
    {
        if (Node.Components?.VirtualCamera is not { } settings) return false;
        if (ReferenceEquals(settings, _checked)) return _valid;
        _checked = settings;
        try
        {
            settings.Validate();
            Current = settings;
            return _valid = true;
        }
        catch (ArgumentException error)
        {
            Log.Write(LogLevel.Warning, $"Virtual camera on '{Node.Name}': {error.Message}", new(LogTopic.Game, Node));
            return _valid = false;
        }
    }

    /// <summary>Works the shot out for this frame.</summary>
    /// <param name="aspect">Width over height of the picture, for the zones.</param>
    /// <param name="clearance">How much room the third-person camera has; null leaves collisions out.</param>
    internal CameraPose Evaluate(float seconds, float aspect, CameraClearance? clearance)
    {
        var settings = Current;
        var root = Root(Node);
        var target = _follow.Find(root, settings.FollowNode);
        var world = Node.WorldMatrix;
        var position = world.Translation;
        var rotation = Matrix4x4.Decompose(world, out _, out var turned, out _) ? turned : Quaternion.Identity;

        if (target is not null)
        {
            var heading = settings.Space == VirtualCameraSpace.World ? 0 : CameraAim.YawOf(LightGather.Forward(target.WorldMatrix));
            _heading = _started ? _heading + CameraAim.Turn(_heading, heading) * CameraAim.Share(settings.HeadingDamping, seconds) : heading;
            var space = Camera.Orientation(_heading, 0);
            var origin = target.WorldMatrix.Translation;
            _tracked = _started ? Trail(_tracked, origin, space, settings.Damping, seconds) : origin;
            var offset = Vector3.Transform(settings.FollowOffset, space);
            switch (settings.Body)
            {
                case VirtualCameraBody.Follow:
                    position = _tracked + offset;
                    break;
                case VirtualCameraBody.FirstPerson:
                    rotation = Camera.Orientation(_heading + settings.Yaw, settings.Pitch);
                    position = origin + Vector3.Transform(settings.FollowOffset, Camera.Orientation(_heading + settings.Yaw, 0));
                    break;
                case VirtualCameraBody.ThirdPerson:
                    rotation = Camera.Orientation(_heading + settings.Yaw, settings.Pitch);
                    var pivot = origin + offset;
                    var arm = _tracked - origin + Vector3.Transform(new(settings.Shoulder, 0, settings.Distance), rotation);
                    position = pivot + _boom.Reach(arm, CameraAim.Share(settings.CollisionReturn, seconds),
                        clearance is null || settings.CollisionRadius == 0 ? null
                            : (direction, length) => clearance(pivot, direction, length, settings.CollisionRadius, settings.CollisionLayers, target));
                    break;
            }
        }
        if (settings.Body == VirtualCameraBody.Dolly) position = Ride(root, settings, target, seconds) ?? position;
        _started = true;

        if (_lookAt.Find(root, settings.LookAtNode) is { } subject)
        {
            var direction = subject.WorldMatrix.Translation + settings.LookAtOffset - position;
            if (direction.LengthSquared() > 1e-8f) rotation = Aim(settings, direction, aspect, seconds);
        }
        else _aimed = false;

        return Pose = new(position, rotation)
        {
            Projection = settings.Projection, FieldOfView = settings.FieldOfView, OrthographicSize = settings.OrthographicSize,
            Near = settings.Near, Far = settings.Far,
        };
    }

    /// <summary>The shot with nothing moving and nothing in the way, or null when the settings make none. For the editor.</summary>
    internal CameraPose? Preview(float aspect)
    {
        Snap();
        return Refresh() ? Evaluate(0, aspect, null) : null;
    }

    /// <summary>The path a dolly rides and the space it is in.</summary>
    internal (Spline Curve, Matrix4x4 World) Track() => Rail(Root(Node), Settings);

    /// <summary>Puts the node where the camera is, so what hangs under it, and the scripts, find it there.</summary>
    internal void PlaceNode()
    {
        if (Current.Body != VirtualCameraBody.Fixed || Current.LookAtNode is not null) Pose.Place(Node);
    }

    private static Vector3 Trail(Vector3 from, Vector3 to, Quaternion space, Vector3 damping, float seconds)
    {
        var lag = Vector3.Transform(from - to, Quaternion.Inverse(space));
        lag *= Vector3.One - new Vector3(CameraAim.Share(damping.X, seconds), CameraAim.Share(damping.Y, seconds), CameraAim.Share(damping.Z, seconds));
        return to + Vector3.Transform(lag, space);
    }

    private (Spline Curve, Matrix4x4 World) Rail(Node root, VirtualCameraSettings settings)
    {
        if (_path.Find(root, settings.PathNode) is { Components.Path: { } path } node)
        {
            if (!ReferenceEquals(path, _curveOf)) (_curveOf, _curve) = (path, ScenePaths.Curve(path));
            return (_curve!, node.WorldMatrix);
        }
        // Two points are a path too.
        if (_line is null || _line.Points[0].Position != settings.DollyStart || _line.Points[1].Position != settings.DollyEnd)
            _line = Spline.FromPositions(SplineType.Linear, false, [settings.DollyStart, settings.DollyEnd]);
        return (_line, Node.Parent?.WorldMatrix ?? Matrix4x4.Identity);
    }

    private Vector3? Ride(Node root, VirtualCameraSettings settings, Node? target, float seconds)
    {
        var (curve, world) = Rail(root, settings);
        var length = curve.Length;
        if (length < 1e-5f) return curve.Points.Count > 0 ? Vector3.Transform(curve.Points[0].Position, world) : null;
        var wanted = settings.DollyPosition * length;
        if (settings.DollyToTarget && target is not null && Matrix4x4.Invert(world, out var inverse))
            wanted = curve.Project(Vector3.Transform(target.WorldMatrix.Translation, inverse)).DistanceAlong;
        else if (settings.DollySpeed != 0 && _started && seconds > 0)
        {
            wanted += settings.DollySpeed * seconds;
            wanted = curve.Closed ? wanted - length * MathF.Floor(wanted / length) : Math.Clamp(wanted, 0, length);
            Settings = settings with { DollyPosition = Math.Clamp(wanted / length, 0, 1) };
            Refresh();
        }
        var way = wanted - _ridden;
        if (curve.Closed) way -= length * MathF.Round(way / length);
        _ridden = _started ? _ridden + way * CameraAim.Share(settings.Damping.Z, seconds) : wanted;
        if (curve.Closed) _ridden -= length * MathF.Floor(_ridden / length);
        return Vector3.Transform(curve.GetPositionAtDistance(_ridden), world);
    }

    private Quaternion Aim(VirtualCameraSettings settings, Vector3 direction, float aspect, float seconds)
    {
        var parallel = settings.Projection == ProjectionMode.Orthographic;
        var height = parallel ? settings.OrthographicSize : MathF.Tan(settings.FieldOfView * 0.5f);
        var half = new Vector2(height * aspect, height);
        if (!_aimed) _aim = CameraAim.At(direction, settings.ScreenPosition, half, parallel);
        else
        {
            // Turn towards the edge of the dead zone, damped, then make sure that the soft zone still holds the target.
            var wanted = Held(_aim, settings.DeadZone);
            var share = CameraAim.Share(settings.AimDamping, seconds);
            _aim = (_aim.Yaw + CameraAim.Turn(_aim.Yaw, wanted.Yaw) * share, _aim.Pitch + (wanted.Pitch - _aim.Pitch) * share);
            _aim = Held(_aim, settings.SoftZone);
        }
        _aimed = true;
        return Camera.Orientation(_aim.Yaw, _aim.Pitch);

        (float Yaw, float Pitch) Held((float Yaw, float Pitch) aim, Vector2 zone)
        {
            var seen = CameraAim.OnScreen(direction, aim.Yaw, aim.Pitch, half, parallel);
            var inside = Vector2.Clamp(seen, settings.ScreenPosition - zone * 0.5f, settings.ScreenPosition + zone * 0.5f);
            return inside == seen ? aim : CameraAim.At(direction, inside, half, parallel);
        }
    }

    internal static Node Root(Node node)
    {
        while (node.Parent is { } parent) node = parent;
        return node;
    }

    /// <summary>A node named by ID, looked up once and again only when the ID changes or the node leaves the scene.</summary>
    private struct NodeLink
    {
        private string? _id;
        private Node? _node;

        public string? Set(Node? node)
        {
            _node = node;
            return _id = node?.Id.ToString();
        }

        public Node? Find(Node root, string? id)
        {
            if (id is null) return null;
            if (_node is not null && _id == id && Root(_node) == root) return _node;
            _id = id;
            return _node = Guid.TryParse(id, out var guid) ? ById(root, guid) : null;
        }

        private static Node? ById(Node node, Guid id)
        {
            if (node.Id == id) return node;
            foreach (var child in node.Children)
                if (ById(child, id) is { } found) return found;
            return null;
        }
    }
}
