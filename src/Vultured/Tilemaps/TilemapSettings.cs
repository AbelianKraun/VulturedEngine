using System.Numerics;

namespace Vultured;

/// <summary>One sheet of tiles of a map. Layers draw by sorting layer and order, among the sprites.</summary>
public sealed record TilemapLayer
{
    public string Name { get; init; } = "Layer";
    public bool Visible { get; init; } = true;
    /// <summary>One of the project's <see cref="SortingLayers"/>.</summary>
    public string SortingLayer { get; init; } = SortingLayers.Default;
    /// <summary>Position within the sorting layer: higher values are drawn in front. A sprite with the same values is drawn in front of the tiles.</summary>
    public short OrderInLayer { get; init; }
    public Vector4 Tint { get; init; } = Vector4.One;
    /// <summary>Takes the scene's lights, the 2D lights of its sorting layer and their shadows. An unlit layer shows its own colours.</summary>
    public bool Lit { get; init; }
    public float NormalStrength { get; init; } = 1;
    /// <summary>Whether the tiles' collision shapes stop things. It does not depend on <see cref="Visible"/>.</summary>
    public bool Collision { get; init; } = true;
    public TileGrid Tiles { get; init; } = TileGrid.Empty;
}

/// <summary>
/// A rectangular grid of tiles in the node's XY plane, facing +Z. A script changes it through <c>App.GetTilemap</c>, or by
/// assigning new settings.
/// </summary>
public sealed record TilemapSettings
{
    public const int MaxLayers = 32;

    public bool Enabled { get; init; } = true;
    /// <summary>Asset key of a <see cref="Vultured.Tileset"/>.</summary>
    public string? Tileset { get; init; }
    /// <summary>Width and height of a cell in the node's units.</summary>
    public Vector2 CellSize { get; init; } = Vector2.One;
    public TilemapLayer[] Layers { get; init; } = [new()];
    /// <summary>The physics layer of the tiles' colliders, 0 to 31.</summary>
    public int CollisionLayer { get; init; }
    /// <summary>Thickness of the colliders along Z, centred on the map.</summary>
    public float CollisionDepth { get; init; } = 1;
    public float Friction { get; init; } = 0.6f;
    public float Restitution { get; init; }
    /// <summary>Changes which cell shows which variant.</summary>
    public int Seed { get; init; }

    internal (TileCell Min, TileCell Max)? Bounds()
    {
        (TileCell Min, TileCell Max)? all = null;
        foreach (var layer in Layers)
            if (layer.Tiles.Bounds is { } own)
                all = all is not { } sum ? own : (new(Math.Min(sum.Min.X, own.Min.X), Math.Min(sum.Min.Y, own.Min.Y)),
                    new(Math.Max(sum.Max.X, own.Max.X), Math.Max(sum.Max.Y, own.Max.Y)));
        return all;
    }

    internal void Validate()
    {
        if (!(CellSize.X >= 0.001f && CellSize.Y >= 0.001f) || !float.IsFinite(CellSize.X + CellSize.Y)) throw new ArgumentException("The cell size must be at least 0.001.");
        if (CollisionLayer is < 0 or > 31) throw new ArgumentException("The collision layer goes from 0 to 31.");
        if (!(CollisionDepth >= 0.001f) || !float.IsFinite(CollisionDepth)) throw new ArgumentException("The collision depth must be at least 0.001.");
        if (!(Friction >= 0) || !float.IsFinite(Friction)) throw new ArgumentException("Friction cannot be negative.");
        if (!(Restitution is >= 0 and <= 1)) throw new ArgumentException("Restitution goes from 0 to 1.");
        if (Layers is null || Layers.Length > MaxLayers) throw new ArgumentException($"A tilemap has up to {MaxLayers} layers.");
        foreach (var layer in Layers)
        {
            if (layer?.Tiles is null) throw new ArgumentException("A tilemap layer cannot be null.");
            if (string.IsNullOrWhiteSpace(layer.Name)) throw new ArgumentException("Name every tilemap layer.");
            if (string.IsNullOrWhiteSpace(layer.SortingLayer)) throw new ArgumentException("Name a sorting layer.");
            if (!float.IsFinite(layer.NormalStrength) || layer.NormalStrength < 0) throw new ArgumentException("Normal strength cannot be negative.");
            if (!(layer.Tint.X >= 0 && layer.Tint.Y >= 0 && layer.Tint.Z >= 0 && layer.Tint.W is >= 0 and <= 1) || !float.IsFinite(layer.Tint.X + layer.Tint.Y + layer.Tint.Z))
                throw new ArgumentException("The tint cannot be negative, and its alpha is at most 1.");
        }
    }
}
