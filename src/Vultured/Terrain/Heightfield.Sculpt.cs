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
    /// What sculpting the base so far changed of the heights this field was made with, or null. Setting another one moves only the
    /// ground between the two, which is how undo, a loaded scene and a script's strokes all arrive here.
    /// </summary>
    public TerrainSculpt? Sculpt
    {
        get => _sculpt;
        internal set => Compose(value, _edits);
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
    public void WriteHeights(TexelRect samples, ReadOnlySpan<float> heights) => Sculpt = Sculpted(samples, heights, null);

    /// <summary>Applies one touch of a brush. In a running scene use <see cref="SceneTerrain.Sculpt"/>.</summary>
    public void Apply(TerrainBrush brush) => Sculpt = Sculpted(brush);

    /// <summary>Takes back every edit of the heights.</summary>
    public void ResetHeights() => Sculpt = null;

    /// <summary>The sculpt that has the effect of a brush on the base, without changing the field.</summary>
    internal TerrainSculpt? Sculpted(TerrainBrush brush) => Sculpted(brush, null);

    /// <summary>The sculpt that gives a rectangle new heights, without changing the field, which has no edit layers above.</summary>
    internal TerrainSculpt? Sculpted(TexelRect samples, ReadOnlySpan<float> heights)
    {
        Check(samples, heights);
        var wanted = heights.ToArray();
        var changed = (_sculpt ?? new TerrainSculpt(Samples)).Changed(samples, (x, z, unit) =>
        {
            var i = z * Samples + x;
            var height = wanted[(z - samples.Y) * samples.Width + x - samples.X];
            // Rounding must not move ground that the edit left alone.
            return height == _heights[i] ? unit : TerrainSculpt.ToUnits(height - (_base ?? _heights)[i]);
        });
        return _sculpt is null && changed.TileCount == 0 ? null : changed;
    }

    private void Check(TexelRect samples, ReadOnlySpan<float> heights)
    {
        Check(samples);
        if (heights.Length != samples.Width * samples.Height)
            throw new ArgumentException($"Expected {samples.Width * samples.Height} heights, got {heights.Length}.", nameof(heights));
        foreach (var height in heights)
            if (!(MathF.Abs(height) <= 100_000)) throw new ArgumentOutOfRangeException(nameof(heights), "Heights are -100000 to 100000 metres.");
    }

    private void Check(TexelRect samples)
    {
        if (samples.IsEmpty || samples.Clamp(Samples, Samples) != samples)
            throw new ArgumentOutOfRangeException(nameof(samples), $"The rectangle must lie on the {Samples} by {Samples} samples of the terrain.");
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
