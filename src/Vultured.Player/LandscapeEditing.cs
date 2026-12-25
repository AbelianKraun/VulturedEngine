using System.Numerics;

namespace Vultured.Player;

internal sealed class LandscapeEditing(ProjectAssets assets)
{
    /// <summary>The ground with everything that was sculpted and the edit layers.</summary>
    /// <param name="scene">Where the splines of the roads and rivers are. Without it they shape nothing.</param>
    public Heightfield Field(LandscapeSettings settings, Scene? scene = null)
    {
        var field = Ground(settings);
        Compose(field, settings, scene);
        return field;
    }

    private void Compose(Heightfield field, LandscapeSettings settings, Scene? scene) => field.Compose(settings.Sculpt, settings.EditLayers, scene, assets.ReadStamp);

    /// <summary>The settings for another resolution or size, as <see cref="SceneTerrain.Resize"/> makes them in a running scene.</summary>
    public LandscapeSettings Resize(LandscapeSettings settings, int? samples, float? size, bool keepGround)
    {
        var (next, rebase) = settings.Resize(samples, size, keepGround);
        return rebase ? next with { Sculpt = TerrainSculpt.Between(Ground(next), Field(settings with { EditLayers = null })) } : next;
    }

    /// <summary>The settings with the sculpted heights in the resolution that they give the terrain.</summary>
    public LandscapeSettings Fit(LandscapeSettings settings)
    {
        if (ReferenceEquals(settings.WithoutSculpts(), settings)) return settings;
        var (samples, _) = Source(settings);
        if (Fits(settings.Sculpt) && settings.EditLayers?.All(layer => Fits(layer.Sculpt)) != false) return settings;
        return settings with
        {
            Sculpt = settings.Sculpt?.Resample(samples),
            EditLayers = settings.EditLayers?.Select(layer => Fits(layer.Sculpt) ? layer : layer with { Sculpt = layer.Sculpt!.Resample(samples) }).ToArray(),
        };

        bool Fits(TerrainSculpt? sculpt) => sculpt is null || sculpt.Samples == samples;
    }

    /// <summary>Writes the heights as a 16-bit image, in the format the name of the file ends in.</summary>
    public static void Export(Heightfield field, string path, bool overwrite)
    {
        var bytes = HeightmapWriter.Encode(field, path);
        path = Path.GetFullPath(path);
        if (!overwrite && File.Exists(path)) throw new IOException($"'{path}' already exists.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    /// <summary>The heights before any sculpting.</summary>
    private Heightfield Ground(LandscapeSettings settings)
    {
        var (samples, heights) = Source(settings);
        heights ??= settings.Height == 0 ? new float[samples * samples] : HeightmapGenerator.Fbm(samples, settings.Seed);
        var field = Heightfield.FromNormalized(heights, samples, settings.Size, settings.Height, settings.BaseHeight);
        if (settings.Erosion is { } erosion) field = TerrainErosion.Apply(field, erosion);
        field.Holes.Replace(settings.Holes ?? []);
        return field;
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
        InRange(options.LayerResolution, "layerResolution", 0, TerrainLayerImages.MaxSide);
        if (options.ChunkCells is < 8 or > 128 || !System.Numerics.BitOperations.IsPow2(options.ChunkCells))
            throw new ArgumentException("chunkCells must be a power of two from 8 to 128.");
        var samples = settings.Samples;
        var heights = settings.Heightmap is { } key ? assets.ReadHeightmap(key, out samples) : null;
        if (heights is not null && settings.HeightmapSamples is { } wanted)
        {
            if (wanted is < 9 or > 2049) throw new ArgumentException("heightmapSamples must be between 9 and 2049.");
            (heights, samples) = (HeightmapGenerator.Resample(heights, samples, wanted), wanted);
        }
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
            InRange(grass.Layer, "grass layer", 0, settings.ActiveLayers.Count - 1);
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
            if (layers.Length is 0 or > SplatMap.MaxLayers) throw new ArgumentException($"Terrain must have 1 to {SplatMap.MaxLayers} layers.");
            for (var index = 0; index < layers.Length; index++)
            {
                if (layers[index] is not { } layer) throw new ArgumentException("Terrain layers cannot be null.");
                InRange(layer.Tiling, "layer tiling", 0.001f, 100);
                InRange(layer.Roughness, "layer roughness", 0, 1);
                InRange(layer.NormalScale ?? 1, "layer normal scale", 0, 8);
                var tint = layer.Tint ?? Vector3.One;
                foreach (var channel in new[] { tint.X, tint.Y, tint.Z }) InRange(channel, "layer tint", 0, 8);
                if (layer.Role is { } role && !Enum.IsDefined(role)) throw new ArgumentException($"Unknown layer role {role}.");
                assets.ReadLayer(layer, index);
            }
        }
        if (settings.Brushes is { } brushes)
            foreach (var brush in brushes) CheckBrush(brush, settings.ActiveLayers.Count);
        foreach (var hole in settings.Holes ?? []) CheckHole(hole);
        ValidateEditLayers(settings);
    }

    private void ValidateEditLayers(LandscapeSettings settings)
    {
        if (settings.EditLayers is not { } layers) return;
        if (layers.Length > TerrainEditLayers.Most) throw new ArgumentException($"A terrain has at most {TerrainEditLayers.Most} edit layers.");
        var ids = new HashSet<Guid>();
        foreach (var layer in layers)
        {
            if (layer is null || layer.Id == Guid.Empty || !ids.Add(layer.Id)) throw new ArgumentException("Every terrain edit layer needs an id of its own.");
            ValidateEditLayer(layer, settings.ActiveLayers.Count);
        }
    }

    /// <summary>Checks one edit layer by itself, for an edit that leaves the others and the order as they are.</summary>
    /// <param name="before">The layer before the edit. Its image is known to be good and is not read again.</param>
    public void ValidateEditLayer(TerrainEditLayer layer, int materials, TerrainEditLayer? before = null)
    {
        layer.Validate(materials);
        foreach (var brush in layer.Brushes ?? []) CheckBrush(brush, materials);
        if (layer.Stamp is { } stamp && stamp.Image != before?.Stamp?.Image) _ = assets.ReadStamp(stamp.Image);
    }

    /// <param name="scene">Where the splines of the roads and rivers are.</param>
    public Terrain Create(GraphicsDevice device, LandscapeSettings settings, Scene? scene = null)
    {
        var field = Ground(settings);
        var layers = settings.ActiveLayers.Select(assets.ReadLayer).ToArray();
        var terrain = new Terrain(device, field, settings.Options, layers);
        try
        {
            terrain.AutoPaint(settings.LayerRules(), settings.FallbackLayer);
            terrain.Grass = settings.Grass;
            foreach (var brush in settings.Brushes ?? []) Paint(terrain, brush);
            var kinds = new List<VegetationKind>();
            if (settings.Conifers) kinds.Add(VegetationMeshes.ConiferKind());
            if (settings.Broadleaves) kinds.Add(VegetationMeshes.BroadleafKind());
            if (settings.Bushes) kinds.Add(VegetationMeshes.BushKind());
            var ground = settings.LayerWith(TerrainLayerRole.Ground);
            if (kinds.Count > 0 && ground >= 0) terrain.ScatterVegetation([.. kinds.Select(kind => kind with { Layer = ground })], settings.Seed);
            // Last, so that the plants of a loaded terrain are those that were there while it was sculpted.
            Compose(field, settings, scene);
            return terrain;
        }
        catch
        {
            terrain.Dispose();
            throw;
        }
    }

    public static void CheckHole(LandscapeHole hole)
    {
        if (hole is null) throw new ArgumentException("Terrain holes cannot be null.");
        InRange(hole.Center.X, "hole x", -100000, 100000);
        InRange(hole.Center.Y, "hole z", -100000, 100000);
        InRange(hole.Radius, "hole radius", 0.01f, 10000);
    }

    public static void CheckBrush(LandscapeBrush brush, int layers)
    {
        InRange(brush.Layer, "layer", 0, layers - 1);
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
