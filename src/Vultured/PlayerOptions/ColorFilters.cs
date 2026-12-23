using System.Numerics;

namespace Vultured;

/// <summary>
/// The colour change of a <see cref="ColorFilter"/> in linear light, as the tone map passes add it: every channel gains
/// a share of its difference to two others. That leaves greys as they are, and zeros leave the whole picture as it is.
/// </summary>
/// <param name="Red">What red takes of green minus red, then of blue minus red.</param>
/// <param name="Green">What green takes of red minus green, then of blue minus green.</param>
/// <param name="Blue">What blue takes of red minus blue, then of green minus blue.</param>
internal readonly record struct ColorFilterShift(Vector2 Red, Vector2 Green, Vector2 Blue)
{
    // Rows of Machado, Oliveira and Fernandes 2009 at full severity: what a player with the deficiency sees of a linear colour.
    private static readonly Vector3[] Protanopia = [new(0.152286f, 1.052583f, -0.204868f), new(0.114503f, 0.786281f, 0.099216f), new(-0.003882f, -0.048116f, 1.051998f)];
    private static readonly Vector3[] Deuteranopia = [new(0.367322f, 0.860646f, -0.227968f), new(0.280085f, 0.672501f, 0.047413f), new(-0.011820f, 0.042940f, 0.968881f)];
    private static readonly Vector3[] Tritanopia = [new(1.255528f, -0.076749f, -0.178779f), new(-0.078411f, 0.930809f, 0.147602f), new(0.004733f, 0.691367f, 0.303900f)];

    // Where the light a player misses goes: into the channels they see.
    private static readonly Vector3[] AwayFromRed = [Vector3.Zero, new(0.7f, 1, 0), new(0.7f, 0, 1)];
    private static readonly Vector3[] AwayFromBlue = [new(1, 0, 0.7f), new(0, 1, 0.7f), Vector3.Zero];

    /// <summary>What a player with the deficiency sees of <paramref name="color"/>.</summary>
    internal static Vector3 Simulate(ColorFilter kind, Vector3 color)
    {
        if (kind == ColorFilter.None) return color;
        var sight = Sight(kind);
        return new(Vector3.Dot(sight[0], color), Vector3.Dot(sight[1], color), Vector3.Dot(sight[2], color));
    }

    private static Vector3[] Sight(ColorFilter kind) => kind switch
    {
        ColorFilter.Protanopia => Protanopia,
        ColorFilter.Deuteranopia => Deuteranopia,
        _ => Tritanopia,
    };

    internal static ColorFilterShift Create(ColorFilter kind, float strength)
    {
        if (kind == ColorFilter.None || strength <= 0) return default;
        var sight = Sight(kind);
        var spread = kind == ColorFilter.Tritanopia ? AwayFromBlue : AwayFromRed;
        // What the player misses, colour minus sight, spread over the channels.
        var (red, green, blue) = (Row(spread[0]), Row(spread[1]), Row(spread[2]));
        return new(new(red.Y, red.Z), new(green.X, green.Z), new(blue.X, blue.Y));

        Vector3 Row(Vector3 shares) => strength * (shares.X * (Vector3.UnitX - sight[0]) + shares.Y * (Vector3.UnitY - sight[1])
            + shares.Z * (Vector3.UnitZ - sight[2]));
    }

    /// <summary>The shaders' arithmetic.</summary>
    internal Vector3 Apply(Vector3 c) => new(
        c.X + Red.X * (c.Y - c.X) + Red.Y * (c.Z - c.X),
        c.Y + Green.X * (c.X - c.Y) + Green.Y * (c.Z - c.Y),
        c.Z + Blue.X * (c.X - c.Z) + Blue.Y * (c.Y - c.Z));
}
