using System.Numerics;
using Vultured.Splines;

namespace Vultured;

/// <summary>A prepared node discharge for the renderer.</summary>
public readonly struct ElectricArcInstance
{
    internal ElectricArcInstance(ElectricArcSettings settings, ElectricArcState state)
    {
        Settings = settings;
        State = state;
    }

    internal ElectricArcSettings Settings { get; }
    internal ElectricArcState State { get; }
}

internal sealed class ElectricArcState
{
    internal const int MainSegments = 32;
    internal const int MaxBranches = 8;
    private const int ForkSegments = 8;
    private readonly Vector3[] _noise = new Vector3[MainSegments + 1];
    private readonly (float Chance, float Angle)[] _forks = new (float, float)[MaxBranches];
    private readonly List<ElectricSegment> _segments = new(MainSegments + MaxBranches * ForkSegments);
    private Random? _random;
    private Random? _forkRandom;
    private int _seed;
    private float _remaining;
    private float _flicker;
    private ElectricArcSettings? _previous;
    private (Vector3 Start, Vector3 End) _segment;
    private Matrix4x4 _pathWorld;
    private PathSettings? _pathSettings;
    private SplinePoint[] _pathPoints = [];
    private Spline? _curve;
    private float _length;
    private Vector3 _centroid;

    internal List<ElectricSegment> Segments => _segments;
    internal Vector3 End => _segments[MainSegments - 1].End;
    internal Vector3 Color(ElectricArcSettings settings) => settings.Color * (settings.Intensity * _flicker);
    internal PointLight Light(ElectricArcSettings settings) => new(_centroid, Color(settings) * 4,
        settings.Mode == ElectricArcMode.Path ? Math.Max(settings.LightRange, _length * 0.5f) : settings.LightRange);

    internal static Node? ResolveNode(Node root, string reference) =>
        Guid.TryParse(reference, out var id) ? FindById(root, id) : root.Find(reference);

    private static Node? FindById(Node node, Guid id)
    {
        if (node.Id == id) return node;
        for (var i = 0; i < node.Children.Count; i++)
            if (FindById(node.Children[i], id) is { } found) return found;
        return null;
    }

    internal void Update(Node root, Node owner, ElectricArcSettings settings, float delta)
    {
        var path = settings.Mode == ElectricArcMode.Path;
        var source = path && settings.PathNode is { Length: > 0 } pathRef ? ResolveNode(root, pathRef) : owner;
        var endpoint = !path && settings.EndNode is { Length: > 0 } endRef ? ResolveNode(root, endRef) : null;
        var segment = path ? default : (
            owner.WorldMatrix.Translation,
            endpoint is null ? Vector3.Transform(settings.EndOffset, owner.WorldMatrix)
                : Vector3.Transform(settings.EndNodeOffset, endpoint.WorldMatrix));
        var world = path && source is not null ? source.WorldMatrix : default;
        var pathSettings = path ? source?.Components?.Path : null;
        var pathChanged = !ReferenceEquals(_pathSettings, pathSettings)
            || pathSettings is not null && !pathSettings.Points.AsSpan().SequenceEqual(_pathPoints);
        if (pathChanged)
        {
            _pathSettings = pathSettings;
            _pathPoints = pathSettings?.Points.ToArray() ?? [];
            _curve = pathSettings is null ? null : ScenePaths.Curve(pathSettings);
        }

        if (_random is null || _seed != settings.Seed)
        {
            _seed = settings.Seed;
            _random = new Random(_seed);
            _forkRandom = new Random(unchecked(_seed * 397 ^ 0x4a92));
            _remaining = 0;
        }
        if (_previous is { } previous && previous.RefreshSeconds != settings.RefreshSeconds)
            _remaining = Math.Min(_remaining, RefreshInterval(settings));
        _remaining -= delta;
        var refresh = _remaining <= 0;
        if (!refresh && _previous == settings && !pathChanged && _segment == segment && _pathWorld == world) return;
        _previous = settings;
        _segment = segment;
        _pathWorld = world;
        _segments.Clear();

        Span<Vector3> anchors = stackalloc Vector3[MainSegments + 1];
        Span<Vector3> tangents = stackalloc Vector3[MainSegments + 1];
        if (path)
        {
            if (_curve is not { SegmentCount: > 0 } curve || !SamplePath(curve, world, settings, anchors, tangents))
                return;
        }
        else
        {
            var axis = segment.Item2 - segment.Item1;
            var length = axis.Length();
            if (!(length >= 0.0001f) || !float.IsFinite(length)) return;
            for (var i = 0; i <= MainSegments; i++) anchors[i] = segment.Item1 + axis * (i / (float)MainSegments);
            anchors[^1] = segment.Item2;
            tangents.Fill(axis / length);
        }

        _length = 0;
        _centroid = Vector3.Zero;
        for (var i = 1; i < anchors.Length; i++)
        {
            var length = Vector3.Distance(anchors[i - 1], anchors[i]);
            _length += length;
            _centroid += (anchors[i - 1] + anchors[i]) * (length * 0.5f);
        }
        if (!(_length >= 0.0001f) || !float.IsFinite(_length)) return;
        _centroid = path ? _centroid / _length : (anchors[0] + anchors[^1]) * 0.5f;
        if (refresh)
        {
            _remaining = RefreshInterval(settings);
            _flicker = float.Lerp(0.35f, 1, _random.NextSingle());
            ElectricGeometry.Subdivide(_noise, Vector3.Zero, Vector3.UnitZ, 1, -Vector3.UnitX, -Vector3.UnitY, _random);
            for (var i = 0; i < _forks.Length; i++)
                _forks[i] = (_forkRandom!.NextSingle(), _forkRandom.NextSingle() * MathF.Tau);
        }

        var amplitude = float.IsFinite(settings.Jaggedness) ? Math.Max(0, settings.Jaggedness) * _length : 0;
        var width = Math.Max(0, settings.Width);
        var count = Math.Clamp(settings.BranchCount, 0, MaxBranches);
        Span<bool> forks = stackalloc bool[MainSegments + 1];
        forks.Clear();
        for (var branch = 0; branch < count; branch++)
            forks[ForkIndex(branch, count)] = _forks[branch].Chance < settings.BranchProbability;

        var last = anchors[0];
        for (var i = 1; i <= MainSegments; i++)
        {
            var point = anchors[i];
            if (i < MainSegments && !forks[i])
            {
                var right = ElectricGeometry.Perpendicular(tangents[i]);
                var up = Vector3.Cross(tangents[i], right);
                var noise = new Vector2(_noise[i].X, _noise[i].Y);
                var magnitude = noise.Length();
                point += (right * noise.X + up * noise.Y) * (amplitude / Math.Max(1, magnitude));
            }
            _segments.Add(new(last, point, width * float.Lerp(1, 0.48f, i / (float)anchors.Length)));
            last = point;
        }
        for (var branch = 0; branch < count; branch++)
        {
            var i = ForkIndex(branch, count);
            if (!forks[i]) continue;
            var tangent = tangents[i];
            var right = ElectricGeometry.Perpendicular(tangent);
            var (sin, cos) = MathF.SinCos(_forks[branch].Angle);
            var side = right * cos + Vector3.Cross(tangent, right) * sin;
            var tip = tangent * (_length * 0.14f) + side * Math.Max(_length * 0.06f, amplitude);
            var forkStart = anchors[i];
            for (var j = 1; j <= ForkSegments; j++)
            {
                var t = j / (float)ForkSegments;
                var zigzag = (j % 2 == 0 ? 0 : amplitude * 0.22f) * (1 - t);
                var point = anchors[i] + tip * t + right * zigzag;
                _segments.Add(new(forkStart, point, width * 0.48f * float.Lerp(1, 0.48f, t)));
                forkStart = point;
            }
        }
    }

    private static float RefreshInterval(ElectricArcSettings settings) => float.IsFinite(settings.RefreshSeconds)
        ? Math.Max(0.01f, settings.RefreshSeconds) : 0.075f;

    private static int ForkIndex(int branch, int count) => (branch + 1) * MainSegments / (count + 1);

    private static bool SamplePath(Spline curve, Matrix4x4 world, ElectricArcSettings settings,
        Span<Vector3> anchors, Span<Vector3> tangents)
    {
        var from = Math.Clamp(settings.PathStart, 0, 1);
        var to = Math.Clamp(settings.PathEnd, 0, 1);
        var length = curve.Length;
        if (!(to > from) || !(length > 0)) return false;
        for (var i = 0; i <= MainSegments; i++)
        {
            var u = curve.DistanceToParameter(length * float.Lerp(from, to, i / (float)MainSegments));
            anchors[i] = Vector3.Transform(curve.GetPosition(u), world);
            var tangent = Vector3.TransformNormal(curve.GetTangent(u), world);
            tangents[i] = tangent.LengthSquared() > 1e-12f ? Vector3.Normalize(tangent) : Vector3.UnitY;
        }
        return true;
    }
}

public sealed partial class Scene
{
    /// <summary>Returns the current geometry count, including branches. Sparks and renderer budgets are view-dependent.</summary>
    public int GetElectricArcSegmentCount(Node node)
    {
        for (Node? ancestor = node; ancestor is not null && ancestor.Visible; ancestor = ancestor.Parent)
            if (ancestor == Root)
                return PrepareElectricArc(node, 0)?.State.Segments.Count ?? 0;
        return 0;
    }

    internal void CollectElectricArcs(List<ElectricArcInstance> destination, float delta) =>
        CollectElectricArcs(Root, destination, delta);

    private void CollectElectricArcs(Node node, List<ElectricArcInstance> destination, float delta)
    {
        if (!node.Visible) return;
        if (PrepareElectricArc(node, delta) is { } arc) destination.Add(arc);
        for (var i = 0; i < node.Children.Count; i++) CollectElectricArcs(node.Children[i], destination, delta);
    }

    internal ElectricArcInstance? PrepareElectricArc(Node node, float delta)
    {
        if (node.ElectricArc is not { } settings)
        {
            node.ArcState = null;
            return null;
        }
        var state = node.ArcState ??= new ElectricArcState();
        state.Update(Root, node, settings, delta);
        return new ElectricArcInstance(settings, state);
    }
}

internal readonly record struct ElectricSegment(Vector3 Start, Vector3 End, float Width);

internal static class ElectricGeometry
{
    internal static Vector3 Perpendicular(Vector3 direction) =>
        Vector3.Normalize(Vector3.Cross(direction, Math.Abs(direction.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));

    public static void Build(List<ElectricSegment> segments, Vector3 start, Vector3 end, Random random,
        float displacement, float width, bool branches)
    {
        segments.Clear();
        var axis = end - start;
        if (!(axis.LengthSquared() > 1e-8f)) return;
        var direction = Vector3.Normalize(axis);
        var right = Perpendicular(direction);
        var up = Vector3.Cross(direction, right);
        Span<Vector3> points = stackalloc Vector3[33];
        Subdivide(points, start, end, displacement, right, up, random);
        Append(segments, points, width);

        if (!branches) return;
        Span<Vector3> fork = stackalloc Vector3[9];
        for (var index = 5; index <= 25; index += 5)
        {
            var side = (index % 2 == 0 ? 1f : -1f) * float.Lerp(0.55f, 1.25f, random.NextSingle());
            var tip = points[index] + axis * 0.19f + right * displacement * side + up * displacement * (random.NextSingle() - 0.5f);
            Subdivide(fork, points[index], tip, displacement * 0.27f, right, up, random);
            Append(segments, fork, width * 0.48f);
        }
    }

    internal static void Subdivide(Span<Vector3> points, Vector3 start, Vector3 end, float displacement,
        Vector3 right, Vector3 up, Random random)
    {
        points[0] = start;
        points[^1] = end;
        for (var stride = points.Length - 1; stride > 1; stride /= 2, displacement *= 0.56f)
        for (var i = 0; i + stride < points.Length; i += stride)
        {
            var jitter = right * (2 * random.NextSingle() - 1) + up * (2 * random.NextSingle() - 1);
            points[i + stride / 2] = (points[i] + points[i + stride]) * 0.5f + jitter * displacement;
        }
    }

    private static void Append(List<ElectricSegment> segments, ReadOnlySpan<Vector3> points, float width)
    {
        for (var i = 1; i < points.Length; i++)
            segments.Add(new ElectricSegment(points[i - 1], points[i], width * float.Lerp(1, 0.48f, (float)i / points.Length)));
    }
}
