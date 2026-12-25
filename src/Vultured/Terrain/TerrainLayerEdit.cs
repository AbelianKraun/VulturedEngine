using System.Numerics;
using System.Runtime.InteropServices;
using Vultured.Splines;

namespace Vultured;

/// <summary>
/// A <see cref="TerrainEditLayer"/> with everything it refers to looked up, ready to be composed. It never changes: another
/// one takes its place, and <see cref="AddDifference"/> says which ground lies between the two.
/// </summary>
internal abstract class TerrainLayerEdit(TerrainEditLayer layer)
{
    public TerrainEditLayer Layer { get; } = layer;
    protected float Opacity => Layer.Opacity;

    /// <summary>Whether it moves the ground, and whether it paints or clears.</summary>
    public abstract bool Shapes { get; }
    public virtual bool Covers => false;

    /// <summary>Adds the samples whose heights and whose cover the edit can change.</summary>
    public abstract void AddReach(Heightfield field, TexelRegions heights, TexelRegions cover);

    /// <summary>Adds the samples that come out differently with this in place of an earlier state of the same layer.</summary>
    public virtual void AddDifference(TerrainLayerEdit before, Heightfield field, TexelRegions heights, TexelRegions cover)
    {
        before.AddReach(field, heights, cover);
        AddReach(field, heights, cover);
    }

    /// <summary>Works the edit into the heights of a rectangle of samples, row by row.</summary>
    public abstract void Shape(Heightfield field, TexelRect rect, Span<float> heights);

    public virtual void Paint(SplatMap splat, TexelRect texels) { }

    /// <summary>Marks the cells of a rectangle, row by row, where nothing grows.</summary>
    public virtual void Clear(Heightfield field, TexelRect cells, Span<bool> bare) { }

    /// <summary>What becomes of a height below where the layer has <paramref name="value"/> with a share of its effect.</summary>
    protected float Blend(float below, float value, float weight) => Layer.Blend switch
    {
        TerrainLayerBlend.Add => below + weight * value,
        TerrainLayerBlend.Max => float.Lerp(below, MathF.Max(below, value), weight),
        TerrainLayerBlend.Min => float.Lerp(below, MathF.Min(below, value), weight),
        _ => float.Lerp(below, value, weight),
    };

    protected static float Smooth(float t) => t * t * (3 - 2 * t);
}

/// <summary>A layer sculpted and painted by hand.</summary>
internal sealed class SculptEdit(TerrainEditLayer layer, TerrainSculpt? sculpt) : TerrainLayerEdit(layer)
{
    public TerrainSculpt? Sculpt { get; } = sculpt;
    private ReadOnlySpan<LandscapeBrush> Strokes => Layer.Brushes;

    public override bool Shapes => Sculpt is not null;
    public override bool Covers => Layer.Brushes is { Length: > 0 };

    public override void AddReach(Heightfield field, TexelRegions heights, TexelRegions cover)
    {
        const int side = TerrainSculpt.TileSide;
        if (Sculpt is not null)
            foreach (var tile in Sculpt.Touched)
                heights.Add(new TexelRect(tile % Sculpt.TilesPerSide * side, tile / Sculpt.TilesPerSide * side, side, side).Clamp(field.Samples, field.Samples));
        foreach (var stroke in Strokes) cover.Add(ReachOf(field, stroke));
    }

    public override void AddDifference(TerrainLayerEdit before, Heightfield field, TexelRegions heights, TexelRegions cover)
    {
        if (before is not SculptEdit other || (other.Opacity, other.Layer.Blend) != (Opacity, Layer.Blend))
        {
            base.AddDifference(before, field, heights, cover);
            return;
        }
        TerrainSculpt.AddDifference(other.Sculpt, Sculpt, field.Samples, heights);
        var same = Strokes.CommonPrefixLength(other.Strokes);
        foreach (var stroke in Strokes[same..]) cover.Add(ReachOf(field, stroke));
        foreach (var stroke in other.Strokes[same..]) cover.Add(ReachOf(field, stroke));
    }

    private static TexelRect ReachOf(Heightfield field, LandscapeBrush stroke) =>
        field.SamplesIn(stroke.Center - new Vector2(stroke.Radius + field.CellSize), stroke.Center + new Vector2(stroke.Radius + field.CellSize));

    public override void Shape(Heightfield field, TexelRect rect, Span<float> heights)
    {
        if (Sculpt is null) return;
        const int side = TerrainSculpt.TileSide;
        for (var tz = rect.Y / side; tz <= (rect.Y + rect.Height - 1) / side; tz++)
        for (var tx = rect.X / side; tx <= (rect.X + rect.Width - 1) / side; tx++)
        {
            var units = Sculpt.Units(tz * Sculpt.TilesPerSide + tx);
            if (units.IsEmpty) continue;
            for (var z = Math.Max(tz * side, rect.Y); z < Math.Min((tz + 1) * side, rect.Y + rect.Height); z++)
            for (var x = Math.Max(tx * side, rect.X); x < Math.Min((tx + 1) * side, rect.X + rect.Width); x++)
            {
                var unit = units[(z - tz * side) * side + x - tx * side];
                if (unit == 0) continue;
                ref var height = ref heights[(z - rect.Y) * rect.Width + x - rect.X];
                var offset = unit / TerrainSculpt.UnitsPerMetre;
                height = Blend(height, Layer.Blend == TerrainLayerBlend.Add ? offset : field.Unsculpted(x, z) + offset, Opacity);
            }
        }
    }

    public override void Paint(SplatMap splat, TexelRect texels)
    {
        foreach (var stroke in Strokes) splat.Paint(stroke with { Strength = stroke.Strength * Opacity }, texels);
    }

    /// <summary>What the layer has to hold at a sample for the ground to come out at a height.</summary>
    /// <param name="below">The ground without this layer.</param>
    public int UnitsFor(Heightfield field, int x, int z, int unit, float now, float wanted, float below) => Layer.Blend == TerrainLayerBlend.Add
        ? TerrainSculpt.ToUnits(unit / TerrainSculpt.UnitsPerMetre + (wanted - now) / Opacity)
        // Zero would mean that the layer has nothing here.
        : TerrainSculpt.ToUnits(below + (wanted - below) / Opacity - field.Unsculpted(x, z)) is not 0 and var units ? units : 1;
}

/// <summary>A layer that has a height and a share of the effect at each place in a circle or square: noise and stamps.</summary>
internal sealed class ReliefEdit(TerrainEditLayer layer, TerrainStamp? stamp) : TerrainLayerEdit(layer)
{
    public override bool Shapes => true;

    public override void AddReach(Heightfield field, TexelRegions heights, TexelRegions cover)
    {
        if (Layer.Stamp is { } stamp) Around(stamp.Center, stamp.Size * 0.5f * MathF.Sqrt(2));
        else if (Layer.Noise!.Radius is { } radius) Around(Layer.Noise.Center, radius);
        else heights.Add(new(0, 0, field.Samples, field.Samples));

        void Around(Vector2 center, float reach) => heights.Add(field.SamplesIn(center - new Vector2(reach), center + new Vector2(reach)));
    }

    public override void AddDifference(TerrainLayerEdit before, Heightfield field, TexelRegions heights, TexelRegions cover)
    {
        if (before is ReliefEdit other && (other.Layer.Noise, other.Layer.Stamp, other.Opacity, other.Layer.Blend) == (Layer.Noise, Layer.Stamp, Opacity, Layer.Blend)) return;
        base.AddDifference(before, field, heights, cover);
    }

    public override void Shape(Heightfield field, TexelRect rect, Span<float> heights)
    {
        for (var z = 0; z < rect.Height; z++)
        for (var x = 0; x < rect.Width; x++)
        {
            var (value, weight) = At(field.Origin + new Vector2(rect.X + x, rect.Y + z) * field.CellSize);
            if (weight <= 0) continue;
            ref var height = ref heights[z * rect.Width + x];
            height = Blend(height, value, weight * Opacity);
        }
    }

    private (float Value, float Weight) At(Vector2 world)
    {
        if (Layer.Noise is { } noise)
        {
            var share = noise.Radius is { } radius ? Fade(Vector2.Distance(world, noise.Center) / radius, noise.Falloff) : 1;
            return share <= 0 ? default : ((Layer.Blend == TerrainLayerBlend.Add ? 0 : noise.Level) + noise.Amount * HeightmapGenerator.Hills(world, noise.Scale, noise.Seed), share);
        }
        var placed = Layer.Stamp!;
        var (sin, cos) = MathF.SinCos(placed.RotationDegrees * (MathF.PI / 180));
        var offset = (world - placed.Center) / (placed.Size * 0.5f);
        offset = new(offset.X * cos + offset.Y * sin, offset.Y * cos - offset.X * sin);
        var weight = Fade(MathF.Max(MathF.Abs(offset.X), MathF.Abs(offset.Y)), placed.Falloff);
        return weight <= 0 ? default
            : ((Layer.Blend == TerrainLayerBlend.Add ? 0 : placed.Level) + placed.Height * stamp!.Sample(offset.X * 0.5f + 0.5f, offset.Y * 0.5f + 0.5f), weight);

        static float Fade(float distance, float falloff) => distance >= 1 ? 0 : distance <= 1 - falloff ? 1 : Smooth((1 - distance) / falloff);
    }
}

/// <summary>
/// A road or a river. The curve becomes a line of stations whose places depend only on the control points around them, so
/// that moving one point leaves the stations of the far segments exactly as they were and only the ground beside the others
/// is composed again.
/// </summary>
internal sealed class SplineEdit : TerrainLayerEdit
{
    /// <summary>A place on the line: world position, half the width of the path, and rise per metre to the right.</summary>
    private readonly record struct Station(Vector3 Position, float Half, float Tilt);

    private const int MostPerSegment = 256;
    private readonly Station[] _stations;
    private readonly TerrainSpline _spline;
    /// <summary>Distance beyond the path that stays level. The cells under its edge have to be level as a whole.</summary>
    private readonly float _shoulder;

    public SplineEdit(TerrainEditLayer layer, PathSettings path, in Matrix4x4 world, float cellSize) : base(layer)
    {
        _spline = layer.Spline!;
        _shoulder = _spline.Kind == TerrainSplineKind.Road ? MathF.Max(_spline.Shoulder, cellSize * 1.5f) : _spline.Shoulder;
        var curve = ScenePaths.Curve(path);
        var stretch = (world.GetRow(0).AsVector3().Length() + world.GetRow(2).AsVector3().Length()) * 0.5f;
        var stations = new List<Station>();
        for (var segment = 0; segment < curve.SegmentCount; segment++)
        {
            var steps = (int)Math.Clamp(MathF.Ceiling(curve.SegmentReach(segment) * stretch / MathF.Max(cellSize, 0.25f)), 1, MostPerSegment);
            for (var step = segment == 0 ? 0 : 1; step <= steps; step++)
            {
                // The end of a segment is the start of the next, wherever the rounding of the parameter would put it.
                var u = step == steps ? segment + 1 : segment + (float)step / steps;
                if (step == steps && curve.Closed && segment == curve.SegmentCount - 1) u = 0;
                var tilt = _spline.Kind == TerrainSplineKind.Road ? -MathF.Tan(Math.Clamp(curve.GetRoll(u), -1.2f, 1.2f)) : 0;
                stations.Add(new(Vector3.Transform(curve.GetPosition(u), world), path.Width * 0.5f * curve.GetScale(u) * stretch, tilt));
            }
        }
        _stations = [.. stations];
    }

    public override bool Shapes => true;
    public override bool Covers => _spline is { Layer: not null } or { ClearFoliage: true };

    private float Margin => MathF.Max(_shoulder + _spline.Falloff, MathF.Max(_spline.Layer is null ? 0 : _spline.PaintMargin + PaintFade, _spline.ClearFoliage ? _spline.ClearMargin : 0));
    private float PaintFade => MathF.Max(0.5f, _spline.PaintMargin * 0.5f);

    public override void AddReach(Heightfield field, TexelRegions heights, TexelRegions cover) => AddReach(field, 0, _stations.Length - 1, heights, cover);

    /// <summary>Adds the ground beside the line from one station to another, in pieces so that a bend does not take in all that it goes around.</summary>
    private void AddReach(Heightfield field, int first, int last, TexelRegions heights, TexelRegions cover)
    {
        const int piece = 24;
        for (var from = first; from == first || from < last; from += piece)
        {
            var (min, max, half) = (new Vector2(float.MaxValue), new Vector2(float.MinValue), 0f);
            for (var i = from; i <= Math.Min(from + piece, last); i++)
            {
                var place = Flat(_stations[i].Position);
                (min, max, half) = (Vector2.Min(min, place), Vector2.Max(max, place), MathF.Max(half, _stations[i].Half));
            }
            var reach = new Vector2(half + Margin + field.CellSize);
            var samples = field.SamplesIn(min - reach, max + reach);
            heights.Add(samples);
            if (Covers) cover.Add(samples);
        }
    }

    public override void AddDifference(TerrainLayerEdit before, Heightfield field, TexelRegions heights, TexelRegions cover)
    {
        if (before is not SplineEdit other || other._shoulder != _shoulder || (other.Opacity, other.Layer.Blend, other._spline) != (Opacity, Layer.Blend, _spline))
        {
            base.AddDifference(before, field, heights, cover);
            return;
        }
        var was = other._stations.AsSpan();
        var now = _stations.AsSpan();
        var head = was.CommonPrefixLength(now);
        if (head == was.Length && head == now.Length) return;
        var tail = 0;
        while (tail < Math.Min(was.Length, now.Length) - head && was[^(tail + 1)] == now[^(tail + 1)]) tail++;
        // The stretches to the first and the last station that moved changed with them.
        other.AddReach(field, Math.Max(head - 1, 0), Math.Min(was.Length - tail, was.Length - 1), heights, cover);
        AddReach(field, Math.Max(head - 1, 0), Math.Min(now.Length - tail, now.Length - 1), heights, cover);
    }

    /// <summary>What lies nearest on the line to each point of a grid: how far beyond the edge of the path, and the path there.</summary>
    /// <param name="Beyond">Metres from the edge, negative on the path.</param>
    private readonly record struct Nearest(float Beyond, float Half, float Height);

    /// <param name="origin">World X and Z of the grid's point (0, 0).</param>
    private Nearest[] Find(Vector2 origin, float step, TexelRect rect, float margin)
    {
        var nearest = new Nearest[rect.Width * rect.Height];
        Array.Fill(nearest, new(float.MaxValue, 0, 0));
        for (var i = 0; i + 1 < _stations.Length; i++)
        {
            var (a, b) = (_stations[i], _stations[i + 1]);
            var (from, to) = (Flat(a.Position), Flat(b.Position));
            var reach = new Vector2(MathF.Max(a.Half, b.Half) + margin);
            var low = (Vector2.Min(from, to) - reach - origin) / step;
            var high = (Vector2.Max(from, to) + reach - origin) / step;
            int x0 = Math.Max((int)MathF.Ceiling(low.X), rect.X), x1 = Math.Min((int)MathF.Floor(high.X), rect.X + rect.Width - 1);
            int z0 = Math.Max((int)MathF.Ceiling(low.Y), rect.Y), z1 = Math.Min((int)MathF.Floor(high.Y), rect.Y + rect.Height - 1);
            var along = to - from;
            var squared = along.LengthSquared();
            var right = squared > 1e-12f ? new Vector2(-along.Y, along.X) / MathF.Sqrt(squared) : Vector2.Zero;
            for (var z = z0; z <= z1; z++)
            for (var x = x0; x <= x1; x++)
            {
                var offset = origin + new Vector2(x, z) * step - from;
                var t = squared > 1e-12f ? Math.Clamp(Vector2.Dot(offset, along) / squared, 0, 1) : 0;
                var half = float.Lerp(a.Half, b.Half, t);
                var beyond = (offset - along * t).Length() - half;
                ref var best = ref nearest[(z - rect.Y) * rect.Width + x - rect.X];
                if (beyond >= best.Beyond || beyond > margin) continue;
                // The roll tilts the path and its shoulders; further out the ground goes on level.
                var aside = Math.Clamp(Vector2.Dot(offset, right), -half - _shoulder, half + _shoulder);
                best = new(beyond, half, float.Lerp(a.Position.Y, b.Position.Y, t) + aside * float.Lerp(a.Tilt, b.Tilt, t));
            }
        }
        return nearest;
    }

    public override void Shape(Heightfield field, TexelRect rect, Span<float> heights)
    {
        var margin = _shoulder + _spline.Falloff;
        var nearest = Find(field.Origin, field.CellSize, rect, margin);
        for (var i = 0; i < nearest.Length; i++)
        {
            var (beyond, half, height) = nearest[i];
            if (beyond > margin) continue;
            var weight = beyond <= _shoulder ? 1 : 1 - Smooth((beyond - _shoulder) / _spline.Falloff);
            if (weight <= 0) continue;
            var value = _spline.Kind == TerrainSplineKind.Road ? -_spline.Depth : Bed(beyond, half);
            heights[i] = Blend(heights[i], Layer.Blend == TerrainLayerBlend.Add ? value : height + value, weight * Opacity);
        }
    }

    /// <summary>A river's cross-section over the water level: a round bed that comes up through the water inside the path's edge, then the bank.</summary>
    private float Bed(float beyond, float half)
    {
        const float rim = 0.12f;
        if (beyond >= 0) return _shoulder > 0 ? float.Lerp(rim * _spline.Bank, _spline.Bank, Smooth(MathF.Min(beyond / _shoulder, 1))) : _spline.Bank;
        var t = half > 0 ? 1 + beyond / half : 1;
        return -_spline.Depth + (_spline.Depth + rim * _spline.Bank) * t * t;
    }

    public override void Paint(SplatMap splat, TexelRect texels)
    {
        if (_spline.Layer is not { } layer || layer >= splat.LayerCount) return;
        var step = splat.WorldSize / splat.Resolution;
        var nearest = Find(splat.Origin + new Vector2(step * 0.5f), step, texels, _spline.PaintMargin + PaintFade);
        var amounts = new float[nearest.Length];
        for (var i = 0; i < amounts.Length; i++)
            amounts[i] = nearest[i].Beyond is var beyond && beyond <= _spline.PaintMargin ? _spline.Strength * Opacity
                : beyond < _spline.PaintMargin + PaintFade ? _spline.Strength * Opacity * (1 - Smooth((beyond - _spline.PaintMargin) / PaintFade)) : 0;
        splat.Paint(layer, texels, amounts);
    }

    public override void Clear(Heightfield field, TexelRect cells, Span<bool> bare)
    {
        if (!_spline.ClearFoliage) return;
        var nearest = Find(field.Origin + new Vector2(field.CellSize * 0.5f), field.CellSize, cells, _spline.ClearMargin);
        for (var i = 0; i < nearest.Length; i++) bare[i] |= nearest[i].Beyond <= _spline.ClearMargin;
    }

    private static Vector2 Flat(Vector3 point) => new(point.X, point.Z);
}

/// <summary>
/// Looks up what the edit layers of a terrain refer to. A layer that is as it was keeps its <see cref="TerrainLayerEdit"/>, so
/// that asking every frame whether a spline moved costs a comparison for each.
/// </summary>
internal sealed class TerrainEditStack
{
    private sealed class Entry
    {
        public required TerrainEditLayer Layer { get; init; }
        public Node? Node { get; set; }
        public PathSettings? Path { get; set; }
        public Matrix4x4 World { get; set; }
        public TerrainLayerEdit? Edit { get; set; }
        /// <summary><see cref="Vultured.Node.Edits"/> when the spline's node was not found.</summary>
        public long? MissedAt { get; set; }
    }

    private readonly Dictionary<Guid, Entry> _entries = [];
    private readonly HashSet<string> _warned = [];
    private TerrainLayerEdit[] _edits = [];
    private readonly List<TerrainLayerEdit> _next = [];

    public TerrainLayerEdit[] Resolve(IReadOnlyList<TerrainEditLayer>? layers, Scene? scene, Heightfield field, Func<string, TerrainStamp>? readStamp)
    {
        if (layers is not { Count: > 0 })
        {
            _entries.Clear();
            return _edits.Length == 0 ? _edits : _edits = [];
        }
        var edits = _next;
        edits.Clear();
        for (var index = 0; index < layers.Count; index++)
        {
            var layer = layers[index];
            _entries.TryGetValue(layer.Id, out var entry);
            var known = ReferenceEquals(entry?.Layer, layer);
            if (!known) _entries[layer.Id] = entry = new() { Layer = layer, Node = entry?.Node };
            if (layer is not { Enabled: true, Opacity: > 0 }) continue;
            if (layer.Spline is { } spline) FollowSpline(entry!, spline, scene, field.CellSize);
            else if (!known) entry!.Edit = Create(layer, field, readStamp);
            if (entry!.Edit is { } edit) edits.Add(edit);
        }
        if (_entries.Count > layers.Count)
            foreach (var gone in _entries.Keys.Except(layers.Select(layer => layer.Id)).ToArray()) _entries.Remove(gone);
        return CollectionsMarshal.AsSpan(edits).SequenceEqual(_edits) ? _edits : _edits = [.. edits];
    }

    private TerrainLayerEdit? Create(TerrainEditLayer layer, Heightfield field, Func<string, TerrainStamp>? readStamp)
    {
        if (layer.Noise is not null) return new ReliefEdit(layer, null);
        if (layer.Stamp is not { } stamp) return new SculptEdit(layer, layer.Sculpt is { } sculpt && sculpt.Samples != field.Samples ? sculpt.Resample(field.Samples) : layer.Sculpt);
        try
        {
            return new ReliefEdit(layer, (readStamp ?? throw new IOException("there is no project to load it from"))(stamp.Image));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
        {
            if (_warned.Add(stamp.Image)) Log.Warning($"The terrain layer '{layer.Name}' cannot load '{stamp.Image}': {error.Message}");
            return null;
        }
    }

    private static void FollowSpline(Entry entry, TerrainSpline spline, Scene? scene, float cellSize)
    {
        if (entry.Node is not { } node || node.Id != spline.Node || !IsIn(scene, node))
        {
            if (entry.MissedAt == Node.Edits && entry.Node is null) return;
            entry.Node = node = Find(scene, spline.Node);
            entry.MissedAt = node is null ? Node.Edits : null;
        }
        if (node?.Components?.Path is not { Points.Length: >= 2 } path)
        {
            (entry.Path, entry.Edit) = (null, null);
            return;
        }
        var world = node.WorldMatrix;
        if (entry.Edit is not null && ReferenceEquals(entry.Path, path) && entry.World == world) return;
        (entry.Path, entry.World, entry.Edit) = (path, world, new SplineEdit(entry.Layer, path, world, cellSize));
    }

    // Apart, so that a frame in which nothing moved makes no closure.
    private static Node? Find(Scene? scene, Guid id) => scene is null ? null : Scene.AuthoredNodes(scene.Root).FirstOrDefault(node => node.Id == id);

    private static bool IsIn(Scene? scene, Node node)
    {
        while (node.Parent is { } parent) node = parent;
        return ReferenceEquals(node, scene?.Root);
    }
}
