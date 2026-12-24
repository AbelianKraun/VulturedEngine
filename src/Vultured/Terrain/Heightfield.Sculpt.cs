using System.Numerics;

namespace Vultured;

/// <summary>What an edit moved.</summary>
/// <param name="Rect">The samples that may have changed.</param>
/// <param name="Before">Their heights before it, row-major.</param>
internal sealed record HeightChange(TexelRect Rect, float[] Before)
{
    /// <summary>How far the ground at a world position rose, or zero outside the change.</summary>
    public float Rise(Heightfield field, float x, float z)
    {
        var gx = (x - field.Origin.X) / field.CellSize - Rect.X;
        var gz = (z - field.Origin.Y) / field.CellSize - Rect.Y;
        // The cells around the edited samples lean on their unedited neighbours, whose rise is zero.
        if (!(gx > -1 && gz > -1 && gx < Rect.Width && gz < Rect.Height)) return 0;
        int ix = (int)MathF.Floor(gx), iz = (int)MathF.Floor(gz);
        return float.Lerp(float.Lerp(At(ix, iz), At(ix + 1, iz), gx - ix), float.Lerp(At(ix, iz + 1), At(ix + 1, iz + 1), gx - ix), gz - iz);

        float At(int sx, int sz) => (uint)sx >= (uint)Rect.Width || (uint)sz >= (uint)Rect.Height ? 0
            : field[Rect.X + sx, Rect.Y + sz] - Before[sz * Rect.Width + sx];
    }
}

public sealed partial class Heightfield
{
    /// <summary>The heights without the sculpting; null until the first edit.</summary>
    private float[]? _base;
    private float[]? _rowMin, _rowMax;
    private TerrainSculpt? _sculpt;

    /// <summary>Raised after an edit with what it moved, once for each part of the ground when they lie apart.</summary>
    internal event Action<HeightChange>? HeightsChanged;

    /// <summary>Grows with every edit of the heights.</summary>
    public int HeightsVersion { get; private set; }

    /// <summary>
    /// What the edits so far changed of the heights this field was made with, or null. Setting another one moves only the
    /// ground between the two, which is how undo, a loaded scene and a script's strokes all arrive here.
    /// </summary>
    public TerrainSculpt? Sculpt
    {
        get => _sculpt;
        internal set => Follow(value);
    }

    /// <summary>The samples inside a rectangle of the world, clipped to the field.</summary>
    /// <param name="min">World X and Z of the minimum corner.</param>
    public TexelRect SamplesIn(Vector2 min, Vector2 max)
    {
        var low = Vector2.Clamp((min - Origin) / CellSize, new(-1), new(Samples));
        var high = Vector2.Clamp((max - Origin) / CellSize, new(-1), new(Samples));
        int x0 = (int)MathF.Ceiling(low.X), z0 = (int)MathF.Ceiling(low.Y);
        return new TexelRect(x0, z0, (int)MathF.Floor(high.X) - x0 + 1, (int)MathF.Floor(high.Y) - z0 + 1).Clamp(Samples, Samples);
    }

    /// <summary>The heights of a rectangle of samples, row by row.</summary>
    public float[] ReadHeights(TexelRect samples)
    {
        Check(samples);
        var heights = new float[samples.Width * samples.Height];
        for (var z = 0; z < samples.Height; z++)
            _heights.AsSpan((samples.Y + z) * Samples + samples.X, samples.Width).CopyTo(heights.AsSpan(z * samples.Width));
        return heights;
    }

    /// <summary>
    /// Gives a rectangle of samples new world heights, row by row, kept to a quarter of a millimetre. What is drawn, its shadows
    /// and the physics bodies made from this field follow. In a running scene use <see cref="SceneTerrain.WriteHeights"/>,
    /// which also moves navigation, ground marks and placed objects.
    /// </summary>
    public void WriteHeights(TexelRect samples, ReadOnlySpan<float> heights) => Sculpt = Sculpted(samples, heights);

    /// <summary>Applies one touch of a brush. In a running scene use <see cref="SceneTerrain.Sculpt"/>.</summary>
    public void Apply(TerrainBrush brush) => Sculpt = Sculpted(brush);

    /// <summary>Takes back every edit of the heights.</summary>
    public void ResetHeights() => Sculpt = null;

    /// <summary>The sculpt that has the effect of a brush, without changing the field.</summary>
    internal TerrainSculpt? Sculpted(TerrainBrush brush)
    {
        ArgumentNullException.ThrowIfNull(brush);
        brush.Validate();
        var rect = brush.Reach(this);
        return rect.IsEmpty ? _sculpt : Sculpted(rect, brush.Shape(this, rect));
    }

    /// <summary>The sculpt that gives a rectangle new heights, without changing the field.</summary>
    internal TerrainSculpt? Sculpted(TexelRect samples, ReadOnlySpan<float> heights)
    {
        Check(samples);
        if (heights.Length != samples.Width * samples.Height)
            throw new ArgumentException($"Expected {samples.Width * samples.Height} heights, got {heights.Length}.", nameof(heights));
        foreach (var height in heights)
            if (!(MathF.Abs(height) <= 100_000)) throw new ArgumentOutOfRangeException(nameof(heights), "Heights are -100000 to 100000 metres.");
        const int side = TerrainSculpt.TileSide;
        var ground = _base ?? _heights;
        var sculpt = _sculpt ?? new TerrainSculpt(Samples);
        var changes = new List<(int, int[]?)>();
        for (var tz = samples.Y / side; tz <= (samples.Y + samples.Height - 1) / side; tz++)
        for (var tx = samples.X / side; tx <= (samples.X + samples.Width - 1) / side; tx++)
        {
            var tile = tz * sculpt.TilesPerSide + tx;
            var before = sculpt.Units(tile);
            var units = before.IsEmpty ? new int[side * side] : before.ToArray();
            var changed = false;
            for (var z = Math.Max(tz * side, samples.Y); z < Math.Min((tz + 1) * side, samples.Y + samples.Height); z++)
            for (var x = Math.Max(tx * side, samples.X); x < Math.Min((tx + 1) * side, samples.X + samples.Width); x++)
            {
                var i = z * Samples + x;
                var height = heights[(z - samples.Y) * samples.Width + x - samples.X];
                // Rounding must not move ground that the edit left alone.
                if (height == _heights[i]) continue;
                ref var unit = ref units[(z - tz * side) * side + x - tx * side];
                var next = TerrainSculpt.ToUnits(height - ground[i]);
                changed |= next != unit;
                unit = next;
            }
            if (changed) changes.Add((tile, units));
        }
        return changes.Count == 0 ? _sculpt : sculpt.With(changes);
    }

    private void Check(TexelRect samples)
    {
        if (samples.IsEmpty || samples.Clamp(Samples, Samples) != samples)
            throw new ArgumentOutOfRangeException(nameof(samples), $"The rectangle must lie on the {Samples} by {Samples} samples of the terrain.");
    }

    private void Follow(TerrainSculpt? next)
    {
        if (next?.Samples is { } samples && samples != Samples) next = next.Resample(Samples);
        if (ReferenceEquals(next, _sculpt)) return;
        const int side = TerrainSculpt.TileSide;
        var perSide = (Samples + side - 1) / side;
        var moved = new List<int>();
        var changed = new TexelRegions();
        for (var tile = 0; tile < perSide * perSide; tile++)
        {
            if (TerrainSculpt.Same(_sculpt, next, tile)) continue;
            var was = _sculpt is null ? [] : _sculpt.Units(tile);
            var now = next is null ? [] : next.Units(tile);
            int left = side, top = side, right = -1, bottom = -1;
            for (var i = 0; i < side * side; i++)
            {
                if ((was.IsEmpty ? 0 : was[i]) == (now.IsEmpty ? 0 : now[i])) continue;
                (left, right) = (Math.Min(left, i % side), Math.Max(right, i % side));
                (top, bottom) = (Math.Min(top, i / side), i / side);
            }
            if (right < 0) continue;
            moved.Add(tile);
            changed.Add(new TexelRect(tile % perSide * side + left, tile / perSide * side + top, right - left + 1, bottom - top + 1).Clamp(Samples, Samples));
        }
        if (changed.IsEmpty)
        {
            _sculpt = next;
            return;
        }
        HeightChange[] changes = [.. changed.Take().Select(area => new HeightChange(area, ReadHeights(area)))];
        _base ??= [.. _heights];
        _sculpt = next;
        foreach (var tile in moved)
        {
            var units = next is null ? [] : next.Units(tile);
            var (left, top) = (tile % perSide * side, tile / perSide * side);
            for (var z = top; z < Math.Min(top + side, Samples); z++)
            for (var x = left; x < Math.Min(left + side, Samples); x++)
            {
                var unit = units.IsEmpty ? 0 : units[(z - top) * side + x - left];
                _heights[z * Samples + x] = _base[z * Samples + x] + unit / TerrainSculpt.UnitsPerMetre;
            }
        }
        foreach (var change in changes) Measure(change.Rect);
        HeightsVersion++;
        foreach (var change in changes) HeightsChanged?.Invoke(change);
    }

    /// <summary>Keeps the lowest and highest point exact by looking only at the rows an edit touched.</summary>
    private void Measure(TexelRect area)
    {
        var (first, last) = (area.Y, area.Y + area.Height);
        if (_rowMin is null || _rowMax is null) (_rowMin, _rowMax, first, last) = (new float[Samples], new float[Samples], 0, Samples);
        for (var z = first; z < last; z++)
        {
            var (min, max) = (float.MaxValue, float.MinValue);
            foreach (var height in _heights.AsSpan(z * Samples, Samples)) (min, max) = (MathF.Min(min, height), MathF.Max(max, height));
            (_rowMin[z], _rowMax[z]) = (min, max);
        }
        (MinHeight, MaxHeight) = (_rowMin.Min(), _rowMax.Max());
    }
}
