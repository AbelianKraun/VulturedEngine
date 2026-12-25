using System.Diagnostics;
using System.Numerics;

namespace Vultured;

/// <summary>What the last change of a terrain's heights or edit layers composed again.</summary>
/// <param name="Samples">Samples of the heightfield that were computed again, out of all <see cref="Heightfield.Samples"/> squared.</param>
/// <param name="Milliseconds">How long it took, with the collision, layers and plants that followed it.</param>
public readonly record struct TerrainComposition(int Samples, double Milliseconds);

public sealed partial class Heightfield
{
    private readonly TerrainEditStack _stack = new();
    private TerrainLayerEdit[] _edits = [];
    /// <summary>This field without its upper layers, for sculpting the lower ones.</summary>
    private readonly Heightfield?[] _views = new Heightfield?[2];
    private bool[] _bare = [];

    /// <summary>The edit layers that take part, from the first to the last.</summary>
    internal ReadOnlySpan<TerrainLayerEdit> Edits => _edits;

    /// <summary>Raised before <see cref="HeightsChanged"/> with the samples around which edit layers paint or clear differently.</summary>
    internal event Action<TexelRect>? CoverChanged;

    /// <summary>What the last change composed again.</summary>
    public TerrainComposition LastComposition { get; private set; }

    /// <summary>Grows when <see cref="IsBare(int, int)"/> changes somewhere.</summary>
    internal int BareVersion { get; private set; }
    internal bool HasBare { get; private set; }

    /// <summary>Whether an edit layer keeps a cell clear of grass, plants and placed objects.</summary>
    internal bool IsBare(int x, int z) => HasBare && (uint)x < (uint)(Samples - 1) && (uint)z < (uint)(Samples - 1) && _bare[z * (Samples - 1) + x];

    /// <summary>Whether nothing grows at a world position: in a hole, or where an edit layer clears it.</summary>
    internal bool IsBare(float x, float z)
    {
        if (Holes.Contains(x, z)) return true;
        if (!HasBare) return false;
        var cell = (new Vector2(x, z) - Origin) / CellSize;
        return cell.X >= 0 && cell.Y >= 0 && IsBare(Math.Min((int)cell.X, Samples - 2), Math.Min((int)cell.Y, Samples - 2));
    }

    /// <summary>Makes the ground what a sculpt and a stack of layers give, and composes only what changed since the last time.</summary>
    /// <param name="scene">Where the splines are.</param>
    internal void Compose(TerrainSculpt? sculpt, IReadOnlyList<TerrainEditLayer>? layers, Scene? scene, Func<string, TerrainStamp>? readStamp) =>
        Compose(sculpt, _stack.Resolve(layers, scene, this, readStamp));

    internal void Compose(TerrainSculpt? sculpt, TerrainLayerEdit[] edits)
    {
        if (sculpt?.Samples is { } samples && samples != Samples) sculpt = sculpt.Resample(Samples);
        if (ReferenceEquals(sculpt, _sculpt) && ReferenceEquals(edits, _edits)) return;
        var started = Stopwatch.GetTimestamp();
        var (heights, cover) = (new TexelRegions(), new TexelRegions());
        TerrainSculpt.AddDifference(_sculpt, sculpt, Samples, heights);
        AddDifference(_edits, edits, heights, cover);
        var layered = _edits.Length + edits.Length > 0;
        var before = heights.Take().Select(area => new HeightChange(area, ReadHeights(area))).ToArray();
        var covered = cover.Take();
        if (before.Length > 0) _base ??= [.. _heights];
        (_sculpt, _edits) = (sculpt, edits);
        if (before.Length == 0 && covered.Length == 0) return;

        var changes = new List<HeightChange>(before.Length);
        foreach (var change in before)
        {
            var composed = ComposeArea(change.Rect);
            for (var z = 0; z < change.Rect.Height; z++)
                composed.AsSpan(z * change.Rect.Width, change.Rect.Width).CopyTo(_heights.AsSpan((change.Rect.Y + z) * Samples + change.Rect.X));
            // Layers reach further than they change the ground, and may hide what changed below them.
            if ((layered ? Tightened(change, composed) : change) is not { } tight) continue;
            Measure(tight.Rect);
            changes.Add(tight);
        }
        foreach (var area in covered) ClearArea(area);
        HeightsVersion++;
        foreach (var area in covered) CoverChanged?.Invoke(area);
        foreach (var change in changes) HeightsChanged?.Invoke(change);
        LastComposition = new(before.Sum(change => change.Rect.Width * change.Rect.Height), Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }

    private void AddDifference(TerrainLayerEdit[] was, TerrainLayerEdit[] now, TexelRegions heights, TexelRegions cover)
    {
        var head = was.AsSpan().CommonPrefixLength(now);
        var tail = 0;
        while (tail < Math.Min(was.Length, now.Length) - head && was[^(tail + 1)] == now[^(tail + 1)]) tail++;
        var gone = was.AsSpan(head, was.Length - head - tail);
        var come = now.AsSpan(head, now.Length - head - tail);
        var paired = gone.Length == come.Length;
        for (var i = 0; paired && i < gone.Length; i++) paired = gone[i].Layer.Id == come[i].Layer.Id;
        if (paired)
        {
            for (var i = 0; i < come.Length; i++)
                if (!ReferenceEquals(gone[i], come[i])) come[i].AddDifference(gone[i], this, heights, cover);
            return;
        }
        foreach (var edit in gone) edit.AddReach(this, heights, cover);
        foreach (var edit in come) edit.AddReach(this, heights, cover);
    }

    /// <summary>The heights of a rectangle from the base up.</summary>
    private float[] ComposeArea(TexelRect area)
    {
        const int side = TerrainSculpt.TileSide;
        var heights = new float[area.Width * area.Height];
        for (var z = 0; z < area.Height; z++)
            _base.AsSpan((area.Y + z) * Samples + area.X, area.Width).CopyTo(heights.AsSpan(z * area.Width));
        for (var tz = area.Y / side; _sculpt is not null && tz <= (area.Y + area.Height - 1) / side; tz++)
        for (var tx = area.X / side; tx <= (area.X + area.Width - 1) / side; tx++)
        {
            var units = _sculpt.Units(tz * _sculpt.TilesPerSide + tx);
            if (units.IsEmpty) continue;
            for (var z = Math.Max(tz * side, area.Y); z < Math.Min((tz + 1) * side, area.Y + area.Height); z++)
            for (var x = Math.Max(tx * side, area.X); x < Math.Min((tx + 1) * side, area.X + area.Width); x++)
                heights[(z - area.Y) * area.Width + x - area.X] += units[(z - tz * side) * side + x - tx * side] / TerrainSculpt.UnitsPerMetre;
        }
        foreach (var edit in _edits)
            if (edit.Shapes) edit.Shape(this, area, heights);
        return heights;
    }

    /// <summary>The part of a change where the heights did change, or null for none.</summary>
    private static HeightChange? Tightened(HeightChange change, float[] now)
    {
        var (rect, before) = (change.Rect, change.Before);
        int left = rect.Width, top = -1, right = -1, bottom = -1;
        for (var z = 0; z < rect.Height; z++)
        {
            var old = before.AsSpan(z * rect.Width, rect.Width);
            var fresh = now.AsSpan(z * rect.Width, rect.Width);
            var first = old.CommonPrefixLength(fresh);
            if (first == rect.Width) continue;
            var last = rect.Width - 1;
            while (old[last] == fresh[last]) last--;
            (left, right) = (Math.Min(left, first), Math.Max(right, last));
            (top, bottom) = (top < 0 ? z : top, z);
        }
        if (top < 0) return null;
        if (right - left + 1 == rect.Width && bottom - top + 1 == rect.Height) return change;
        var tight = new TexelRect(rect.X + left, rect.Y + top, right - left + 1, bottom - top + 1);
        var kept = new float[tight.Width * tight.Height];
        for (var z = 0; z < tight.Height; z++) before.AsSpan((top + z) * rect.Width + left, tight.Width).CopyTo(kept.AsSpan(z * tight.Width));
        return new(tight, kept);
    }

    private void ClearArea(TexelRect samples)
    {
        var side = Samples - 1;
        var cells = new TexelRect(samples.X - 1, samples.Y - 1, samples.Width + 1, samples.Height + 1).Clamp(side, side);
        var bare = new bool[cells.Width * cells.Height];
        foreach (var edit in _edits) edit.Clear(this, cells, bare);
        if (_bare.Length == 0)
        {
            if (!bare.AsSpan().Contains(true)) return;
            _bare = new bool[side * side];
        }
        var changed = false;
        for (var z = 0; z < cells.Height; z++)
        {
            var now = bare.AsSpan(z * cells.Width, cells.Width);
            var held = _bare.AsSpan((cells.Y + z) * side + cells.X, cells.Width);
            if (now.SequenceEqual(held)) continue;
            changed = true;
            now.CopyTo(held);
        }
        if (!changed) return;
        HasBare = _bare.AsSpan().Contains(true);
        BareVersion++;
    }

    /// <summary>The height of a sample before any edit.</summary>
    internal float Unsculpted(int x, int z) => (_base ?? _heights)[z * Samples + x];

    /// <summary>The ground that the base and the first edits make; this field itself when the rest leaves the heights alone.</summary>
    /// <param name="slot">Which of the two kept views to use.</param>
    private Heightfield Below(int count, int slot)
    {
        var rest = false;
        foreach (var edit in _edits.AsSpan(count)) rest |= edit.Shapes;
        if (!rest) return this;
        var view = _views[slot] ??= new(_base ?? _heights, Samples, CellSize, Origin);
        view.Compose(_sculpt, _edits[..count]);
        return view;
    }

    /// <summary>The ground below the first layer that follows the spline of a node; this field itself for another node.</summary>
    internal Heightfield Under(Guid node) =>
        Array.FindIndex(_edits, edit => edit.Layer.Spline?.Node == node) is >= 0 and var index ? Below(index, 1) : this;

    /// <summary>The field without its edit layers.</summary>
    internal Heightfield Base => Below(0, 0);

    /// <summary>The place in <see cref="Edits"/> of a layer that can be sculpted now.</summary>
    /// <exception cref="InvalidOperationException">The layer computes its ground, or it is off.</exception>
    private int FindSculpted(Guid layer)
    {
        var index = Array.FindIndex(_edits, edit => edit.Layer.Id == layer);
        if (index < 0) throw new InvalidOperationException("The edit layer is turned off or has no opacity. Turn it on to sculpt it.");
        return _edits[index] is SculptEdit ? index
            : throw new InvalidOperationException($"The edit layer '{_edits[index].Layer.Name}' makes its own ground. Select the base or a sculpt layer to sculpt.");
    }

    /// <summary>The sculpt of a layer, or of the base for null, that has the effect of a brush on the ground up to that layer.</summary>
    internal TerrainSculpt? Sculpted(TerrainBrush brush, Guid? layer)
    {
        ArgumentNullException.ThrowIfNull(brush);
        brush.Validate();
        var ground = layer is { } id ? Below(FindSculpted(id) + 1, 0) : Base;
        var rect = brush.Reach(ground);
        return rect.IsEmpty ? Held(layer) : Sculpted(rect, brush.Shape(ground, rect), layer);
    }

    private TerrainSculpt? Held(Guid? layer) => layer is { } id ? ((SculptEdit)_edits[FindSculpted(id)]).Sculpt : _sculpt;

    /// <summary>The sculpt of a layer, or of the base for null, that gives a rectangle new heights before the layers above it.</summary>
    internal TerrainSculpt? Sculpted(TexelRect samples, ReadOnlySpan<float> heights, Guid? layer)
    {
        if (layer is not { } id) return Base.Sculpted(samples, heights);
        Check(samples, heights);
        var index = FindSculpted(id);
        var edit = (SculptEdit)_edits[index];
        var ground = Below(index + 1, 0);
        var below = edit.Layer.Blend == TerrainLayerBlend.Add ? ground : Below(index, 1);
        var wanted = heights.ToArray();
        return (edit.Sculpt ?? new TerrainSculpt(Samples)).Changed(samples, (x, z, unit) =>
        {
            var height = wanted[(z - samples.Y) * samples.Width + x - samples.X];
            return height == ground[x, z] ? unit : edit.UnitsFor(this, x, z, unit, ground[x, z], height, below[x, z]);
        }) is var changed && edit.Sculpt is null && changed.TileCount == 0 ? null : changed;
    }
}
