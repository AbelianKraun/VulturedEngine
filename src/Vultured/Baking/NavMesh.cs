using System.Numerics;

namespace Vultured;

public sealed record NavPolygon(Vector3[] Vertices, int[] Neighbors, int Region)
{
    internal Vector3 Center => (Vertices[0] + Vertices[2]) * 0.5f;
    internal Vector3 Closest(Vector3 point)
    {
        var a = Geometry.ClosestPointOnTriangle(point, Vertices[0], Vertices[1], Vertices[2]);
        var b = Geometry.ClosestPointOnTriangle(point, Vertices[0], Vertices[2], Vertices[3]);
        return Vector3.DistanceSquared(a, point) <= Vector3.DistanceSquared(b, point) ? a : b;
    }
}

public readonly record struct NavPortal(Vector3 Left, Vector3 Right);
public readonly record struct NavHit(Vector3 Position, int Polygon);

public sealed partial class NavMesh
{
    private readonly Dictionary<(int X, int Z), List<int>> _columns = [];

    public NavMesh(NavPolygon[] polygons, int regionCount = 0, Vector3[][]? contours = null,
        Vector2 origin = default, float cellSize = 0)
    {
        Polygons = polygons;
        RegionCount = regionCount;
        _contours = contours ?? [];
        Origin = origin;
        CellSize = cellSize;
        if (cellSize <= 0) return;
        for (var i = 0; i < polygons.Length; i++)
        {
            var key = Column(polygons[i].Center);
            if (!_columns.TryGetValue(key, out var polygonsInColumn)) _columns.Add(key, polygonsInColumn = []);
            polygonsInColumn.Add(i);
        }
    }

    public NavPolygon[] Polygons { get; private set; }

    /// <summary>Numbers that <see cref="NavPolygon.Region"/> takes. Two polygons with different ones can still be joined after the ground changed.</summary>
    public int RegionCount { get; private set; }

    /// <summary>The outlines of the walkable ground.</summary>
    public Vector3[][] Contours => _contours ??= ExtractContours(Polygons, default);
    public Vector2 Origin { get; }
    public float CellSize { get; }

    private (int X, int Z) Column(Vector3 point) =>
        ((int)MathF.Floor((point.X - Origin.X) / CellSize), (int)MathF.Floor((point.Z - Origin.Y) / CellSize));

    public bool SampleNearest(Vector3 point, float maxDistance, out NavHit hit)
    {
        hit = default;
        if (!(maxDistance >= 0)) return false;
        if (!float.IsFinite(point.X) || !float.IsFinite(point.Y) || !float.IsFinite(point.Z)) return false;
        var nearest = new NavHit(default, -1);
        var best = maxDistance * maxDistance + 1e-10f;
        if (CellSize > 0 && maxDistance / CellSize < 256)
        {
            var (minX, minZ) = Column(point - new Vector3(maxDistance + 1e-5f));
            var (maxX, maxZ) = Column(point + new Vector3(maxDistance + 1e-5f));
            for (var z = (long)minZ; z <= maxZ; z++)
            for (var x = (long)minX; x <= maxX; x++)
                if (_columns.TryGetValue(((int)x, (int)z), out var indices))
                    foreach (var index in indices) Consider(index);
        }
        else
        {
            for (var i = 0; i < Polygons.Length; i++) Consider(i);
        }
        if (nearest.Polygon < 0) return false;
        hit = nearest;
        return true;

        void Consider(int i)
        {
            var position = Polygons[i].Closest(point);
            var distance = Vector3.DistanceSquared(position, point);
            if (distance > best || (distance == best && nearest.Polygon >= 0 && i > nearest.Polygon)) return;
            best = distance;
            nearest = new(position, i);
        }
    }

    /// <summary>Returns a complete path, or an empty array if either endpoint cannot reach the other.</summary>
    public Vector3[] FindPath(Vector3 start, Vector3 end, float snapDistance = 2)
    {
        if (!SampleNearest(start, snapDistance, out var from) || !SampleNearest(end, snapDistance, out var to)) return [];
        if (from.Polygon == to.Polygon) return [from.Position, to.Position];
        if (Region(from.Polygon) != Region(to.Polygon)) return [];

        var costs = new float[Polygons.Length];
        Array.Fill(costs, float.PositiveInfinity);
        var previous = new (int Index, int Edge)[Polygons.Length];
        PriorityQueue<(int Index, float Cost), float> pending = new();
        costs[from.Polygon] = 0;
        pending.Enqueue((from.Polygon, 0), 0);
        while (pending.TryDequeue(out var current, out _))
        {
            if (current.Cost > costs[current.Index]) continue;
            if (current.Index == to.Polygon) break;
            var polygon = Polygons[current.Index];
            for (var i = 0; i < polygon.Neighbors.Length; i++)
            {
                var other = polygon.Neighbors[i];
                if (other < 0) continue;
                var center = Polygons[other].Center;
                var cost = current.Cost + Vector3.Distance(polygon.Center, center);
                if (cost >= costs[other]) continue;
                costs[other] = cost;
                previous[other] = (current.Index, i);
                pending.Enqueue((other, cost), cost + Vector3.Distance(center, Polygons[to.Polygon].Center));
            }
        }
        if (!float.IsFinite(costs[to.Polygon])) return [];
        List<NavPortal> portals = [];
        for (var i = to.Polygon; i != from.Polygon;)
        {
            var (index, edge) = previous[i];
            var v = Polygons[index].Vertices;
            portals.Add(new(v[(edge + 1) % v.Length], v[edge]));
            i = index;
        }
        portals.Reverse();
        return PullString(from.Position, to.Position, portals);
    }

    /// <summary>Walks a segment across polygon portals. Returns true at a boundary hit.</summary>
    public bool Raycast(Vector3 start, Vector3 end, out NavHit hit, float snapDistance = 2)
    {
        hit = default;
        if (!SampleNearest(start, snapDistance, out var from)) return false;
        var index = from.Polygon;
        var traveled = 0f;
        for (var i = 0; i <= Polygons.Length; i++)
        {
            var polygon = Polygons[index];
            var exit = -1;
            var fraction = float.PositiveInfinity;
            for (var edge = 0; edge < polygon.Vertices.Length; edge++)
            {
                var a = polygon.Vertices[edge];
                var b = polygon.Vertices[(edge + 1) % polygon.Vertices.Length];
                var atEnd = Area(a, b, end);
                if (atEnd >= -1e-6f) continue;
                var atStart = Area(a, b, from.Position);
                var t = atStart / (atStart - atEnd);
                if (t < traveled - 1e-5f || t >= fraction) continue;
                fraction = MathF.Max(traveled, t);
                exit = edge;
            }
            if (exit < 0) return false;
            var next = polygon.Neighbors[exit];
            if (next < 0)
            {
                hit = new(polygon.Closest(Vector3.Lerp(from.Position, end, fraction)), index);
                return true;
            }
            traveled = fraction;
            index = next;
        }
        return false;
    }

    public static Vector3[] PullString(Vector3 start, Vector3 end, IReadOnlyList<NavPortal> portals)
    {
        List<Vector3> corners = [start];
        var apex = start;
        var left = start;
        var right = start;
        var apexIndex = -1;
        var leftIndex = -1;
        var rightIndex = -1;
        for (var i = 0; i <= portals.Count; i++)
        {
            var (newLeft, newRight) = i == portals.Count ? new NavPortal(end, end) : portals[i];
            if (Area(apex, right, newRight) >= 0)
            {
                if (SameXZ(apex, right) || Area(apex, left, newRight) <= 0)
                {
                    right = newRight;
                    rightIndex = i;
                }
                else
                {
                    corners.Add(left);
                    apex = left;
                    apexIndex = leftIndex;
                    Restart();
                    continue;
                }
            }
            if (Area(apex, left, newLeft) <= 0)
            {
                if (SameXZ(apex, left) || Area(apex, right, newLeft) >= 0)
                {
                    left = newLeft;
                    leftIndex = i;
                }
                else
                {
                    corners.Add(right);
                    apex = right;
                    apexIndex = rightIndex;
                    Restart();
                }
            }

            void Restart()
            {
                left = right = apex;
                leftIndex = rightIndex = apexIndex;
                i = apexIndex;
            }
        }
        if (corners[^1] != end) corners.Add(end);
        return [.. corners];
    }

    internal static float Area(Vector3 a, Vector3 b, Vector3 c) =>
        (b.X - a.X) * (c.Z - a.Z) - (b.Z - a.Z) * (c.X - a.X);

    private static bool SameXZ(Vector3 a, Vector3 b) =>
        MathF.Abs(a.X - b.X) <= 1e-6f && MathF.Abs(a.Z - b.Z) <= 1e-6f;

    public void DrawDebug()
    {
        var offset = new Vector3(0, 0.035f, 0);
        foreach (var polygon in Polygons)
        {
            for (var i = 0; i < polygon.Vertices.Length; i++)
            {
                var color = polygon.Neighbors[i] < 0 ? new Vector4(0.06f, 1, 0.65f, 1) : new Vector4(0.1f, 0.5f, 0.65f, 0.45f);
                DebugDraw.Line(polygon.Vertices[i] + offset, polygon.Vertices[(i + 1) % polygon.Vertices.Length] + offset, color);
            }
        }
    }
}

public sealed record NavAgentSettings(Vector3 Destination = default, float Speed = 2, float TurnSpeed = 12)
{
    public NavAgentSettings() : this(default(Vector3)) { }
}

/// <summary>Runtime navigation component. The node origin represents the agent's feet.</summary>
public sealed class NavAgent(Node node)
{
    private NavMesh? _mesh;
    private int _version;
    private Vector3? _destination;
    private Vector3[] _path = [];
    private int _corner;
    private bool _dirty = true;

    public Node Node { get; } = node;
    public Vector3? Destination
    {
        get => _destination;
        set
        {
            if (_destination == value) return;
            _destination = value;
            _dirty = true;
        }
    }
    public float Speed { get; set; } = 2;
    public float TurnSpeed { get; set; } = 12;
    public bool HasPath => !_dirty && _corner < _path.Length;

    internal void Update(NavMesh? mesh, float delta)
    {
        if (mesh is null)
        {
            _mesh = null;
            _path = [];
            return;
        }
        var position = Node.WorldMatrix.Translation;
        if (_dirty || _mesh != mesh || _version != mesh.Version)
        {
            (_mesh, _version) = (mesh, mesh.Version);
            _path = _destination is { } destination ? mesh.FindPath(position, destination) : [];
            _corner = 0;
            _dirty = false;
        }
        if (!HasPath || !float.IsFinite(Speed) || Speed <= 0 || delta <= 0) return;
        var parent = Node.Parent?.WorldMatrix ?? Matrix4x4.Identity;
        if (!Matrix4x4.Invert(parent, out var inverse)) return;
        var distance = Speed * delta;
        var heading = Vector3.Zero;
        while (distance > 0 && _corner < _path.Length)
        {
            var target = _path[_corner];
            var flat = target - position;
            flat.Y = 0;
            var length = flat.Length();
            if (length <= distance + 1e-5f)
            {
                if (length > 1e-5f) heading = flat;
                position = target;
                distance -= length;
                _corner++;
            }
            else
            {
                heading = flat;
                var next = Vector3.Lerp(position, target, distance / length);
                if (!mesh.SampleNearest(next, 2, out var surface)) break;
                // Keep horizontal steering on the A* corridor, using the polygon only for floor height.
                position = new(next.X, surface.Position.Y, next.Z);
                break;
            }
        }
        Node.Transform.Position = Vector3.Transform(position, inverse);
        if (heading.LengthSquared() <= 1e-8f || !float.IsFinite(TurnSpeed) || TurnSpeed <= 0) return;
        var local = Vector3.TransformNormal(heading, inverse);
        var facing = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(-local.X, -local.Z));
        Node.Transform.Rotation = Quaternion.Slerp(Node.Transform.Rotation, facing, 1 - MathF.Exp(-TurnSpeed * delta));
    }
}

public sealed class NavigationService
{
    private readonly Dictionary<Node, NavAgent> _agents = [];
    public NavMesh? Mesh { get; set; }

    public NavAgent AddAgent(Node node)
    {
        if (_agents.TryGetValue(node, out var agent)) return agent;
        agent = new(node);
        _agents.Add(node, agent);
        return agent;
    }

    public NavAgent? GetAgent(Node node) => _agents.GetValueOrDefault(node);
    public bool RemoveAgent(Node node) => _agents.Remove(node);
    public Vector3[] FindPath(Vector3 start, Vector3 end, float snapDistance = 2) =>
        Mesh?.FindPath(start, end, snapDistance) ?? [];

    public bool SampleNearest(Vector3 point, out NavHit hit, float maxDistance = 2)
    {
        hit = default;
        return Mesh?.SampleNearest(point, maxDistance, out hit) == true;
    }

    public bool Raycast(Vector3 start, Vector3 end, out NavHit hit, float snapDistance = 2)
    {
        hit = default;
        return Mesh?.Raycast(start, end, out hit, snapDistance) == true;
    }

    internal void Update(Node root, float delta)
    {
        foreach (var (node, agent) in _agents)
        {
            var ancestor = node;
            while (ancestor.Parent is { } parent) ancestor = parent;
            if (ancestor == root) agent.Update(Mesh, delta);
        }
    }

    internal void Clear()
    {
        Mesh = null;
        _agents.Clear();
    }
}

