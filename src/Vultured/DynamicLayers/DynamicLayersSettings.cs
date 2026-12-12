using System.Numerics;

namespace Vultured;

/// <summary>How a layer's initial coverage is spread over the surface.</summary>
public enum LayerPattern
{
    /// <summary>The same coverage everywhere.</summary>
    Uniform,
    /// <summary>Seeded value noise in object space around the coverage, uneven and continuous across UV seams.</summary>
    Splotches,
}

/// <summary>
/// One layer of a Dynamic layers component. Its texture (<see cref="DynamicLayerSurface.Layers"/>) holds the coverage
/// in alpha and a tint in RGB: where alpha is 1 the surface takes on <see cref="Color"/> times the tint (times the
/// tiled <see cref="Texture"/>), <see cref="Roughness"/> and <see cref="Metallic"/>, blended by <see cref="Opacity"/>.
/// </summary>
public sealed record DynamicLayer
{
    /// <summary>A name scripts and the editor show; it does not need to be unique.</summary>
    public string Name { get; init; } = "Layer";

    /// <summary>Linear RGB colour, multiplied by the per-texel tint of the layer texture. Alpha is ignored.</summary>
    public Vector4 Color { get; init; } = new(0.5f, 0.5f, 0.5f, 1);

    /// <summary>Optional colour texture asset key, tiled <see cref="Tiling"/> times across the layer texture.</summary>
    public string? Texture { get; init; }

    /// <summary>How many times <see cref="Texture"/> repeats across the layer UV space.</summary>
    public float Tiling { get; init; } = 4;

    /// <summary>Roughness of covered areas, 0–1.</summary>
    public float Roughness { get; init; } = 0.5f;

    /// <summary>Metallic of covered areas, 0–1.</summary>
    public float Metallic { get; init; }

    /// <summary>How far a fully covered texel shows the layer, 0–1: 1 hides what lies beneath.</summary>
    public float Opacity { get; init; } = 1;

    /// <summary>Coverage (texture alpha) when the component is added or the surface reset, 0–1. The tint starts white.</summary>
    public float Coverage { get; init; }

    /// <summary>How <see cref="Coverage"/> is spread at start.</summary>
    public LayerPattern Pattern { get; init; }

    /// <summary>Seed of the <see cref="LayerPattern.Splotches"/> noise.</summary>
    public int Seed { get; init; }

    /// <summary>Noise cells per node unit for <see cref="LayerPattern.Splotches"/>: larger values make smaller patches.</summary>
    public float Scale { get; init; } = 3;
}

/// <summary>
/// The Dynamic layers component: an ordered stack of material layers over a node's mesh, on top of whatever material
/// it draws, each with a <see cref="DynamicTexture"/> whose alpha says where the layer covers and whose RGB tints it.
/// These settings describe the initial state; scripts draw on the textures at runtime through
/// <c>App.GetDynamicLayers(node)</c>. The drawn state is not saved with the scene.
/// </summary>
public sealed record DynamicLayersSettings
{
    /// <summary>The most layers a surface holds.</summary>
    public const int MaxLayers = 5;
    public const int MinResolution = 64;
    public const int MaxResolution = 2048;

    /// <summary>Side of the square layer textures in texels, 64–2048.</summary>
    public int Resolution { get; init; } = 512;

    /// <summary>Which texture coordinates the layer textures follow.</summary>
    public SurfaceUvSet Uv { get; init; }

    /// <summary>The layers over the base material, in blend order.</summary>
    public DynamicLayer[] Layers { get; init; } = [];

    public void Validate()
    {
        if (Resolution is < MinResolution or > MaxResolution)
            throw new ArgumentException($"Dynamic layer resolution must be {MinResolution}–{MaxResolution} texels.");
        if (!Enum.IsDefined(Uv)) throw new ArgumentException("Choose a valid UV set for the dynamic layers.");
        if (Layers is null) throw new ArgumentException("Dynamic layers must be a list.");
        if (Layers.Length > MaxLayers) throw new ArgumentException($"A surface holds at most {MaxLayers} dynamic layers.");
        foreach (var layer in Layers)
        {
            if (layer is null) throw new ArgumentException("A dynamic layer is missing.");
            var name = string.IsNullOrWhiteSpace(layer.Name) ? "unnamed" : layer.Name;
            var c = layer.Color;
            if (!float.IsFinite(c.X) || !float.IsFinite(c.Y) || !float.IsFinite(c.Z) || c.X < 0 || c.Y < 0 || c.Z < 0)
                throw new ArgumentException($"The colour of layer '{name}' must be finite and nonnegative.");
            if (!Unit(layer.Roughness) || !Unit(layer.Metallic) || !Unit(layer.Opacity) || !Unit(layer.Coverage))
                throw new ArgumentException($"Roughness, metallic, opacity and coverage of layer '{name}' must be 0–1.");
            if (!float.IsFinite(layer.Tiling) || layer.Tiling is <= 0 or > 1024)
                throw new ArgumentException($"Tiling of layer '{name}' must be above 0 and at most 1024.");
            if (!float.IsFinite(layer.Scale) || layer.Scale is <= 0 or > 1000)
                throw new ArgumentException($"Pattern scale of layer '{name}' must be above 0 and at most 1000.");
            if (!Enum.IsDefined(layer.Pattern)) throw new ArgumentException($"Choose a valid pattern for layer '{name}'.");
            if (layer.Texture is { Length: 0 }) throw new ArgumentException($"Clear the texture of layer '{name}' instead of leaving it empty.");
        }
    }

    private static bool Unit(float value) => float.IsFinite(value) && value is >= 0 and <= 1;
}
