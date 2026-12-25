using System.Numerics;
using System.Text.Json.Serialization;

namespace Vultured;

public sealed record LandscapeSettings
{
    public string? Heightmap { get; init; }
    public int Samples { get; init; } = 129;
    public int Seed { get; init; } = 7;
    public float Size { get; init; } = 64;
    public float Height { get; init; } = 8;
    public float BaseHeight { get; init; } = -1;
    public ErosionSettings? Erosion { get; init; }
    /// <summary>World height where snow starts. Null uses three quarters of the landscape height range.</summary>
    public float? SnowLine { get; init; }
    public float SnowMaxSlopeDegrees { get; init; } = 90;
    public ScatterBrush? Scatter { get; init; }
    public TerrainOptions Options { get; init; } = new() { ChunkCells = 32, SplatResolution = 256 };
    public GrassSettings? Grass { get; init; }
    public bool Conifers { get; init; }
    public bool Broadleaves { get; init; }
    public bool Bushes { get; init; }
    public bool Collision { get; init; }
    /// <summary>One to <see cref="SplatMap.MaxLayers"/> layers. Null uses the built-in grass, dirt, rock and snow.</summary>
    public LandscapeLayer[]? Layers { get; init; }
    public LandscapeBrush[]? Brushes { get; init; }
    /// <summary>Strokes that cut the ground open and close it again, in order.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LandscapeHole[]? Holes { get; init; }

    /// <summary>What sculpting changed of the heights that the settings above make; see <see cref="SceneTerrain.Sculpt"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TerrainSculpt? Sculpt { get; init; }

    /// <summary>
    /// Edits over the ground that the settings above make, from the first to the last: sculpted, computed or along splines, and
    /// each can be changed, moved, turned off or removed at any time. <see cref="SceneTerrain.AddEditLayer"/> adds one at run time.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TerrainEditLayer[]? EditLayers { get; init; }

    /// <summary>Samples along each side that the <see cref="Heightmap"/> is resampled to. Null keeps the image's own.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? HeightmapSamples { get; init; }

    /// <summary>These settings without the sculpted heights of the base and of the edit layers.</summary>
    internal LandscapeSettings WithoutSculpts() => Sculpt is null && EditLayers?.Any(layer => layer.Sculpt is not null) != true ? this
        : this with { Sculpt = null, EditLayers = EditLayers?.Select(layer => layer.Sculpt is null ? layer : layer with { Sculpt = null }).ToArray() };

    /// <summary>The sculpted heights of an edit layer, or of the base for <see cref="Guid.Empty"/>.</summary>
    internal TerrainSculpt? SculptOf(Guid layer) => layer == Guid.Empty ? Sculpt
        : TerrainEditLayers.IndexOf(EditLayers, layer) is >= 0 and var index ? EditLayers![index].Sculpt : null;

    /// <summary>These settings with other sculpted heights for an edit layer, or for the base for <see cref="Guid.Empty"/>.</summary>
    internal LandscapeSettings WithSculpt(Guid layer, TerrainSculpt? sculpt) => layer == Guid.Empty ? this with { Sculpt = sculpt }
        : this with { EditLayers = TerrainEditLayers.Set(EditLayers, EditLayers![TerrainEditLayers.Find(EditLayers, layer)] with { Sculpt = sculpt }) };

    /// <summary>What a host can follow without building the terrain again is left out, so that two of these compare equal then.</summary>
    internal LandscapeSettings Foundation => this with { Brushes = null, Holes = null, Grass = null, Scatter = null, Sculpt = null, EditLayers = null };

    /// <summary>Whether both make the same terrain but for what <see cref="Foundation"/> leaves out.</summary>
    internal bool SharesFoundation(LandscapeSettings other) =>
        Foundation with { Layers = null } == other.Foundation with { Layers = null }
        && (ReferenceEquals(Layers, other.Layers) || Layers is not null && other.Layers is not null && Layers.AsSpan().SequenceEqual(other.Layers));

    /// <summary>
    /// The settings for another resolution or size, with the sculpting, brush strokes and holes. A larger or smaller size
    /// stretches or squeezes the landscape sideways; <paramref name="keepGround"/> leaves the ground where it is instead and
    /// cuts it off or carries its edge on.
    /// </summary>
    /// <returns>With <c>Rebase</c>, the settings make a ground that still has to be sculpted into the old one with <see cref="TerrainSculpt.Between"/>.</returns>
    internal (LandscapeSettings Settings, bool Rebase) Resize(int? samples, float? size, bool keepGround)
    {
        if (samples is < 9 or > 2049 || (samples - 1) % Options.ChunkCells is not (null or 0))
            throw new ArgumentException($"The samples per side are a multiple of {Options.ChunkCells} plus one, up to 2049.");
        if (size is not (null or >= 1 and <= 100_000)) throw new ArgumentException("The size is 1 to 100000 metres.");
        var next = this;
        if (samples is not null) next = Heightmap is null ? next with { Samples = samples.Value } : next with { HeightmapSamples = samples };
        var scale = size / Size ?? 1;
        if (scale != 1 && !keepGround)
            next = next with
            {
                Brushes = Brushes?.Select(brush => brush with { Center = brush.Center * scale, Radius = brush.Radius * scale }).ToArray(),
                Holes = Holes?.Select(hole => hole with { Center = hole.Center * scale, Radius = hole.Radius * scale }).ToArray(),
                EditLayers = EditLayers?.Select(layer => layer.Stretched(scale)).ToArray(),
            };
        if (size is not null) next = next with { Size = size.Value };
        // Erosion carves another ground out of other samples.
        var rebase = scale != 1 && keepGround || scale == 1 && samples is not null && Erosion is not null;
        next = next with
        {
            EditLayers = next.EditLayers?.Select(layer => layer.Sculpt is not { } sculpt ? layer
                : layer with { Sculpt = scale != 1 && keepGround ? sculpt.Moved(Size, samples ?? sculpt.Samples, next.Size) : sculpt.Resample(samples ?? sculpt.Samples) }).ToArray(),
        };
        return (rebase ? next with { Sculpt = null } : samples is null ? next : next with { Sculpt = Sculpt?.Resample(samples.Value) }, rebase);
    }

    /// <summary>The layers the terrain has: the authored ones or the four built-in ones.</summary>
    [JsonIgnore]
    public IReadOnlyList<LandscapeLayer> ActiveLayers => Layers ?? LandscapeLayer.Defaults;

    /// <summary>Adds a layer at the end of the list. Nothing shows it until it is painted, unless it names a <see cref="LandscapeLayer.Role"/>.</summary>
    public LandscapeSettings AddLayer(LandscapeLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        if (ActiveLayers.Count == SplatMap.MaxLayers) throw new InvalidOperationException($"A terrain has at most {SplatMap.MaxLayers} layers.");
        // One of the first four places would otherwise give it the role that paints it over slopes, cliffs or peaks.
        if (layer.Role is null && ActiveLayers.Count < 4) layer = layer with { Role = TerrainLayerRole.None };
        return this with { Layers = [.. ActiveLayers, layer] };
    }

    /// <summary>Puts another material in a layer's place. The ground it covers and, unless the new one names its own, its role stay.</summary>
    public LandscapeSettings ReplaceLayer(int index, LandscapeLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        CheckLayer(index);
        LandscapeLayer[] layers = [.. ActiveLayers];
        layers[index] = layer with { Role = layer.Role ?? layers[index].Role };
        return this with { Layers = layers };
    }

    /// <summary>Removes a layer with its brush strokes. The other layers keep their ground and take over its part.</summary>
    public LandscapeSettings RemoveLayer(int index)
    {
        CheckLayer(index);
        if (ActiveLayers.Count == 1) throw new InvalidOperationException("A terrain needs at least one layer.");
        return Arrange([.. Enumerable.Range(0, ActiveLayers.Count).Where(layer => layer != index)]);
    }

    /// <summary>Moves a layer to another place in the list. The terrain looks the same.</summary>
    public LandscapeSettings MoveLayer(int from, int to)
    {
        CheckLayer(from);
        CheckLayer(to);
        var order = Enumerable.Range(0, ActiveLayers.Count).ToList();
        order.RemoveAt(from);
        order.Insert(to, from);
        return Arrange([.. order]);
    }

    private void CheckLayer(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, ActiveLayers.Count);
    }

    /// <summary>Rebuilds the list from old positions; the strokes, the grass and the roles follow their layers.</summary>
    private LandscapeSettings Arrange(int[] order)
    {
        var old = ActiveLayers;
        var layers = order.Select((from, to) =>
        {
            var role = old[from].RoleAt(from);
            return old[from] with { Role = LandscapeLayer.RoleAt(null, to) == role ? null : role };
        }).ToArray();
        var brushes = Brushes?.Select(brush => brush with { Layer = Array.IndexOf(order, brush.Layer) }).Where(brush => brush.Layer >= 0).ToArray();
        return this with { Layers = layers, Brushes = brushes, EditLayers = EditLayers?.Select(layer => layer.Arranged(order)).ToArray(), Grass = Grass is null ? null : Grass with { Layer = Math.Max(Array.IndexOf(order, Grass.Layer), 0) } };
    }

    /// <summary>The weights of the layers over a heightfield: the automatic rules, then the brushes. The edit layers follow with <see cref="Heightfield.Compose(TerrainSculpt, IReadOnlyList{TerrainEditLayer}, Scene, Func{string, TerrainStamp})"/>.</summary>
    internal SplatMap BuildSplat(Heightfield field)
    {
        var splat = new SplatMap(Options.SplatResolution, field.Origin, field.WorldSize, ActiveLayers.Count);
        splat.AutoPaint(field, LayerRules(), FallbackLayer);
        foreach (var brush in Brushes ?? []) splat.Paint(brush.Layer, brush.Center, brush.Radius, brush.Strength, brush.Falloff);
        return splat;
    }

    /// <summary>What covers the ground no rule claims.</summary>
    internal int FallbackLayer => Math.Max(LayerWith(TerrainLayerRole.Ground), 0);

    /// <summary>The first layer with a role, or -1.</summary>
    internal int LayerWith(TerrainLayerRole role)
    {
        var layers = ActiveLayers;
        for (var i = 0; i < layers.Count; i++)
            if (layers[i].RoleAt(i) == role) return i;
        return -1;
    }

    /// <summary>The rules that paint the layers before the brushes do. A role that several layers have goes to the first.</summary>
    internal SplatRule[] LayerRules()
    {
        var snowLine = SnowLine ?? BaseHeight + Height * 0.75f;
        SplatRule[] rules = Options.AlpineMaterials ? SplatRule.Alpine(snowLine, SnowMaxSlopeDegrees, Height) :
        [
            new(0, MaxSlopeDegrees: 28, SlopeBlend: 8),
            new(1, MinSlopeDegrees: 12, MaxSlopeDegrees: 34, Weight: 0.35f),
            new(2, MinSlopeDegrees: 25, SlopeBlend: 8, Weight: 1.5f),
            new(3, MinHeight: snowLine, MaxSlopeDegrees: SnowMaxSlopeDegrees, HeightBlend: Height * 0.07f,
                Weight: Height > 0 || SnowLine is not null ? 2 : 0),
        ];
        return [.. rules.Select(rule => rule with { Layer = LayerWith(TerrainLayerRole.Ground + rule.Layer) }).Where(rule => rule.Layer >= 0)];
    }
}

/// <summary>Which automatic rule paints a layer before the brushes do, and with it the look of the built-in layers.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TerrainLayerRole>))]
public enum TerrainLayerRole
{
    /// <summary>Only brushes paint it.</summary>
    None,
    /// <summary>Flat and gentle ground; the built-in grass. Built-in trees and bushes grow on it.</summary>
    Ground,
    /// <summary>Moderate slopes; the built-in dirt.</summary>
    Slope,
    /// <summary>Steep ground; the built-in rock, mapped from the sides as well.</summary>
    Cliff,
    /// <summary>Ground above the snow line; the built-in snow.</summary>
    Peak,
}

/// <summary>One material of the terrain.</summary>
/// <param name="Texture">Colour image, square; its alpha is the height that decides which layer shows through where two mix. Null uses the built-in image of the layer's <see cref="Role"/>, or plain white.</param>
/// <param name="Tiling">Repeats per metre.</param>
/// <param name="Roughness">0 mirror-like, 1 matte. Multiplies <see cref="RoughnessMap"/>.</param>
public sealed record LandscapeLayer(string? Texture, float Tiling, float Roughness)
{
    /// <summary>Label in the editor and for scripts. Null shows the texture's or the role's name.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }

    /// <summary>Tangent-space normal map, green up.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? NormalMap { get; init; }

    /// <summary>Roughness from the green channel, so a grey image or a glTF metallic-roughness image both work.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RoughnessMap { get; init; }

    /// <summary>Ambient occlusion from the red channel.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? OcclusionMap { get; init; }

    /// <summary>Height from the red channel, instead of the alpha of <see cref="Texture"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? HeightMap { get; init; }

    /// <summary>Strength of <see cref="NormalMap"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? NormalScale { get; init; }

    /// <summary>Linear colour that multiplies the image.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Vector3? Tint { get; init; }

    /// <summary>Maps the layer from the sides too, so that it does not stretch on steep ground, for up to three times the texture reads there. Null does so for <see cref="TerrainLayerRole.Cliff"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Triplanar { get; init; }

    /// <summary>What paints the layer automatically. Null goes by the position: the first four are ground, slope, cliff and peak.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TerrainLayerRole? Role { get; init; }

    /// <summary>What the ground is made of where this layer covers most: the asset key of a <see cref="SurfaceType"/>, or a name a script registered.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Surface { get; init; }

    internal static readonly LandscapeLayer[] Defaults =
        [new(null, 0.25f, 0.95f), new(null, 0.3f, 0.9f), new(null, 0.12f, 0.75f), new(null, 0.2f, 0.6f)];

    /// <summary>The role of a layer at a position in the list.</summary>
    internal TerrainLayerRole RoleAt(int index) => RoleAt(Role, index);

    internal static TerrainLayerRole RoleAt(TerrainLayerRole? role, int index) =>
        role ?? (index < 4 ? TerrainLayerRole.Ground + index : TerrainLayerRole.None);

    /// <summary>What to call the layer at a position in the list.</summary>
    internal string LabelAt(int index) => Name is { Length: > 0 } name ? name
        : Texture is { Length: > 0 } texture ? Path.GetFileNameWithoutExtension(texture)
        : RoleAt(index) switch
        {
            TerrainLayerRole.Ground => "Grass",
            TerrainLayerRole.Slope => "Dirt",
            TerrainLayerRole.Cliff => "Rock",
            TerrainLayerRole.Peak => "Snow",
            _ => $"Layer {index + 1}",
        };

    /// <summary>The surface of the layer with the most weight.</summary>
    internal static string? SurfaceOf(LandscapeLayer[] layers, in LayerWeights weights) =>
        weights.Dominant is var best && best < layers.Length ? layers[best].Surface : null;
}

/// <summary>A stroke that paints a layer. Strokes apply in order.</summary>
/// <param name="Layer">Position in the layer list.</param>
/// <param name="Center">World X and Z.</param>
public sealed record LandscapeBrush(int Layer, Vector2 Center, float Radius, float Strength, float Falloff);
