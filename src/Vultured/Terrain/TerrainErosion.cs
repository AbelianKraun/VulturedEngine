namespace Vultured;

/// <summary>One iteration routes runoff across the whole field, then relaxes unstable slopes.</summary>
/// <param name="Incision">Strength of stream cutting, 0 to 1.</param>
/// <param name="Deposition">Fraction of the load that can settle as flow slows, 0 to 1.</param>
/// <param name="TalusDegrees">Steepest stable slope in degrees, 0 to 90.</param>
/// <param name="ThermalRate">Fraction of unstable material moved per pass, 0 to 1.</param>
public sealed record ErosionSettings(int Iterations = 12, float Incision = 0.35f, float Deposition = 0.35f,
    float TalusDegrees = 38f, float ThermalRate = 0.25f)
{
    public void Validate()
    {
        if (Iterations is < 1 or > 128) throw new ArgumentOutOfRangeException(nameof(Iterations));
        if (Incision is not (>= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(Incision));
        if (Deposition is not (>= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(Deposition));
        if (TalusDegrees is not (>= 0 and <= 90)) throw new ArgumentOutOfRangeException(nameof(TalusDegrees));
        if (ThermalRate is not (>= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(ThermalRate));
    }
}

/// <summary>Deterministic eight-neighbour drainage and thermal erosion on a world-space heightfield.</summary>
public static class TerrainErosion
{
    /// <summary>Returns the reshaped field without modifying its source. Bake large fields before shipping.</summary>
    public static Heightfield Apply(Heightfield field, ErosionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(field);
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();
        if (!float.IsFinite(field.CellSize) || !float.IsFinite(field.MinHeight) || !float.IsFinite(field.MaxHeight))
            throw new ArgumentException("Erosion requires finite heights and cell spacing.", nameof(field));
        if (field.MaxHeight == field.MinHeight || (settings.Incision == 0 && settings.ThermalRate == 0)) return field;
        var side = field.Samples;
        var heights = field.Heights.ToArray();
        var downstream = new int[heights.Length];
        var tributaries = new byte[heights.Length];
        var queue = new int[heights.Length];
        var area = new int[heights.Length];
        var sediment = new float[heights.Length];
        var delta = new float[heights.Length];
        var stableDrop = settings.TalusDegrees == 90 ? float.PositiveInfinity
            : field.CellSize * MathF.Tan(settings.TalusDegrees * (MathF.PI / 180));

        for (var pass = 0; pass < settings.Iterations; pass++)
        {
            Array.Clear(delta);
            Array.Clear(sediment);
            Array.Fill(area, 1);
            for (var z = 0; z < side; z++)
            for (var x = 0; x < side; x++)
            {
                int i = z * side + x, target = -1;
                var steepest = 0f;
                for (var dz = -1; dz <= 1; dz++)
                for (var dx = -1; dx <= 1; dx++)
                {
                    if ((uint)(x + dx) >= side || (uint)(z + dz) >= side || (dx == 0 && dz == 0)) continue;
                    var j = i + dz * side + dx;
                    var drop = heights[i] - heights[j];
                    if (drop <= 0) continue;
                    var diagonal = dx != 0 && dz != 0;
                    var slope = diagonal ? drop * 0.70710678f : drop;
                    if (slope > steepest) (steepest, target) = (slope, j);
                    // A cell shares its excess with up to eight neighbours. Use the same snapshot for every edge.
                    var excess = drop - (diagonal ? stableDrop * 1.41421356f : stableDrop);
                    if (excess <= 0) continue;
                    var scree = excess * (settings.ThermalRate / 8);
                    delta[i] -= scree;
                    delta[j] += scree;
                }
                downstream[i] = target;
                if (target >= 0) tributaries[target]++;
            }

            // Strictly descending links form a DAG. Every tributary contributes before the receiver runs.
            var count = 0;
            for (var i = 0; i < heights.Length; i++)
                if (tributaries[i] == 0) queue[count++] = i;
            for (var index = 0; index < count; index++)
            {
                var i = queue[index];
                var j = downstream[i];
                var drop = j < 0 ? 0 : heights[i] - heights[j];
                var power = MathF.Sqrt(area[i]);
                var cut = settings.Incision * MathF.Min(drop * 0.4f, drop * 0.045f * power);
                // Suspended sediment leaves at outlets. Limit deposits in sinks to avoid isolated spikes.
                var settle = MathF.Min(sediment[i] * settings.Deposition / (1 + drop / field.CellSize),
                    field.CellSize * 0.1f);
                delta[i] += settle - cut;
                if (j < 0) continue;
                area[j] += area[i];
                sediment[j] += sediment[i] + cut - settle;
                if (--tributaries[j] == 0) queue[count++] = j;
            }
            for (var i = 0; i < heights.Length; i++) heights[i] += delta[i];
        }
        var eroded = new Heightfield(heights, side, field.CellSize, field.Origin);
        eroded.Holes.CopyFrom(field.Holes);
        return eroded;
    }
}
