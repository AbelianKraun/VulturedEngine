using System.Numerics;

namespace Vultured.Splines;

/// <summary>How the curve passes through its control points.</summary>
public enum SplineType
{
    /// <summary>Straight segments with corners at the points.</summary>
    Linear,

    /// <summary>Smooth curve through every point: centripetal Catmull-Rom, which has no cusps or self-intersections inside a segment.</summary>
    CatmullRom,

    /// <summary>Cubic Bézier through every point, shaped by each point's handles.</summary>
    Bezier,
}

/// <summary>
/// A control point. <paramref name="Roll"/> (radians, about the direction of travel) and <paramref name="Scale"/> are
/// interpolated linearly between points. The handles are offsets from the position, used by <see cref="SplineType.Bezier"/>
/// only: the curve leaves the point towards <c>Position + HandleOut</c> and arrives from <c>Position + HandleIn</c>.
/// </summary>
public readonly record struct SplinePoint(
    Vector3 Position, float Roll = 0, float Scale = 1, Vector3 HandleIn = default, Vector3 HandleOut = default);

/// <summary>
/// A 3D curve through control points, open or closed. Positions, tangents and second derivatives are exact
/// per-segment cubics; the curve parameter <c>u</c> runs 0..<see cref="SegmentCount"/>, one unit per segment.
/// Distance-based queries use an arc-length table so a follower moves at constant speed, and frames come from
/// rotation-minimising frames (double reflection, Wang et al. 2008) so a road or rail does not twist on its own.
/// Editing a point rebuilds the caches on the next query. Not thread-safe.
/// </summary>
public sealed class Spline
{
    /// <summary>Table samples per segment for arc length, frames and projection.</summary>
    public const int SamplesPerSegment = 32;

    internal readonly record struct Cubic(Vector3 A, Vector3 B, Vector3 C, Vector3 D)
    {
        public Vector3 Evaluate(float t)
        {
            var s = 1 - t;
            return s * s * s * A + 3 * s * s * t * B + 3 * s * t * t * C + t * t * t * D;
        }
    }

    private readonly List<SplinePoint> _points = [];
    private SplineType _type;
    private bool _closed;
    private bool _level;
    private Cubic[] _cubics = [];
    private bool _cubicsDirty = true;
    private bool _tableDirty = true;
    private float[] _lengths = [];
    private Vector3[] _positions = [];
    private Vector3[] _normals = [];

    public Spline(SplineType type = SplineType.CatmullRom, bool closed = false)
    {
        _type = type;
        _closed = closed;
    }

    /// <summary>Increases with every edit; lets meshes and followers notice the curve changed.</summary>
    public int Version { get; private set; }

    public IReadOnlyList<SplinePoint> Points => _points;

    public SplineType Type
    {
        get => _type;
        set { _type = value; Invalidate(); }
    }

    public bool Closed
    {
        get => _closed;
        set { _closed = value; Invalidate(); }
    }

    public int SegmentCount => _points.Count < 2 ? 0 : _closed ? _points.Count : _points.Count - 1;

    /// <summary>Largest curve parameter; equal to <see cref="SegmentCount"/>.</summary>
    public float MaxParameter => SegmentCount;

    /// <summary>Total arc length in meters.</summary>
    public float Length
    {
        get
        {
            EnsureTable();
            return _lengths.Length == 0 ? 0 : _lengths[^1];
        }
    }

    public static Spline FromPositions(SplineType type, bool closed, IEnumerable<Vector3> positions)
    {
        var spline = new Spline(type, closed);
        foreach (var position in positions) spline._points.Add(new SplinePoint(position));
        spline.Invalidate();
        return spline;
    }

    /// <summary>
    /// Keeps the frames upright instead of rotation-minimising: their right side lies level but for the roll, as a road over
    /// hills needs. A stretch that runs straight up keeps the frame before it.
    /// </summary>
    public bool Level
    {
        get => _level;
        set { _level = value; Invalidate(); }
    }

    /// <summary>At least the length of a segment, from its own four control places alone.</summary>
    internal float SegmentReach(int segment)
    {
        EnsureCubics();
        var c = _cubics[segment];
        return Vector3.Distance(c.A, c.B) + Vector3.Distance(c.B, c.C) + Vector3.Distance(c.C, c.D);
    }

    // ---- Editing ----------------------------------------------------------------------------------------------

    public int AddPoint(SplinePoint point)
    {
        _points.Add(point);
        Invalidate();
        return _points.Count - 1;
    }

    public int AddPoint(Vector3 position) => AddPoint(new SplinePoint(position));

    public void InsertPoint(int index, SplinePoint point)
    {
        _points.Insert(index, point);
        Invalidate();
    }

    public void RemovePoint(int index)
    {
        _points.RemoveAt(index);
        Invalidate();
    }

    public void SetPoint(int index, SplinePoint point)
    {
        _points[index] = point;
        Invalidate();
    }

    public void MovePoint(int index, Vector3 position) => SetPoint(index, _points[index] with { Position = position });

    public void Clear()
    {
        _points.Clear();
        Invalidate();
    }

    /// <summary>
    /// Sets every point's Bézier handles to a smooth shape: along the line between its neighbours, a third of the way
    /// to each. Open ends point straight at their only neighbour.
    /// </summary>
    public void AutoSmoothHandles()
    {
        var n = _points.Count;
        for (var i = 0; i < n; i++)
        {
            var p = _points[i];
            var hasPrevious = _closed || i > 0;
            var hasNext = _closed || i < n - 1;
            var previous = _points[(i + n - 1) % n].Position;
            var next = _points[(i + 1) % n].Position;
            var direction = (hasNext ? next : p.Position) - (hasPrevious ? previous : p.Position);
            var inLength = hasPrevious ? (p.Position - previous).Length() : 0;
            var outLength = hasNext ? (next - p.Position).Length() : 0;
            var unit = direction.LengthSquared() > 1e-12f ? Vector3.Normalize(direction) : Vector3.Zero;
            _points[i] = p with { HandleIn = -unit * inLength / 3, HandleOut = unit * outLength / 3 };
        }
        Invalidate();
    }

    // ---- Curve evaluation -------------------------------------------------------------------------------------

    public Vector3 GetPosition(float u)
    {
        if (!Locate(u, out var segment, out var s)) return _points.Count > 0 ? _points[0].Position : Vector3.Zero;
        return Position(segment, s);
    }

    /// <summary>First derivative with respect to the parameter (not unit length, and not constant speed).</summary>
    public Vector3 GetDerivative(float u)
    {
        if (!Locate(u, out var segment, out var s)) return Vector3.Zero;
        return Derivative(segment, s);
    }

    public Vector3 GetSecondDerivative(float u)
    {
        if (!Locate(u, out var segment, out var s)) return Vector3.Zero;
        EnsureCubics();
        var c = _cubics[segment];
        return 6 * ((1 - s) * (c.C - 2 * c.B + c.A) + s * (c.D - 2 * c.C + c.B));
    }

    /// <summary>Unit direction of travel. On a degenerate point it falls back to a nearby direction, then to -Z.</summary>
    public Vector3 GetTangent(float u)
    {
        if (!Locate(u, out var segment, out var s)) return -Vector3.UnitZ;
        return Tangent(segment, s);
    }

    public float GetRoll(float u) => Locate(u, out var segment, out var s) ? Attribute(segment, s, static p => p.Roll) : 0;

    public float GetScale(float u) => Locate(u, out var segment, out var s) ? Attribute(segment, s, static p => p.Scale) : 1;

    /// <summary>Position, tangent and rotation-minimising frame (with roll applied) at a curve parameter.</summary>
    public SplineFrame GetFrame(float u)
    {
        if (!Locate(u, out var segment, out var s))
            return new SplineFrame(_points.Count > 0 ? _points[0].Position : Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY, Vector3.UnitX, 1);
        EnsureTable();

        var tangent = Tangent(segment, s);
        var x = s * SamplesPerSegment;
        var cell = Math.Min((int)x, SamplesPerSegment - 1);
        var index = segment * SamplesPerSegment + cell;
        var blended = Vector3.Lerp(_normals[index], _normals[index + 1], x - cell);
        var up = Orthogonalize(blended, tangent, _normals[index]);
        var roll = Attribute(segment, s, static p => p.Roll);
        if (roll != 0) up = Vector3.Transform(up, Quaternion.CreateFromAxisAngle(tangent, roll));
        return new SplineFrame(Position(segment, s), tangent, up, Vector3.Cross(tangent, up), Attribute(segment, s, static p => p.Scale));
    }

    // ---- Arc length -------------------------------------------------------------------------------------------

    /// <summary>Distance along the curve from its start to parameter <paramref name="u"/>.</summary>
    public float ParameterToDistance(float u)
    {
        if (!Locate(u, out var segment, out var s)) return 0;
        EnsureTable();
        var x = s * SamplesPerSegment;
        var cell = Math.Min((int)x, SamplesPerSegment - 1);
        var index = segment * SamplesPerSegment + cell;
        var start = (float)cell / SamplesPerSegment;
        return _lengths[index] + Integrate(segment, start, s);
    }

    /// <summary>
    /// Curve parameter at <paramref name="distance"/> meters from the start. A closed spline wraps around; an open one
    /// clamps to its ends.
    /// </summary>
    public float DistanceToParameter(float distance)
    {
        var count = SegmentCount;
        if (count == 0) return 0;
        EnsureTable();
        var total = _lengths[^1];
        if (total <= 0) return 0;
        distance = _closed ? Wrap(distance, total) : Math.Clamp(distance, 0, total);

        var index = Array.BinarySearch(_lengths, distance);
        if (index < 0) index = ~index - 1;
        index = Math.Clamp(index, 0, _lengths.Length - 2);

        var segment = Math.Min(index / SamplesPerSegment, count - 1);
        var cell = index - segment * SamplesPerSegment;
        var s0 = (float)cell / SamplesPerSegment;
        var span = _lengths[index + 1] - _lengths[index];
        var s = span > 0 ? s0 + (distance - _lengths[index]) / span / SamplesPerSegment : s0;
        // Two Newton steps on the exact integral remove the error of assuming constant speed inside a cell.
        for (var i = 0; i < 2; i++)
        {
            var speed = Derivative(segment, s).Length();
            if (speed < 1e-6f) break;
            var error = _lengths[index] + Integrate(segment, s0, s) - distance;
            s = Math.Clamp(s - error / speed, s0, s0 + 1f / SamplesPerSegment);
        }
        return segment + s;
    }

    public Vector3 GetPositionAtDistance(float distance) => GetPosition(DistanceToParameter(distance));

    public Vector3 GetTangentAtDistance(float distance) => GetTangent(DistanceToParameter(distance));

    public SplineFrame GetFrameAtDistance(float distance) => GetFrame(DistanceToParameter(distance));

    // ---- Projection -------------------------------------------------------------------------------------------

    /// <summary>The point on the curve closest to <paramref name="point"/>. Needs at least two control points.</summary>
    public SplineProjection Project(Vector3 point)
    {
        if (SegmentCount == 0) throw new InvalidOperationException("A spline needs at least two points to project onto.");
        EnsureTable();

        var best = 0;
        var bestDistance = float.MaxValue;
        for (var k = 0; k + 1 < _positions.Length; k++)
        {
            var edge = _positions[k + 1] - _positions[k];
            var length2 = edge.LengthSquared();
            var along = length2 > 0 ? Math.Clamp(Vector3.Dot(point - _positions[k], edge) / length2, 0, 1) : 0;
            var d2 = Vector3.DistanceSquared(point, _positions[k] + edge * along);
            if (d2 < bestDistance) { bestDistance = d2; best = k; }
        }

        // The chord is only an estimate: search the curve between the neighbouring samples.
        var low = Math.Max(best - 1, 0) / (float)SamplesPerSegment;
        var high = Math.Min(best + 2, _positions.Length - 1) / (float)SamplesPerSegment;
        var golden = (MathF.Sqrt(5) - 1) / 2;
        float a = low, b = high;
        for (var i = 0; i < 40; i++)
        {
            var c = b - golden * (b - a);
            var d = a + golden * (b - a);
            if (DistanceSquaredAt(c, point) < DistanceSquaredAt(d, point)) b = d; else a = c;
        }
        var u = Math.Clamp((a + b) / 2, 0, MaxParameter);
        // The golden section can miss a minimum sitting on a bracket end.
        foreach (var edgeU in (ReadOnlySpan<float>)[low, high])
            if (DistanceSquaredAt(edgeU, point) < DistanceSquaredAt(u, point)) u = edgeU;
        var curvePoint = EvaluateClamped(u);
        return new SplineProjection(u, ParameterToDistance(u), curvePoint, Vector3.Distance(point, curvePoint));
    }

    private float DistanceSquaredAt(float u, Vector3 point) => Vector3.DistanceSquared(EvaluateClamped(u), point);

    private Vector3 EvaluateClamped(float u)
    {
        var segment = Math.Min((int)u, SegmentCount - 1);
        return Position(segment, u - segment);
    }

    // ---- Segments ---------------------------------------------------------------------------------------------

    private void Invalidate()
    {
        _cubicsDirty = true;
        _tableDirty = true;
        Version++;
    }

    /// <summary>Resolves a parameter to a segment and a 0..1 position in it. False when there is no curve.</summary>
    private bool Locate(float u, out int segment, out float s)
    {
        var count = SegmentCount;
        segment = 0;
        s = 0;
        if (count == 0) return false;
        u = _closed ? Wrap(u, count) : Math.Clamp(u, 0, count);
        segment = Math.Min((int)u, count - 1);
        s = u - segment;
        EnsureCubics();
        return true;
    }

    private static float Wrap(float value, float period)
    {
        var wrapped = value - MathF.Floor(value / period) * period;
        return wrapped >= period ? 0 : wrapped;
    }

    private Vector3 Position(int segment, float s) => _cubics[segment].Evaluate(s);

    private Vector3 Derivative(int segment, float s)
    {
        EnsureCubics();
        var c = _cubics[segment];
        var r = 1 - s;
        return 3 * (r * r * (c.B - c.A) + 2 * r * s * (c.C - c.B) + s * s * (c.D - c.C));
    }

    private Vector3 Tangent(int segment, float s)
    {
        var d = Derivative(segment, s);
        if (d.LengthSquared() > 1e-12f) return Vector3.Normalize(d);
        // Coincident control points leave no direction here; borrow one from the nearest spot that has it.
        foreach (var nudge in (ReadOnlySpan<float>)[0.02f, -0.02f, 0.1f, -0.1f])
        {
            var d2 = Derivative(segment, Math.Clamp(s + nudge, 0, 1));
            if (d2.LengthSquared() > 1e-12f) return Vector3.Normalize(d2);
        }
        var chord = _cubics[segment].D - _cubics[segment].A;
        return chord.LengthSquared() > 1e-12f ? Vector3.Normalize(chord) : -Vector3.UnitZ;
    }

    private float Attribute(int segment, float s, Func<SplinePoint, float> select)
    {
        var a = select(_points[segment]);
        var b = select(_points[(segment + 1) % _points.Count]);
        return a + (b - a) * s;
    }

    private void EnsureCubics()
    {
        if (!_cubicsDirty) return;
        var count = SegmentCount;
        var n = _points.Count;
        _cubics = new Cubic[count];
        for (var i = 0; i < count; i++)
        {
            var p1 = _points[i];
            var p2 = _points[(i + 1) % n];
            _cubics[i] = _type switch
            {
                SplineType.Linear => new Cubic(p1.Position, p1.Position + (p2.Position - p1.Position) / 3,
                    p1.Position + (p2.Position - p1.Position) * 2 / 3, p2.Position),
                SplineType.Bezier => new Cubic(p1.Position, p1.Position + p1.HandleOut, p2.Position + p2.HandleIn, p2.Position),
                _ => CatmullRom(i),
            };
        }
        _cubicsDirty = false;
    }

    /// <summary>
    /// Centripetal Catmull-Rom (Yuksel, Schaefer, Keyser 2011) as a Bézier segment: knot spacing is the square root of the
    /// chord length, the tangents at both ends come from the non-uniform three-point formula and are scaled to the segment.
    /// Open ends mirror the neighbouring point so the curve leaves the first point along its first chord.
    /// </summary>
    private Cubic CatmullRom(int i)
    {
        var n = _points.Count;
        var p1 = _points[i].Position;
        var p2 = _points[(i + 1) % n].Position;
        Vector3 p0, p3;
        if (_closed)
        {
            p0 = _points[(i + n - 1) % n].Position;
            p3 = _points[(i + 2) % n].Position;
        }
        else
        {
            p0 = i > 0 ? _points[i - 1].Position : 2 * p1 - p2;
            p3 = i + 2 < n ? _points[i + 2].Position : 2 * p2 - p1;
        }

        return CatmullRom(p0, p1, p2, p3);
    }

    internal static Cubic CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3)
    {
        float d0 = Knot(p0, p1), d1 = Knot(p1, p2), d2 = Knot(p2, p3);
        var m1 = (p1 - p0) / d0 - (p2 - p0) / (d0 + d1) + (p2 - p1) / d1;
        var m2 = (p2 - p1) / d1 - (p3 - p1) / (d1 + d2) + (p3 - p2) / d2;
        return new Cubic(p1, p1 + m1 * d1 / 3, p2 - m2 * d1 / 3, p2);
    }

    private static float Knot(Vector3 a, Vector3 b) => MathF.Max(MathF.Sqrt(Vector3.Distance(a, b)), 1e-3f);

    // ---- Arc-length and frame table ---------------------------------------------------------------------------

    private static readonly float[] GaussNodes = [0.5f - MathF.Sqrt(0.6f) / 2, 0.5f, 0.5f + MathF.Sqrt(0.6f) / 2];
    private static readonly float[] GaussWeights = [5f / 18, 8f / 18, 5f / 18];

    /// <summary>Arc length of one segment between local positions <paramref name="s0"/> and <paramref name="s1"/>.</summary>
    private float Integrate(int segment, float s0, float s1)
    {
        var width = s1 - s0;
        var sum = 0f;
        for (var i = 0; i < GaussNodes.Length; i++) sum += GaussWeights[i] * Derivative(segment, s0 + width * GaussNodes[i]).Length();
        return sum * width;
    }

    private void EnsureTable()
    {
        if (!_tableDirty) return;
        EnsureCubics();
        var count = SegmentCount;
        var samples = count == 0 ? 0 : count * SamplesPerSegment + 1;
        _lengths = new float[samples];
        _positions = new Vector3[samples];
        _normals = new Vector3[samples];
        var tangents = new Vector3[samples];

        for (var k = 0; k < samples; k++)
        {
            var segment = Math.Min(k / SamplesPerSegment, count - 1);
            var s = (k - segment * SamplesPerSegment) / (float)SamplesPerSegment;
            _positions[k] = Position(segment, s);
            tangents[k] = Tangent(segment, s);
            if (k > 0)
            {
                var cell = k - 1;
                var owner = cell / SamplesPerSegment;
                var from = (cell - owner * SamplesPerSegment) / (float)SamplesPerSegment;
                _lengths[k] = _lengths[k - 1] + Integrate(owner, from, from + 1f / SamplesPerSegment);
            }
        }

        if (samples > 0) TransportFrames(tangents);
        _tableDirty = false;
    }

    /// <summary>
    /// Rotation-minimising frames by double reflection (Wang, Jüttler, Zheng, Liu 2008): each step reflects the frame
    /// across the chord to the next sample, then across the plane that maps the reflected tangent onto the real one.
    /// A closed curve usually ends rotated against its start; that twist is spread evenly along the curve.
    /// </summary>
    private void TransportFrames(Vector3[] tangents)
    {
        var up = MathF.Abs(tangents[0].Y) > 0.999f ? -Vector3.UnitZ : Vector3.UnitY;
        _normals[0] = Orthogonalize(up, tangents[0], Vector3.UnitX);
        if (_level)
        {
            for (var i = 1; i < _normals.Length; i++)
                _normals[i] = Orthogonalize(MathF.Abs(tangents[i].Y) > 0.999f ? _normals[i - 1] : Vector3.UnitY, tangents[i], _normals[i - 1]);
            return;
        }
        for (var i = 0; i + 1 < _normals.Length; i++)
        {
            var v1 = _positions[i + 1] - _positions[i];
            var c1 = Vector3.Dot(v1, v1);
            var n = _normals[i];
            var t = tangents[i];
            if (c1 > 1e-14f)
            {
                var nL = n - 2 / c1 * Vector3.Dot(v1, n) * v1;
                var tL = t - 2 / c1 * Vector3.Dot(v1, t) * v1;
                var v2 = tangents[i + 1] - tL;
                var c2 = Vector3.Dot(v2, v2);
                n = c2 > 1e-14f ? nL - 2 / c2 * Vector3.Dot(v2, nL) * v2 : nL;
            }
            _normals[i + 1] = Orthogonalize(n, tangents[i + 1], _normals[i]);
        }

        if (!_closed) return;
        var last = _normals.Length - 1;
        var carried = Vector3.Transform(_normals[0], RotationBetween(tangents[0], tangents[last]));
        var twist = SignedAngle(_normals[last], carried, tangents[last]);
        if (MathF.Abs(twist) < 1e-6f) return;
        var total = _lengths[last];
        for (var i = 1; i <= last; i++)
        {
            var share = total > 0 ? _lengths[i] / total : (float)i / last;
            _normals[i] = Vector3.Transform(_normals[i], Quaternion.CreateFromAxisAngle(tangents[i], twist * share));
        }
    }

    private static Vector3 Orthogonalize(Vector3 v, Vector3 axis, Vector3 fallback)
    {
        var flat = v - Vector3.Dot(v, axis) * axis;
        if (flat.LengthSquared() < 1e-10f) flat = fallback - Vector3.Dot(fallback, axis) * axis;
        if (flat.LengthSquared() < 1e-10f) flat = Vector3.Cross(axis, MathF.Abs(axis.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY);
        return Vector3.Normalize(flat);
    }

    private static Quaternion RotationBetween(Vector3 from, Vector3 to)
    {
        var dot = Math.Clamp(Vector3.Dot(from, to), -1, 1);
        if (dot > 0.999999f) return Quaternion.Identity;
        var axis = dot < -0.999999f ? Vector3.Cross(from, MathF.Abs(from.X) < 0.9f ? Vector3.UnitX : Vector3.UnitY) : Vector3.Cross(from, to);
        return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.Acos(dot));
    }

    private static float SignedAngle(Vector3 from, Vector3 to, Vector3 axis) =>
        MathF.Atan2(Vector3.Dot(Vector3.Cross(from, to), axis), Vector3.Dot(from, to));
}
