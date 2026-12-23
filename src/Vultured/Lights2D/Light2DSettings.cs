using System.Numerics;

namespace Vultured;

/// <summary>The shape of a 2D light.</summary>
public enum Light2DType
{
    /// <summary>A disc around the node.</summary>
    Point,
    /// <summary>A cone from the node along its local +X.</summary>
    Spot,
    /// <summary>The same light everywhere on its sorting layers: the ambient light of a 2D scene.</summary>
    Global,
    /// <summary>The polygon of <see cref="Light2DSettings.Points"/>, fading over <see cref="Light2DSettings.Radius"/> outside it.</summary>
    Freeform,
    /// <summary>The shape and the colours of an image.</summary>
    Sprite,
}

/// <summary>What a 2D light does to a lit sprite.</summary>
public enum Light2DBlend
{
    /// <summary>Lights the sprite: its colour times the light.</summary>
    Multiply,
    /// <summary>Lies over the sprite, like haze or a glow: the light's own colour is added whatever the sprite's.</summary>
    Additive,
}

/// <summary>What lights the lit sprites and tilemaps of a scene.</summary>
public enum SpriteLighting
{
    /// <summary>The scene's lights, its ambient light and the 2D lights, added together.</summary>
    SceneAndLights2D,
    /// <summary>Only the 2D lights. A sorting layer that none of them reaches is black.</summary>
    Lights2DOnly,
}

/// <summary>
/// A light for lit sprites and tilemaps. It works in the world's XY plane from the node's position, reaches the
/// <see cref="SortingLayers"/> it names, and is stopped by Shadow caster 2D components. It never lights a mesh.
/// </summary>
public sealed record Light2DSettings
{
    /// <summary>The most corners <see cref="Points"/> can have.</summary>
    public const int MaxPoints = 64;

    public bool Enabled { get; init; } = true;
    public Light2DType Type { get; init; }
    public Vector3 Color { get; init; } = Vector3.One;
    /// <summary>At 1 a white light shows a sprite in its own colours.</summary>
    public float Intensity { get; init; } = 1;
    public Light2DBlend Blend { get; init; }
    /// <summary>Where a point or spot light ends, in world units. For a freeform light, how far it spreads outside its outline.</summary>
    public float Radius { get; init; } = 5;
    /// <summary>The fully lit part of a point or spot light, in world units.</summary>
    public float InnerRadius { get; init; }
    /// <summary>How fast the light fades: 1 is even, higher values keep it closer to the centre.</summary>
    public float Falloff { get; init; } = 2;
    /// <summary>Half-angle in radians of the fully lit core of a spot light.</summary>
    public float InnerAngle { get; init; } = 0.35f;
    /// <summary>Half-angle in radians where a spot light ends, up to pi.</summary>
    public float OuterAngle { get; init; } = 0.6f;
    /// <summary>
    /// How far the light is in front of the sprites, for their normal maps: a low light brings the relief out, a high one
    /// flattens it. A sprite without a normal map looks the same at any height.
    /// </summary>
    public float Height { get; init; } = 1;
    /// <summary>The corners of a freeform light in the node's space.</summary>
    public Vector2[] Points { get; init; } = [new(-1, -1), new(1, -1), new(1, 1), new(-1, 1)];
    /// <summary>Asset key of the image or atlas of a sprite light. Its colours and alpha shape the light.</summary>
    public string? Cookie { get; init; }
    /// <summary>Name of a region of <see cref="Cookie"/>. Null uses the whole image.</summary>
    public string? Region { get; init; }
    /// <summary>Pixels of the cookie that make one unit of the node's space.</summary>
    public float PixelsPerUnit { get; init; } = SpriteSettings.DefaultPixelsPerUnit;
    /// <summary>The sorting layers the light reaches. Null reaches all of them.</summary>
    public string[]? SortingLayers { get; init; }
    /// <summary>Lets the Shadow caster 2D components in reach block the light. A global light has no shadows.</summary>
    public bool CastShadows { get; init; } = true;
    /// <summary>Radius of the light source in world units: shadows soften with the distance from what casts them. 0 keeps a sharp edge.</summary>
    public float ShadowSoftness { get; init; } = 0.2f;
    /// <summary>How much light a shadow takes away, from 0 to 1.</summary>
    public float ShadowStrength { get; init; } = 1;

    internal void Validate()
    {
        if (!Enum.IsDefined(Type) || !Enum.IsDefined(Blend)) throw new ArgumentException("Choose a listed type and blend for the 2D light.");
        if (!(Color.X >= 0 && Color.Y >= 0 && Color.Z >= 0 && float.IsFinite(Color.X + Color.Y + Color.Z))) throw new ArgumentException("The 2D light's colour cannot be negative.");
        if (!Positive(Intensity) || !Positive(Radius) || !Positive(InnerRadius) || !Positive(Height) || !Positive(ShadowSoftness))
            throw new ArgumentException("The 2D light's intensity, radii, height and softness cannot be negative.");
        if (!(Falloff is >= 0.1f and <= 16)) throw new ArgumentException("The 2D light's falloff goes from 0.1 to 16.");
        if (!(InnerAngle >= 0 && InnerAngle <= OuterAngle && OuterAngle <= MathF.PI + 1e-4f)) throw new ArgumentException("The 2D light's inner angle goes up to its outer angle, and that up to 180 degrees.");
        if (!(ShadowStrength is >= 0 and <= 1)) throw new ArgumentException("The shadow strength goes from 0 to 1.");
        if (!Positive(PixelsPerUnit) || PixelsPerUnit == 0) throw new ArgumentException("Pixels per unit must be positive.");
        CheckOutline(Points, MaxPoints);

        static bool Positive(float value) => value >= 0 && float.IsFinite(value);
    }

    internal static void CheckOutline(Vector2[]? points, int limit)
    {
        if (points is null || points.Length < 3 || points.Length > limit || points.Any(point => !float.IsFinite(point.X + point.Y)))
            throw new ArgumentException($"An outline needs 3 to {limit} finite corners.");
    }
}

/// <summary>Where a Shadow caster 2D gets its outline.</summary>
public enum ShadowCaster2DShape
{
    /// <summary>The opaque part of the node's Sprite.</summary>
    Sprite,
    /// <summary>The solid tiles of the node's Tilemap.</summary>
    Tilemap,
    /// <summary>The corners of <see cref="ShadowCaster2DSettings.Points"/>.</summary>
    Polygon,
}

/// <summary>Blocks the 2D lights whose reach it is in. It needs a Sprite or a Tilemap on its node, or an outline of its own.</summary>
public sealed record ShadowCaster2DSettings
{
    /// <summary>The most corners <see cref="Points"/> can have.</summary>
    public const int MaxPoints = 256;

    public bool Enabled { get; init; } = true;
    public ShadowCaster2DShape Shape { get; init; }
    /// <summary>The corners of the outline in the node's space, for <see cref="ShadowCaster2DShape.Polygon"/>. It can be concave.</summary>
    public Vector2[] Points { get; init; } = [new(-0.5f, -0.5f), new(0.5f, -0.5f), new(0.5f, 0.5f), new(-0.5f, 0.5f)];
    /// <summary>Texels at least this opaque belong to a sprite's outline.</summary>
    public float AlphaThreshold { get; init; } = 0.5f;
    /// <summary>How far in pixels a sprite's outline may leave the image's edge to have fewer corners.</summary>
    public float Tolerance { get; init; } = 1;
    /// <summary>
    /// Shades the inside of the outline too. When false the light passes over the caster and the shadow starts behind it, so
    /// the sprite that casts it stays lit.
    /// </summary>
    public bool SelfShadow { get; init; }
    /// <summary>The sorting layers the shadow falls on. Null is all of them.</summary>
    public string[]? SortingLayers { get; init; }

    internal void Validate()
    {
        if (!Enum.IsDefined(Shape)) throw new ArgumentException("Choose a listed shape for the shadow caster.");
        if (!(AlphaThreshold is > 0 and <= 1)) throw new ArgumentException("The alpha threshold goes from above 0 to 1.");
        if (!(Tolerance is >= 0 and <= 64)) throw new ArgumentException("The outline tolerance goes from 0 to 64 pixels.");
        Light2DSettings.CheckOutline(Points, MaxPoints);
    }
}
