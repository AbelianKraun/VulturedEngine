using System.Numerics;

namespace Vultured;

/// <summary>What <see cref="SceneTerrain"/> needs of the terrain a host draws.</summary>
internal interface ITerrainGround
{
    Heightfield Heightfield { get; }
    SplatMap Splat { get; }
    IReadOnlyList<string> LayerNames { get; }
    void Paint(int layer, Vector2 center, float radius, float strength, float falloff);
}

/// <summary>
/// The terrain of the running scene: which layers cover the ground, and tools to paint them and to cut and fill holes while
/// the game runs. Changes take effect at once in the picture, the shadows, the physics, the grass and the plants. They go
/// into <see cref="Scene.Landscape"/> as strokes, which create and remove the terrain itself.
/// </summary>
public sealed class SceneTerrain
{
    private readonly Scene _scene;
    private readonly Func<ITerrainGround?> _ground;
    private readonly Action? _apply;

    /// <param name="apply">Makes the host follow the scene's landscape. Null for a host that draws a terrain of its own.</param>
    internal SceneTerrain(Scene scene, Func<ITerrainGround?> ground, Action? apply) => (_scene, _ground, _apply) = (scene, ground, apply);

    private ITerrainGround Ground => _ground() ?? throw new InvalidOperationException("The scene has no terrain. Set Scene.Landscape first.");

    public bool Exists => _ground() is not null;

    /// <summary>The heights and holes, or null without a terrain.</summary>
    public Heightfield? Heightfield => _ground()?.Heightfield;

    /// <summary>The names of the layers, in order; empty without a terrain.</summary>
    public IReadOnlyList<string> Layers => _ground()?.LayerNames ?? [];

    /// <summary>The position of the layer with a name, ignoring case, or -1.</summary>
    public int FindLayer(string name)
    {
        var layers = Layers;
        for (var i = 0; i < layers.Count; i++)
            if (string.Equals(layers[i], name, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    /// <summary>How much of the ground at a world position belongs to a layer, from 0 to 1.</summary>
    public float GetWeight(int layer, float x, float z) => Ground.Splat.Sample(layer, x, z);

    /// <summary>The weights of all layers at a world position.</summary>
    public LayerWeights GetWeights(float x, float z) => Ground.Splat.Sample(x, z);

    /// <summary>Share of the terrain a layer covers, from 0 to 1.</summary>
    public float GetCoverage(int layer) => Ground.Splat.Coverage(layer);

    /// <summary>Whether there is ground at a world position: on the terrain and not in a hole.</summary>
    public bool HasGround(float x, float z) => _ground()?.Heightfield.HasGround(x, z) == true;

    /// <summary>Paints a layer in a circle around a world position.</summary>
    /// <param name="strength">Share of the ground in the middle that changes over to the layer, from 0 to 1.</param>
    /// <param name="falloff">Share of the radius over which the strength fades out, from 0 to 1.</param>
    public void Paint(int layer, Vector2 center, float radius, float strength = 1, float falloff = 0.5f)
    {
        var ground = Ground;
        ArgumentOutOfRangeException.ThrowIfNegative(layer);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(layer, ground.Splat.LayerCount);
        Check(center, radius);
        if (!(strength is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(strength));
        if (!(falloff is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(falloff));
        if (_apply is null || _scene.Landscape is not { } settings) ground.Paint(layer, center, radius, strength, falloff);
        else
        {
            _scene.Landscape = settings with { Brushes = [.. settings.Brushes ?? [], new(layer, center, radius, strength, falloff)] };
            _apply();
        }
    }

    /// <summary>Takes the ground away in a circle, or a square of half side <paramref name="radius"/>, around a world position.</summary>
    /// <remarks>A hole is made of whole cells of the heightfield, each <see cref="Heightfield.CellSize"/> wide.</remarks>
    public void CutHole(Vector2 center, float radius, bool square = false) => Apply(new(center, radius, Fill: false, square));

    /// <summary>Gives the ground back. See <see cref="CutHole"/>.</summary>
    public void FillHole(Vector2 center, float radius, bool square = false) => Apply(new(center, radius, Fill: true, square));

    private void Apply(LandscapeHole stroke)
    {
        var ground = Ground;
        Check(stroke.Center, stroke.Radius);
        if (_apply is null || _scene.Landscape is not { } settings) ground.Heightfield.Holes.Apply(stroke);
        else
        {
            _scene.Landscape = settings with { Holes = [.. settings.Holes ?? [], stroke] };
            _apply();
        }
    }

    private static void Check(Vector2 center, float radius)
    {
        if (!float.IsFinite(center.X) || !float.IsFinite(center.Y)) throw new ArgumentOutOfRangeException(nameof(center));
        if (!(radius > 0) || !float.IsFinite(radius)) throw new ArgumentOutOfRangeException(nameof(radius));
    }
}
