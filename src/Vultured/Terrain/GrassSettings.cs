using System.Numerics;

namespace Vultured;

/// <summary>Where and how densely a <see cref="Terrain"/> grows grass blades. Replace the whole object on <see cref="Terrain.Grass"/> to change it.</summary>
public sealed record GrassSettings
{
    /// <summary>Use the compute-generated grass field.</summary>
    public bool GpuDriven { get; init; }
    public bool OcclusionCulling { get; init; } = true;
    public float NearLodDistance { get; init; } = 14;
    public float FarLodDistance { get; init; } = 42;
    public float LodTransition { get; init; } = 8;
    public bool ShowLod { get; init; }
    /// <summary>Multiplier for the scene wind. Zero disables wind.</summary>
    public float WindStrength { get; init; } = 1;
    public float GustStrength { get; init; } = 0.6f;
    /// <summary>Time in seconds for the bend to decay by half.</summary>
    public float RecoveryHalfLife { get; init; } = 0.8f;
    public GrassSpecies ShortGrass { get; init; } = new(1, 0.6f, new(0.17f, 0.33f, 0.061f));
    public GrassSpecies TallGrass { get; init; } = new(0.4f, 1.45f, new(0.29f, 0.39f, 0.081f));
    public GrassSpecies Flowers { get; init; } = new(0.045f, 1.15f, new(0.93f, 0.58f, 0.15f));
    public GrassFieldMap? FieldMap { get; init; }

    /// <summary>Blades per square metre where the grass layer's weight is 1; less where it is lower.</summary>
    public float Density { get; init; } = 6f;

    /// <summary>The splat layer that grass grows on.</summary>
    public int Layer { get; init; }

    /// <summary>Layer weight below which no grass grows.</summary>
    public float MinWeight { get; init; } = 0.2f;

    public float MaxSlopeDegrees { get; init; } = 35f;

    /// <summary>Distance in metres where the fade towards MaxDistance starts.</summary>
    public float FullDensityDistance { get; init; } = 25f;

    /// <summary>Beyond this distance no grass is drawn. Blades shrink to nothing as they approach it.</summary>
    public float MaxDistance { get; init; } = 90f;

    public float MinBladeHeight { get; init; } = 0.35f;
    public float MaxBladeHeight { get; init; } = 0.85f;

    /// <summary>Width of a blade at its base, in metres.</summary>
    public float BladeWidth { get; init; } = 0.07f;

    /// <summary>Maximum grass instances per view, counting each distant card as one instance.</summary>
    public int MaxInstances { get; init; } = 600_000;

    public int Seed { get; init; } = 1;
}

/// <summary>Relative abundance, height multiplier and linear RGB tip colour.</summary>
public readonly record struct GrassSpecies(float Weight, float HeightScale, Vector3 Color);

/// <summary>Optional square, row-major maps over the heightfield, with X across each row and Z down the rows.</summary>
public sealed record GrassFieldMap(int Resolution)
{
    public byte[]? Density { get; init; }
    public byte[]? Height { get; init; }
    public byte[]? ColorRgb { get; init; }
    /// <summary>0 chooses by species weights. Values 1, 2 and 3 select short grass, tall grass and flowers.</summary>
    public byte[]? Species { get; init; }
}

/// <summary>A moving contact volume in world units. The offset is measured from the node's world origin.</summary>
public readonly record struct GrassInteraction(float Radius, float Strength = 1, Vector3 Offset = default);

/// <summary>One blade as the GPU reads it: position, then rotation, height, shade and bend as four bytes.</summary>
internal readonly record struct GrassBlade(Vector3 Position, uint Packed);

/// <summary>Scatters grass blades over a square patch of terrain. Pure CPU, so it can be tested.</summary>
internal static class GrassScatter
{
    /// <summary>
    /// Blades in the patch, in random order so that drawing the first N of them gives a uniformly thinned
    /// patch. Positions come from a jittered grid seeded by the patch, so painting a patch moves no blade
    /// except to remove or add it.
    /// </summary>
    public static List<GrassBlade> Generate(
        Heightfield field, SplatMap splat, GrassSettings settings, Vector2 min, float size, int patchSeed)
    {
        var blades = new List<GrassBlade>();
        if (settings.Density <= 0) return blades;

        var random = new Random(settings.Seed * 7919 + patchSeed);
        var spacing = 1f / MathF.Sqrt(settings.Density);
        var count = (int)MathF.Ceiling(size / spacing);
        var cosSlope = MathF.Cos(settings.MaxSlopeDegrees * MathF.PI / 180f);
        for (var gz = 0; gz < count; gz++)
        for (var gx = 0; gx < count; gx++)
        {
            // Draw every random number up front so a rejected blade does not shift the next one's values.
            float jx = random.NextSingle(), jz = random.NextSingle(), chance = random.NextSingle();
            var rotation = random.Next(256);
            var heightFactor = random.Next(256);
            var shade = random.Next(256);
            var bend = random.Next(256);

            var x = min.X + (gx + jx) * spacing;
            var z = min.Y + (gz + jz) * spacing;
            if (x >= min.X + size || z >= min.Y + size) continue;
            var weight = splat.Sample(settings.Layer, x, z);
            if (weight < settings.MinWeight || chance > weight || field.Holes.Contains(x, z)) continue;
            if (field.GetNormal(x, z).Y < cosSlope) continue;

            var packed = (uint)rotation | (uint)heightFactor << 8 | (uint)shade << 16 | (uint)bend << 24;
            blades.Add(new GrassBlade(new Vector3(x, field.GetHeight(x, z), z), packed));
        }

        for (var i = blades.Count - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (blades[i], blades[j]) = (blades[j], blades[i]);
        }
        return blades;
    }
}
