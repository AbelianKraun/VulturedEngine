using System.Numerics;
using System.Text.Json.Serialization;
using Vultured.Splines;

namespace Vultured;

/// <summary>How a <see cref="TerrainEditLayer"/> meets the ground that the layers below it leave.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TerrainLayerBlend>))]
public enum TerrainLayerBlend
{
    /// <summary>Raises and lowers the ground by the layer's heights.</summary>
    Add,
    /// <summary>Lifts the ground to the layer's height where it lies lower.</summary>
    Max,
    /// <summary>Cuts the ground down to the layer's height where it stands higher.</summary>
    Min,
    /// <summary>Takes the layer's height whatever is there.</summary>
    Replace,
}

/// <summary>What a <see cref="TerrainEditLayer"/> is made of.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TerrainLayerKind>))]
public enum TerrainLayerKind
{
    /// <summary>Sculpted and painted by hand or by a script.</summary>
    Sculpt,
    Noise,
    Stamp,
    Road,
    River,
}

/// <summary>What a spline does to the ground under it.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<TerrainSplineKind>))]
public enum TerrainSplineKind
{
    /// <summary>Levels the ground to the spline's height across its width, tilted by the roll of its points.</summary>
    Road,
    /// <summary>Carves a bed below the spline, whose height is the water level, and raises low banks beside it.</summary>
    River,
}

/// <summary>Hills and hollows that a formula makes.</summary>
public sealed record TerrainNoise
{
    /// <summary>Metres from the middle to a hilltop.</summary>
    public float Amount { get; init; } = 3;
    /// <summary>Metres between the hills.</summary>
    public float Scale { get; init; } = 30;
    public int Seed { get; init; }
    /// <summary>World height of the middle, for every blend but <see cref="TerrainLayerBlend.Add"/>.</summary>
    public float Level { get; init; }
    /// <summary>World X and Z of the middle of the area.</summary>
    public Vector2 Center { get; init; }
    /// <summary>Radius of the area in metres. Null covers the terrain.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? Radius { get; init; }
    /// <summary>Share of the radius over which the area fades out, from 0 to 1.</summary>
    public float Falloff { get; init; } = 0.5f;
}

/// <summary>The relief of a grey image, set down over a square.</summary>
/// <param name="Image">A square grey PNG or RAW of the project.</param>
public sealed record TerrainStampPlacement(string Image)
{
    /// <summary>World X and Z of the middle.</summary>
    public Vector2 Center { get; init; }
    /// <summary>Side of the square in metres.</summary>
    public float Size { get; init; } = 40;
    /// <summary>Height of white over black in metres.</summary>
    public float Height { get; init; } = 8;
    public float RotationDegrees { get; init; }
    /// <summary>Share of the way from the edge to the middle over which the stamp fades in, from 0 to 1.</summary>
    public float Falloff { get; init; } = 0.3f;
    /// <summary>World height of black, for every blend but <see cref="TerrainLayerBlend.Add"/>.</summary>
    public float Level { get; init; }
}

/// <summary>
/// What a spline does to the terrain. The spline is the Spline path component of a node: the node's place, the points, their
/// scale (which multiplies the path's width) and their roll shape the ground, and moving any of them moves it along.
/// </summary>
/// <param name="Node">The <see cref="Vultured.Node.Id"/> of the node with the Spline path component.</param>
public sealed record TerrainSpline(Guid Node, TerrainSplineKind Kind = TerrainSplineKind.Road)
{
    /// <summary>Metres beyond the edge of the path that stay level (road) or slope up from the water (river).</summary>
    public float Shoulder { get; init; } = 1;
    /// <summary>Metres beyond the shoulder over which the ground returns to what it was.</summary>
    public float Falloff { get; init; } = 8;
    /// <summary>How far under the spline the ground lies in the middle: a finger's breadth under a road's mesh, or a river's depth.</summary>
    public float Depth { get; init; } = 0.06f;
    /// <summary>How far a river's banks stand above the water, in metres. A road has none.</summary>
    public float Bank { get; init; } = 0.35f;
    /// <summary>The layer of <see cref="LandscapeSettings.Layers"/> painted under the path and its shoulders. Null paints nothing.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Layer { get; init; }
    /// <summary>Share of the ground in the middle that changes over to <see cref="Layer"/>, from 0 to 1.</summary>
    public float Strength { get; init; } = 1;
    /// <summary>Metres that the painted ground reaches beyond the path.</summary>
    public float PaintMargin { get; init; } = 1;
    /// <summary>Takes away the grass, plants and placed objects on the path.</summary>
    public bool ClearFoliage { get; init; } = true;
    /// <summary>Metres beside the path without foliage.</summary>
    public float ClearMargin { get; init; } = 0.75f;
}

/// <summary>
/// One edit of the terrain that can be changed, moved, weakened, turned off and removed later. The ground of a landscape's
/// other settings, with <see cref="LandscapeSettings.Sculpt"/> and <see cref="LandscapeSettings.Brushes"/>, is the base; the
/// layers of <see cref="LandscapeSettings.EditLayers"/> go over it from the first to the last.
/// <see cref="Noise"/>, <see cref="Stamp"/> or <see cref="Spline"/> makes a layer that computes its ground; without them it is
/// sculpted and painted. Not to be confused with <see cref="LandscapeLayer"/>, a material of the ground.
/// </summary>
public sealed record TerrainEditLayer
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string Name { get; init; } = "Layer";
    public bool Enabled { get; init; } = true;
    /// <summary>Share of the layer's effect on the heights and the paint, from 0 to 1.</summary>
    public float Opacity { get; init; } = 1;
    public TerrainLayerBlend Blend { get; init; }

    /// <summary>What was sculpted on this layer: differences over the base heightmap.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TerrainSculpt? Sculpt { get; init; }
    /// <summary>What was painted on this layer, in order.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LandscapeBrush[]? Brushes { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TerrainNoise? Noise { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TerrainStampPlacement? Stamp { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TerrainSpline? Spline { get; init; }

    [JsonIgnore]
    public TerrainLayerKind Kind => Spline is { } spline ? spline.Kind == TerrainSplineKind.River ? TerrainLayerKind.River : TerrainLayerKind.Road
        : Stamp is not null ? TerrainLayerKind.Stamp : Noise is not null ? TerrainLayerKind.Noise : TerrainLayerKind.Sculpt;

    /// <summary>A layer that levels the ground under the spline of a node to a road.</summary>
    /// <param name="layer">The material painted under it, by its place in the terrain's list, or null.</param>
    public static TerrainEditLayer Road(Node path, int? layer = null) => new()
    {
        Name = path.Name, Blend = TerrainLayerBlend.Replace, Spline = new(path.Id) { Layer = layer },
    };

    /// <summary>A layer that carves a river's bed under the spline of a node, whose height is the water level.</summary>
    /// <param name="layer">The material painted on the bed and the banks, by its place in the terrain's list, or null.</param>
    public static TerrainEditLayer River(Node path, float depth = 1.5f, int? layer = null) => new()
    {
        Name = path.Name, Blend = TerrainLayerBlend.Replace,
        Spline = new(path.Id, TerrainSplineKind.River) { Layer = layer, Depth = depth, Shoulder = 1.5f, PaintMargin = 2, ClearMargin = 0.5f },
    };

    /// <exception cref="ArgumentException">A value is out of range, or the layer has more than one source.</exception>
    internal void Validate(int materials)
    {
        if (Name is not { Length: > 0 and <= 80 }) throw new ArgumentException("A terrain edit layer needs a name of up to 80 characters.");
        if (!Enum.IsDefined(Blend)) throw new ArgumentException($"Unknown blend {Blend}.");
        InRange(Opacity, "opacity", 0, 1);
        if ((Noise is null ? 0 : 1) + (Stamp is null ? 0 : 1) + (Spline is null ? 0 : 1) + (Sculpt is null && Brushes is null ? 0 : 1) > 1)
            throw new ArgumentException($"The terrain edit layer '{Name}' has more than one source. Use one layer for each.");
        if (Noise is { } noise)
        {
            InRange(noise.Amount, "noise amount", -10_000, 10_000);
            InRange(noise.Scale, "noise scale", 0.01f, 100_000);
            InRange(noise.Level, "noise level", -100_000, 100_000);
            InRange(noise.Radius ?? 1, "noise radius", 0.01f, 100_000);
            InRange(noise.Falloff, "noise falloff", 0, 1);
            Place(noise.Center);
        }
        if (Stamp is { } stamp)
        {
            if (string.IsNullOrWhiteSpace(stamp.Image)) throw new ArgumentException("A stamp layer needs an image.");
            InRange(stamp.Size, "stamp size", 0.01f, 100_000);
            InRange(stamp.Height, "stamp height", -10_000, 10_000);
            InRange(stamp.Level, "stamp level", -100_000, 100_000);
            InRange(stamp.RotationDegrees, "stamp rotation", -100_000, 100_000);
            InRange(stamp.Falloff, "stamp falloff", 0, 1);
            Place(stamp.Center);
        }
        if (Spline is { } spline)
        {
            if (!Enum.IsDefined(spline.Kind)) throw new ArgumentException($"Unknown terrain spline {spline.Kind}.");
            InRange(spline.Shoulder, "shoulder", 0, 1000);
            InRange(spline.Falloff, "falloff", 0, 1000);
            InRange(spline.Depth, "depth", -1000, 1000);
            InRange(spline.Bank, "bank", 0, 1000);
            InRange(spline.Strength, "strength", 0, 1);
            InRange(spline.PaintMargin, "paint margin", 0, 1000);
            InRange(spline.ClearMargin, "clear margin", 0, 1000);
            InRange(spline.Layer ?? 0, "layer", 0, materials - 1);
        }
        foreach (var brush in Brushes ?? []) InRange(brush.Layer, "layer", 0, materials - 1);

        static void Place(Vector2 center)
        {
            InRange(center.X, "center x", -100_000, 100_000);
            InRange(center.Y, "center z", -100_000, 100_000);
        }

        static void InRange(float value, string name, float min, float max)
        {
            if (!(value >= min && value <= max)) throw new ArgumentException($"{name} must be between {min} and {max}.");
        }
    }

    /// <summary>The layer after the landscape stretched sideways, as <see cref="LandscapeSettings.Resize"/> does with the strokes.</summary>
    internal TerrainEditLayer Stretched(float scale) => this with
    {
        Brushes = Brushes?.Select(brush => brush with { Center = brush.Center * scale, Radius = brush.Radius * scale }).ToArray(),
        Noise = Noise is null ? null : Noise with { Center = Noise.Center * scale, Radius = Noise.Radius * scale, Scale = Noise.Scale * scale },
        Stamp = Stamp is null ? null : Stamp with { Center = Stamp.Center * scale, Size = Stamp.Size * scale },
    };

    /// <summary>The layer with the materials of the terrain in another order; what used one that is gone goes with it.</summary>
    internal TerrainEditLayer Arranged(int[] order) => this with
    {
        Brushes = Brushes?.Select(brush => brush with { Layer = Array.IndexOf(order, brush.Layer) }).Where(brush => brush.Layer >= 0).ToArray(),
        Spline = Spline is { Layer: { } layer } ? Spline with { Layer = Array.IndexOf(order, layer) is >= 0 and var place ? place : null } : Spline,
    };
}

/// <summary>Changes to a list of edit layers; each gives a new list.</summary>
internal static class TerrainEditLayers
{
    public const int Most = 64;

    public static int IndexOf(IReadOnlyList<TerrainEditLayer>? layers, Guid id)
    {
        for (var i = 0; i < (layers?.Count ?? 0); i++)
            if (layers![i].Id == id) return i;
        return -1;
    }

    /// <param name="index">Where it goes, or null for the top.</param>
    public static TerrainEditLayer[] Add(IReadOnlyList<TerrainEditLayer>? layers, TerrainEditLayer layer, int? index = null)
    {
        ArgumentNullException.ThrowIfNull(layer);
        List<TerrainEditLayer> list = [.. layers ?? []];
        if (list.Count == Most) throw new InvalidOperationException($"A terrain has at most {Most} edit layers.");
        if (IndexOf(list, layer.Id) >= 0) throw new ArgumentException($"The terrain already has the edit layer {layer.Id}.");
        list.Insert(Math.Clamp(index ?? list.Count, 0, list.Count), layer);
        return [.. list];
    }

    public static TerrainEditLayer[] Set(IReadOnlyList<TerrainEditLayer>? layers, TerrainEditLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        TerrainEditLayer[] list = [.. layers ?? []];
        list[Find(list, layer.Id)] = layer;
        return list;
    }

    public static TerrainEditLayer[] Move(IReadOnlyList<TerrainEditLayer>? layers, Guid id, int index)
    {
        List<TerrainEditLayer> list = [.. layers ?? []];
        var from = Find(list, id);
        var layer = list[from];
        list.RemoveAt(from);
        list.Insert(Math.Clamp(index, 0, list.Count), layer);
        return [.. list];
    }

    /// <summary>The list without a layer; null when it was the last, as a terrain that never had one.</summary>
    public static TerrainEditLayer[]? Remove(IReadOnlyList<TerrainEditLayer>? layers, Guid id)
    {
        List<TerrainEditLayer> list = [.. layers ?? []];
        list.RemoveAt(Find(list, id));
        return list.Count == 0 ? null : [.. list];
    }

    public static int Find(IReadOnlyList<TerrainEditLayer>? layers, Guid id) =>
        IndexOf(layers, id) is >= 0 and var index ? index : throw new ArgumentException($"The terrain has no edit layer {id}.");
}
