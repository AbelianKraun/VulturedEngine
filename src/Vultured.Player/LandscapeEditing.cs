using System.Numerics;

namespace Vultured.Player;

internal sealed class LandscapeEditing(ProjectAssets assets)
{
    public Heightfield Field(LandscapeSettings settings)
    {
        var (samples, heights) = Source(settings);
        heights ??= settings.Height == 0 ? new float[samples * samples] : HeightmapGenerator.Fbm(samples, settings.Seed);
        var field = Heightfield.FromNormalized(heights, samples, settings.Size, settings.Height, settings.BaseHeight);
        return settings.Erosion is { } erosion ? TerrainErosion.Apply(field, erosion) : field;
    }

    private (int Samples, float[]? Heights) Source(LandscapeSettings settings)
    {
        var options = settings.Options ?? throw new ArgumentException("Terrain options are required.");
        InRange(settings.Size, "size", 1, 100000);
        InRange(settings.Height, "height", 0, 100000);
        InRange(settings.BaseHeight, "baseHeight", -100000, 100000);
        settings.Erosion?.Validate();
        settings.Scatter?.Validate();
        if (settings.SnowLine is { } snowLine) InRange(snowLine, "snowLine", -100000, 200000);
        InRange(settings.SnowMaxSlopeDegrees, "snowMaxSlopeDegrees", 0, 90);
        InRange(options.LodDistance, "lodDistance", 0.1f, 100000);
        InRange(options.SplatResolution, "splatResolution", 8, 2048);
        if (options.ChunkCells is < 8 or > 128 || !System.Numerics.BitOperations.IsPow2(options.ChunkCells))
            throw new ArgumentException("chunkCells must be a power of two from 8 to 128.");
        var samples = settings.Samples;
        var heights = settings.Heightmap is { } key ? assets.ReadHeightmap(key, out samples) : null;
        if (samples is < 9 or > 2049 || (samples - 1) % options.ChunkCells != 0)
            throw new ArgumentException("The heightfield side must be a multiple of chunkCells plus one, up to 2049 samples.");
        return (samples, heights);
    }

    public void Validate(LandscapeSettings settings)
    {
        _ = Source(settings);
        if (settings.Grass is { } grass)
        {
            InRange(grass.Density, "grass density", 0, 128);
            InRange(grass.Layer, "grass layer", 0, 3);
            InRange(grass.MinWeight, "grass minimum weight", 0, 1);
            InRange(grass.MaxSlopeDegrees, "grass max slope", 0, 90);
            InRange(grass.MinBladeHeight, "grass min height", 0, 10);
            InRange(grass.MaxBladeHeight, "grass max height", grass.MinBladeHeight, 10);
            InRange(grass.FullDensityDistance, "grass full density distance", 0, 1000);
            InRange(grass.MaxDistance, "grass max distance", MathF.Max(1, grass.FullDensityDistance), 1000);
            InRange(grass.BladeWidth, "grass blade width", 0.001f, 1);
            InRange(grass.MaxInstances, "grass max instances", 1, grass.GpuDriven ? GrassFieldMath.MaxBlades : 600_000);
            if (grass.GpuDriven)
            {
                InRange(grass.NearLodDistance, "grass near LOD distance", 0, 1000);
                InRange(grass.FarLodDistance, "grass far LOD distance", grass.NearLodDistance, 1000);
                InRange(grass.LodTransition, "grass LOD transition", 0.01f, 100);
                InRange(grass.WindStrength, "grass wind strength", 0, 4);
                InRange(grass.GustStrength, "grass gust strength", 0, 2);
                InRange(grass.RecoveryHalfLife, "grass recovery half-life", 0.01f, 60);
                foreach (var species in new[] { grass.ShortGrass, grass.TallGrass, grass.Flowers })
                {
                    InRange(species.Weight, "grass species weight", 0, 10);
                    InRange(species.HeightScale, "grass species height multiplier", 0, 4);
                    InRange(species.Color.X, "grass species red", 0, 1);
                    InRange(species.Color.Y, "grass species green", 0, 1);
                    InRange(species.Color.Z, "grass species blue", 0, 1);
                }
                if (grass.FieldMap is { } map) GrassFieldMath.ValidateMap(map);
            }
        }
        if (settings.Layers is { } layers)
        {
            if (layers.Length != 4) throw new ArgumentException("Terrain must have exactly four layers.");
            foreach (var layer in layers)
            {
                if (layer is null) throw new ArgumentException("Terrain layers cannot be null.");
                InRange(layer.Tiling, "layer tiling", 0.001f, 100);
                InRange(layer.Roughness, "layer roughness", 0, 1);
                if (layer.Texture is { } key) assets.ReadLayer(key, layer.Tiling, layer.Roughness);
            }
        }
        if (settings.Brushes is { } brushes)
            foreach (var brush in brushes) CheckBrush(brush);
    }

    public Terrain Create(GraphicsDevice device, LandscapeSettings settings)
    {
        var field = Field(settings);
        var defaults = TerrainLayer.Defaults();
        var layers = settings.Layers is { } authored ? authored.Select((layer, index) => layer.Texture is { } texture
            ? assets.ReadLayer(texture, layer.Tiling, layer.Roughness)
            : defaults[index] with { Tiling = layer.Tiling, Roughness = layer.Roughness }).ToArray() : defaults;
        var terrain = new Terrain(device, field, settings.Options, layers);
        try
        {
            terrain.AutoPaint(LayerRules(settings));
            terrain.Grass = settings.Grass;
            foreach (var brush in settings.Brushes ?? []) Paint(terrain, brush);
            var kinds = new List<VegetationKind>();
            if (settings.Conifers) kinds.Add(VegetationMeshes.ConiferKind());
            if (settings.Broadleaves) kinds.Add(VegetationMeshes.BroadleafKind());
            if (settings.Bushes) kinds.Add(VegetationMeshes.BushKind());
            if (kinds.Count > 0) terrain.ScatterVegetation(kinds, settings.Seed);
            return terrain;
        }
        catch
        {
            terrain.Dispose();
            throw;
        }
    }

    internal static SplatRule[] LayerRules(LandscapeSettings settings)
    {
        if (settings.Options.AlpineMaterials)
            return SplatRule.Alpine(settings.SnowLine ?? settings.BaseHeight + settings.Height * 0.75f,
                settings.SnowMaxSlopeDegrees, settings.Height);
        return
        [
            new(0, MaxSlopeDegrees: 28, SlopeBlend: 8),
            new(1, MinSlopeDegrees: 12, MaxSlopeDegrees: 34, Weight: 0.35f),
            new(2, MinSlopeDegrees: 25, SlopeBlend: 8, Weight: 1.5f),
            new(3, MinHeight: settings.SnowLine ?? settings.BaseHeight + settings.Height * 0.75f,
                MaxSlopeDegrees: settings.SnowMaxSlopeDegrees, HeightBlend: settings.Height * 0.07f,
                Weight: settings.Height > 0 || settings.SnowLine is not null ? 2 : 0),
        ];
    }

    public static void CheckBrush(LandscapeBrush brush)
    {
        InRange(brush.Layer, "layer", 0, 3);
        InRange(brush.Center.X, "brush x", -100000, 100000);
        InRange(brush.Center.Y, "brush z", -100000, 100000);
        InRange(brush.Radius, "radius", 0.01f, 10000);
        InRange(brush.Strength, "strength", 0, 1);
        InRange(brush.Falloff, "falloff", 0, 1);
    }

    public static void Paint(Terrain terrain, LandscapeBrush brush) =>
        terrain.Paint(brush.Layer, brush.Center, brush.Radius, brush.Strength, brush.Falloff);

    private static void InRange(float value, string name, float min, float max)
    {
        if (!float.IsFinite(value) || value < min || value > max) throw new ArgumentException($"{name} must be between {min} and {max}.");
    }
}
