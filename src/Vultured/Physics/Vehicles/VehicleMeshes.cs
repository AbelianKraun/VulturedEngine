using System.Numerics;

namespace Vultured.Physics;

/// <summary>
/// Procedural car parts in chassis space (forward -Z, ground at y = 0), so a car needs no model file: a body and a
/// glass cabin extruded from side profiles, and a tyre and hub lying along the axle (X).
/// </summary>
public static class VehicleMeshes
{
    private static readonly Vector2[] BodyProfile =
        [new(-2.15f, 0.42f), new(2.15f, 0.42f), new(2.2f, 0.86f), new(1.95f, 0.98f), new(-1.7f, 0.93f), new(-2.17f, 0.74f)];

    private static readonly Vector2[] CabinProfile =
        [new(-0.95f, 0.9f), new(1.45f, 0.95f), new(1.05f, 1.4f), new(-0.2f, 1.43f)];

    /// <summary>Lower body: bumpers, hood and trunk, <paramref name="width"/> metres wide.</summary>
    public static MeshData Body(float width = 1.66f, float length = 4.3f) => Extrude(BodyProfile, width, length / 4.3f);

    /// <summary>Glass cabin, a little narrower than the body.</summary>
    public static MeshData Cabin(float width = 1.46f, float length = 4.3f) => Extrude(CabinProfile, width, length / 4.3f);

    /// <summary>A tyre of <paramref name="radius"/> and <paramref name="width"/> whose axle is X, centred on the origin.</summary>
    public static MeshData Tyre(float radius = 0.33f, float width = 0.22f) => AlongX(MeshData.Cylinder(radius, width, 28));

    /// <summary>The rim face, a thin disc sticking out of the tyre on both sides.</summary>
    public static MeshData Hub(float radius = 0.33f, float width = 0.22f) => AlongX(MeshData.Cylinder(radius * 0.62f, width + 0.02f, 6));

    /// <summary>Extrudes a star-shaped side profile of (z, y) points across X; flat-shaded, closed.</summary>
    public static MeshData Extrude(IReadOnlyList<Vector2> profile, float width, float lengthScale = 1)
    {
        var data = new MeshData();
        var half = width / 2;
        var centre = Vector2.Zero;
        foreach (var point in profile) centre += point;
        centre /= profile.Count;
        Vector3 At(Vector2 p, float x) => new(x, p.Y, (p.X - centre.X) * lengthScale + centre.X);
        for (var i = 0; i < profile.Count; i++)
        {
            var a = profile[i];
            var b = profile[(i + 1) % profile.Count];
            var edge = b - a;
            var normal2 = Vector2.Normalize(new Vector2(edge.Y, -edge.X));
            if (Vector2.Dot(normal2, (a + b) / 2 - centre) < 0) normal2 = -normal2;
            var normal = new Vector3(0, normal2.Y, normal2.X);
            Quad(data, At(a, -half), At(b, -half), At(b, half), At(a, half), normal);
            foreach (var side in (ReadOnlySpan<float>)[-1f, 1f])
                Triangle(data, At(centre, side * half), At(a, side * half), At(b, side * half), new Vector3(side, 0, 0));
        }
        data.ComputeTangents();
        return data;
    }

    private static void Quad(MeshData data, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal)
    {
        Triangle(data, a, b, c, normal);
        Triangle(data, a, c, d, normal);
    }

    /// <summary>Adds a flat triangle wound counter-clockwise as seen from <paramref name="normal"/>.</summary>
    private static void Triangle(MeshData data, Vector3 a, Vector3 b, Vector3 c, Vector3 normal)
    {
        if (Vector3.Dot(Vector3.Cross(b - a, c - a), normal) < 0) (b, c) = (c, b);
        var start = (uint)data.Vertices.Count;
        foreach (var p in (ReadOnlySpan<Vector3>)[a, b, c])
            data.Vertices.Add(new Vertex(p, normal, new Vector2(p.Z * 0.25f, p.Y * 0.25f), Vector4.Zero));
        data.Indices.AddRange([start, start + 1, start + 2]);
    }

    private static MeshData AlongX(MeshData data)
    {
        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -MathF.PI / 2);
        for (var i = 0; i < data.Vertices.Count; i++)
        {
            var v = data.Vertices[i];
            var tangent = Vector3.Transform(new Vector3(v.Tangent.X, v.Tangent.Y, v.Tangent.Z), rotation);
            data.Vertices[i] = v with
            {
                Position = Vector3.Transform(v.Position, rotation),
                Normal = Vector3.Transform(v.Normal, rotation),
                Tangent = new Vector4(tangent, v.Tangent.W),
            };
        }
        return data;
    }
}

/// <summary>
/// Tyre marks on the ground: a dynamic mesh of quads (a ring of <c>capacity</c> segments, the oldest overwritten)
/// laid where a wheel slides faster than <see cref="SlideThreshold"/>. Put <see cref="Mesh"/> on a node with an
/// identity transform and a dark material, and call <see cref="Update"/> after the physics step.
/// </summary>
public sealed class SkidMarks : IDisposable
{
    private readonly Vertex[] _vertices;
    private readonly Dictionary<(Vehicle, int), Vector3> _last = [];
    private int _next;
    private bool _dirty;

    public SkidMarks(GraphicsDevice device, int capacity = 2048)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 1);
        _vertices = new Vertex[capacity * 4];
        var indices = new uint[capacity * 6];
        for (var i = 0; i < capacity; i++)
        {
            var v = (uint)i * 4;
            indices.AsSpan(i * 6, 6).SetValues(v, v + 1, v + 2, v, v + 2, v + 3);
        }
        Mesh = Mesh.CreateEditable(device, _vertices, indices, MeshUsage.Dynamic);
    }

    public Mesh Mesh { get; }

    /// <summary>Contact sliding speed in m/s above which a wheel leaves a mark.</summary>
    public float SlideThreshold { get; set; } = 2.5f;

    /// <summary>Shortest segment in metres; shorter moves extend the current one later.</summary>
    public float SegmentLength { get; set; } = 0.25f;

    public int SegmentCount => Math.Min(_next, _vertices.Length / 4);

    public void Update(Vehicle vehicle)
    {
        for (var i = 0; i < vehicle.WheelStates.Count; i++)
        {
            var state = vehicle.WheelStates[i];
            var key = (vehicle, i);
            if (!state.IsGrounded || state.SlideSpeed < SlideThreshold || state.Surface == TyreSurface.Ice)
            {
                _last.Remove(key);
                continue;
            }
            var point = state.ContactPoint + state.ContactNormal * 0.015f;
            if (!_last.TryGetValue(key, out var from))
            {
                _last[key] = point;
                continue;
            }
            if (Vector3.DistanceSquared(from, point) < SegmentLength * SegmentLength) continue;
            var direction = Vector3.Normalize(point - from);
            var side = Vector3.Cross(direction, state.ContactNormal);
            if (side.LengthSquared() < 1e-6f) continue;
            side = Vector3.Normalize(side) * (vehicle.Description.Wheels[i].Width / 2);
            var at = _next++ % (_vertices.Length / 4) * 4;
            var normal = state.ContactNormal;
            _vertices[at] = new Vertex(from - side, normal, new(0, 0), new(1, 0, 0, 1));
            _vertices[at + 1] = new Vertex(from + side, normal, new(1, 0), new(1, 0, 0, 1));
            _vertices[at + 2] = new Vertex(point + side, normal, new(1, 1), new(1, 0, 0, 1));
            _vertices[at + 3] = new Vertex(point - side, normal, new(0, 1), new(1, 0, 0, 1));
            _last[key] = point;
            _dirty = true;
        }
        if (!_dirty) return;
        Mesh.SetVertices(_vertices);
        _dirty = false;
    }

    public void Clear()
    {
        Array.Clear(_vertices);
        _last.Clear();
        _next = 0;
        Mesh.SetVertices(_vertices);
    }

    public void Dispose() => Mesh.Dispose();
}

file static class SpanExtensions
{
    public static void SetValues(this Span<uint> span, params ReadOnlySpan<uint> values) => values.CopyTo(span);
}
