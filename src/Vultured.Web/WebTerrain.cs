using System.Numerics;

namespace Vultured.Web;

/// <summary>
/// The ground of one scene, which follows <see cref="Scene.Landscape"/> as <c>SceneAssetRuntime.ApplyTerrain</c> does on
/// desktop: new strokes and holes change it in place and any other setting builds it again. Grass, trees and bushes are
/// not drawn in the browser.
/// </summary>
internal sealed class WebTerrain(PackedAssets assets, Scene scene) : ITerrainGround
{
    private static bool _warnedPlants;
    private LandscapeSettings? _settings;
    private Heightfield? _field;

    public Heightfield Heightfield => _field!;
    public SplatMap Splat { get; private set; } = null!;
    public TerrainLayer[] Layers { get; private set; } = [];
    public TerrainGeometry Geometry { get; private set; } = null!;
    public TerrainOptions Options => _settings!.Options;

    private readonly TexelRegions _changedHeights = new();

    /// <summary>Brings <see cref="Geometry"/> up to date with the heights. Returns the chunks whose vertices changed since the last call.</summary>
    public List<int> RefreshHeights()
    {
        return [.. _changedHeights.Take().SelectMany(changed => Geometry.Update(Heightfield, changed)).Distinct()];
    }

    /// <summary>Counts the terrains built, so that the renderer knows when to upload everything again.</summary>
    public int Build { get; private set; }

    IReadOnlyList<string> ITerrainGround.LayerNames => [.. Layers.Select(layer => layer.Name)];

    public void Paint(int layer, Vector2 center, float radius, float strength, float falloff) => Splat.Paint(layer, center, radius, strength, falloff);

    /// <summary>The terrain as the scene describes it now, or null without one.</summary>
    public WebTerrain? Current()
    {
        var next = scene.Landscape;
        if (!ReferenceEquals(next, _settings)) Follow(next);
        return _field is null ? null : this;
    }

    public string? SurfaceAt(float x, float z) =>
        _settings?.Layers is { } layers ? LandscapeLayer.SurfaceOf(layers, Splat.Sample(x, z)) : null;

    private void Follow(LandscapeSettings? next)
    {
        var previous = _settings;
        _settings = next;
        if (next is null)
        {
            _field = null;
            return;
        }
        if (previous is not null && previous.SharesFoundation(next) && (next.Brushes ?? []).AsSpan().StartsWith(previous.Brushes ?? []))
        {
            foreach (var brush in (next.Brushes ?? []).AsSpan((previous.Brushes ?? []).Length)) Paint(brush);
            if ((next.Holes ?? []).AsSpan().StartsWith(previous.Holes ?? []))
                foreach (var hole in (next.Holes ?? []).AsSpan((previous.Holes ?? []).Length)) Heightfield.Holes.Apply(hole);
            else Heightfield.Holes.Replace(next.Holes ?? []);
            Compose(Heightfield, next);
            return;
        }
        var samples = next.Samples;
        var heights = next.Heightmap is { } key ? assets.ReadHeightmap(key, out samples)
            : next.Height == 0 ? new float[samples * samples] : HeightmapGenerator.Fbm(samples, next.Seed);
        if (next is { Heightmap: not null, HeightmapSamples: { } wanted }) (heights, samples) = (HeightmapGenerator.Resample(heights, samples, wanted), wanted);
        var field = Vultured.Heightfield.FromNormalized(heights, samples, next.Size, next.Height, next.BaseHeight);
        if (next.Erosion is { } erosion) field = TerrainErosion.Apply(field, erosion);
        field.Holes.Replace(next.Holes ?? []);
        Layers = [.. next.ActiveLayers.Select((layer, index) => TerrainLayerImages.Read(layer, index, assets.ReadPixels))];
        Splat = next.BuildSplat(field);
        Geometry = new(field, next.Options.ChunkCells);
        _field = field;
        Build++;
        field.HeightsChanged += change =>
        {
            Splat.Follow(field, change.Rect);
            _changedHeights.Add(change.Rect);
        };
        field.CoverChanged += area => Splat.Follow(field, area, cover: true);
        _changedHeights.Take();
        Compose(field, next);
        if (_warnedPlants || next is { Grass: null, Conifers: false, Broadleaves: false, Bushes: false }) return;
        Log.Warning("The browser draws the terrain without its grass, trees and bushes: see docs/WEB.md.");
        _warnedPlants = true;
    }

    private void Compose(Heightfield field, LandscapeSettings settings) => field.Compose(settings.Sculpt, settings.EditLayers, scene, key =>
    {
        var heights = assets.ReadHeightmap(key, out var samples);
        return new(heights, samples);
    });

    private void Paint(LandscapeBrush brush) => Paint(brush.Layer, brush.Center, brush.Radius, brush.Strength, brush.Falloff);
}
