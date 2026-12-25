using System.Numerics;

namespace Vultured.Logic;

/// <summary>
/// Walks the node to a point, or after a node that moves, along the navigation mesh; straight ahead in a scene without one. A node
/// with a Character walks with its controller. Succeeds at <see cref="StopDistance"/>, and fails when there is no way or when the
/// node has been stuck for two seconds.
/// </summary>
[LogicNode("Move to", "Movement", Description = "Walks to a point or a node, along the navigation mesh when the scene has one.")]
public sealed class MoveTo : LogicTask
{
    [BlackboardKey(BlackboardType.Vector, BlackboardType.Node), Tooltip("The blackboard value with the point or the node to go to. Empty uses Point.")]
    public string Target = "";
    [Tooltip("Where to go without a Target, in world space.")]
    public Vector3 Point;
    [Range(0, 20), Tooltip("Metres per second. 0 takes the speed of the Nav agent on the node, or else 2.")]
    public float Speed;
    [Range(0, 20), Tooltip("How near is near enough, in metres.")]
    public float StopDistance = 0.3f;

    // A target that moves is looked for again when it is this far from where the path ends, and this often at most.
    private const float Drift = 0.4f;
    private const double Pause = 0.25;
    private const double Patience = 2;

    private readonly Vector3[] _straight = new Vector3[1];
    private Vector3[] _path = [];
    private int _corner;
    private Vector3 _planned;
    private double _plannedAt;
    private NavMesh? _mesh;
    private int _version;
    private Vector3 _stuckAt;
    private double _stuckSince;

    public override void Enter()
    {
        _path = [];
        (_corner, _plannedAt) = (0, double.NegativeInfinity);
        _stuckSince = Runner.Seconds;
        _stuckAt = Position;
        // The component would walk on to a place of its own.
        if (Scene.Navigation.GetAgent(Node) is { } agent) agent.Destination = null;
    }

    private Vector3 Position => Character?.FootPosition ?? Node.WorldMatrix.Translation;
    private Vultured.Physics.CharacterController? Character =>
        Node.Components?.Character is not null && App.GetCharacter(Node) is { IsDestroyed: false } character ? character : null;

    public override LogicStatus Update(Time time)
    {
        var target = Point;
        if (Target.Length > 0 && !Blackboard.TryGetPosition(Target, out target)) return LogicStatus.Failed;
        var position = Position;
        if (Near(position, target, StopDistance)) return LogicStatus.Succeeded;

        var mesh = Scene.Navigation.Mesh;
        var stale = double.IsNegativeInfinity(_plannedAt) || mesh != _mesh || mesh is not null && mesh.Version != _version;
        var moved = Vector3.DistanceSquared(_planned, target);
        if (stale || Runner.Seconds - _plannedAt >= Pause && (moved > Drift * Drift || _corner >= _path.Length && moved > 1e-6f))
        {
            (_mesh, _version, _planned, _plannedAt, _corner) = (mesh, mesh?.Version ?? 0, target, Runner.Seconds, 0);
            _straight[0] = target;
            _path = mesh is null ? _straight : mesh.FindPath(position, target);
            if (_path.Length == 0) return LogicStatus.Failed;
        }
        var agent = Node.Components?.NavAgent;
        var speed = Speed > 0 ? Speed : agent?.Speed ?? 2;
        while (_corner < _path.Length && Near(position, _path[_corner], _corner == _path.Length - 1 ? 0.02f : 0.1f)) _corner++;
        if (_corner >= _path.Length)
            // As near as the mesh lets it, unless the target has gone on meanwhile.
            return Vector3.DistanceSquared(_planned, target) > 1e-6f ? LogicStatus.Running : LogicStatus.Succeeded;

        var way = _path[_corner] - position;
        way.Y = 0;
        var length = way.Length();
        var stride = MathF.Min(speed * time.Delta, length);
        if (length > 1e-5f)
        {
            way /= length;
            Face(Node, way, agent?.TurnSpeed ?? 12, time.Delta);
        }
        if (Character is { } character) character.Move(way * (stride / time.Delta), time.Delta);
        else Place(position, way, stride, length, mesh);

        if (Vector3.DistanceSquared(Position, _stuckAt) > 0.04f) (_stuckAt, _stuckSince) = (Position, Runner.Seconds);
        return Runner.Seconds - _stuckSince > Patience ? LogicStatus.Failed : LogicStatus.Running;
    }

    private void Place(Vector3 position, Vector3 way, float stride, float length, NavMesh? mesh)
    {
        var next = position + way * stride;
        next.Y = float.Lerp(position.Y, _path[_corner].Y, length > 1e-5f ? stride / length : 1);
        if (mesh is not null && mesh.SampleNearest(next, 2, out var ground)) next.Y = ground.Position.Y;
        if (Matrix4x4.Invert(Node.Parent?.WorldMatrix ?? Matrix4x4.Identity, out var inverse)) Node.Transform.Position = Vector3.Transform(next, inverse);
    }

    /// <summary>Near on the ground plan, and on the same floor.</summary>
    private static bool Near(Vector3 a, Vector3 b, float distance) =>
        new Vector2(a.X - b.X, a.Z - b.Z).LengthSquared() <= distance * distance && MathF.Abs(a.Y - b.Y) < 1.5f;

    /// <summary>Turns a node about the vertical towards a direction in world space, and returns the angle that is left in radians.</summary>
    internal static float Face(Node node, Vector3 direction, float rate, float seconds)
    {
        if (!Matrix4x4.Invert(node.Parent?.WorldMatrix ?? Matrix4x4.Identity, out var inverse)) return 0;
        var local = Vector3.TransformNormal(direction, inverse);
        if (local.X * local.X + local.Z * local.Z < 1e-8f) return 0;
        var facing = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(-local.X, -local.Z));
        node.Transform.Rotation = Quaternion.Normalize(Quaternion.Slerp(node.Transform.Rotation, facing, 1 - MathF.Exp(-rate * seconds)));
        return 2 * MathF.Acos(MathF.Min(1, MathF.Abs(Quaternion.Dot(node.Transform.Rotation, facing))));
    }
}
