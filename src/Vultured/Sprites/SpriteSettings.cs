using System.Numerics;

namespace Vultured;

/// <summary>How a sprite fills its <see cref="SpriteSettings.Size"/>.</summary>
public enum SpriteDrawMode
{
    /// <summary>The region at its own size; <see cref="SpriteSettings.Size"/> is not used.</summary>
    Simple,
    /// <summary>Nine-slice: the corners keep their size and the edges and the centre stretch.</summary>
    Sliced,
    /// <summary>The region repeats. With borders the corners keep their size and the edges and the centre repeat.</summary>
    Tiled,
}

/// <summary>How a sprite joins the picture behind it.</summary>
public enum SpriteBlend
{
    /// <summary>Covers it, as far as the image is opaque.</summary>
    Alpha,
    /// <summary>Adds to it, like a halo or a shaft of light.</summary>
    Additive,
}

/// <summary>What orders sprites of the same sorting layer and order.</summary>
public enum SpriteSortMode
{
    /// <summary>Distance along the camera's view, farthest first.</summary>
    Depth,
    /// <summary>World height, highest first: in a top-down game a character lower on the screen stands in front.</summary>
    Y,
}

/// <summary>A flat image in the node's XY plane, facing +Z. A script changes it by assigning new settings, or through <c>App.GetSprite</c>.</summary>
public sealed record SpriteSettings
{
    public const float DefaultPixelsPerUnit = 100;

    public bool Enabled { get; init; } = true;
    /// <summary>Asset key of an image or an atlas. Null draws a tinted rectangle one unit wide.</summary>
    public string? Texture { get; init; }
    /// <summary>Name of a region of the texture (<see cref="SpriteSheet"/>). Null shows the whole texture.</summary>
    public string? Region { get; init; }
    /// <summary>Tangent-space normal map with the same layout as the texture, for a lit sprite.</summary>
    public string? NormalMap { get; init; }
    public Vector4 Tint { get; init; } = Vector4.One;
    /// <summary>Mirrors the image left to right, about the pivot.</summary>
    public bool FlipX { get; init; }
    /// <summary>Mirrors the image top to bottom, about the pivot.</summary>
    public bool FlipY { get; init; }
    /// <summary>The point that sits on the node, from (0, 0) at the bottom left to (1, 1). Null uses the region's pivot, or the centre.</summary>
    public Vector2? Pivot { get; init; }
    /// <summary>Texture pixels that make one world unit.</summary>
    public float PixelsPerUnit { get; init; } = DefaultPixelsPerUnit;
    /// <summary>One of the project's <see cref="SortingLayers"/>.</summary>
    public string SortingLayer { get; init; } = SortingLayers.Default;
    /// <summary>Position within the sorting layer: higher values are drawn in front.</summary>
    public short OrderInLayer { get; init; }
    /// <summary>
    /// Takes the 2D lights of its sorting layer and, unless <see cref="SceneRendering.SpriteLighting"/> leaves them out, the
    /// scene's lights and shadows. An unlit sprite shows its own colours.
    /// </summary>
    public bool Lit { get; init; }
    public float NormalStrength { get; init; } = 1;
    public SpriteBlend Blend { get; init; }
    /// <summary>
    /// Light the sprite gives off in the dark too, multiplied by <see cref="EmissionMap"/>. Above 1 it glows with bloom. It
    /// shows the sprite and lights nothing around it.
    /// </summary>
    public Vector3 Emission { get; init; }
    /// <summary>Colours of the emission, with the same layout as the texture: black gives off nothing. Null uses the texture's own.</summary>
    public string? EmissionMap { get; init; }
    public SpriteDrawMode Mode { get; init; }
    /// <summary>Width and height in world units for the Sliced and Tiled modes. Zero uses the region's own size.</summary>
    public Vector2 Size { get; init; }
    /// <summary>Nine-slice borders in pixels: left, top, right, bottom. Null uses the region's.</summary>
    public Vector4? Borders { get; init; }
    /// <summary>
    /// How far the sprite moves on the screen when the camera moves, on each axis: 1 with the world, 0 stays with the camera
    /// like a distant sky, and more than 1 passes by faster, like something close. The sprite is where its node is while
    /// the camera is over the world's origin.
    /// </summary>
    public Vector2 Parallax { get; init; } = Vector2.One;

    internal void Validate()
    {
        if (!Enum.IsDefined(Mode) || !Enum.IsDefined(Blend)) throw new ArgumentException("Choose a listed sprite mode and blend.");
        if (!(Emission.X >= 0 && Emission.Y >= 0 && Emission.Z >= 0 && float.IsFinite(Emission.X + Emission.Y + Emission.Z))) throw new ArgumentException("The sprite's emission cannot be negative.");
        if (!float.IsFinite(PixelsPerUnit) || PixelsPerUnit <= 0) throw new ArgumentException("Pixels per unit must be positive.");
        if (!(Size.X >= 0 && Size.Y >= 0) || !float.IsFinite(Size.X + Size.Y)) throw new ArgumentException("The sprite size cannot be negative.");
        if (Pivot is { } pivot && !float.IsFinite(pivot.X + pivot.Y)) throw new ArgumentException("The sprite pivot must be finite.");
        if (Borders is { } borders && !(borders.X >= 0 && borders.Y >= 0 && borders.Z >= 0 && borders.W >= 0 && float.IsFinite(borders.X + borders.Y + borders.Z + borders.W)))
            throw new ArgumentException("Sprite borders cannot be negative.");
        if (!float.IsFinite(NormalStrength) || NormalStrength < 0) throw new ArgumentException("Normal strength cannot be negative.");
        if (!(Tint.X >= 0 && Tint.Y >= 0 && Tint.Z >= 0 && Tint.W is >= 0 and <= 1) || !float.IsFinite(Tint.X + Tint.Y + Tint.Z))
            throw new ArgumentException("The sprite tint cannot be negative, and its alpha is at most 1.");
        if (!float.IsFinite(Parallax.X) || !float.IsFinite(Parallax.Y)) throw new ArgumentException("The sprite's parallax must be finite.");
        if (string.IsNullOrWhiteSpace(SortingLayer)) throw new ArgumentException("Name a sorting layer.");
    }
}
