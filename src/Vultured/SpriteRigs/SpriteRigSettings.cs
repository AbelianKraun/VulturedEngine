using System.Numerics;

namespace Vultured;

/// <summary>What one part of a <see cref="SpriteRig"/> shows on this character, in place of what the rig and its clips say.</summary>
public sealed record SpriteRigPartSettings
{
    /// <summary>The name of the part.</summary>
    public string Part { get; init; } = "";
    /// <summary>One of the part's sprites or a region of the texture. Empty shows none, and null leaves the choice to the rig and the clips.</summary>
    public string? Sprite { get; init; }
    /// <summary>The place in the drawing order, or null for the rig's and the clips'.</summary>
    public int? Order { get; init; }
    public Vector4 Tint { get; init; } = Vector4.One;

    internal bool IsDefault => Sprite is null && Order is null && Tint == Vector4.One;
}

/// <summary>
/// A character of several sprites that bend with 2D bones, from a <c>.rig2d</c> asset (<see cref="SpriteRigAsset"/>). The bones
/// are nodes below this one, and an Animator on the same node plays the rig's clips. A script reaches it with
/// <c>App.GetSpriteRig(node)</c>.
/// </summary>
public sealed record SpriteRigSettings
{
    public bool Enabled { get; init; } = true;
    /// <summary>The <c>.rig2d</c> asset, relative to Assets.</summary>
    public string? Rig { get; init; }
    /// <summary>An image or atlas with the same regions as the rig's, for a character of other colours. Null uses the rig's.</summary>
    public string? Texture { get; init; }
    public Vector4 Tint { get; init; } = Vector4.One;
    /// <summary>One of the project's <see cref="SortingLayers"/>. The whole character sorts as one sprite.</summary>
    public string SortingLayer { get; init; } = SortingLayers.Default;
    /// <summary>Position within the sorting layer: higher values are drawn in front.</summary>
    public short OrderInLayer { get; init; }
    /// <summary>Takes lights and 2D lights, as <see cref="SpriteSettings.Lit"/>.</summary>
    public bool Lit { get; init; }
    public float NormalStrength { get; init; } = 1;
    /// <summary>Light the character gives off in the dark too, multiplied by the rig's emission map.</summary>
    public Vector3 Emission { get; init; }
    public SpriteBlend Blend { get; init; }
    /// <summary>What single parts show in place of the rig's sprites, such as equipment.</summary>
    public SpriteRigPartSettings[] Parts { get; init; } = [];

    internal void Validate()
    {
        Look(null).Validate();
        if (Parts is null) throw new ArgumentException("The parts cannot be null.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in Parts)
        {
            if (string.IsNullOrWhiteSpace(part?.Part) || !seen.Add(part.Part)) throw new ArgumentException($"Name each part once; '{part?.Part}' does not work.");
            if (!(part.Tint.X >= 0 && part.Tint.Y >= 0 && part.Tint.Z >= 0 && part.Tint.W is >= 0 and <= 1) || !float.IsFinite(part.Tint.X + part.Tint.Y + part.Tint.Z))
                throw new ArgumentException($"The tint of part '{part.Part}' cannot be negative, and its alpha is at most 1.");
        }
    }

    /// <summary>These settings as a sprite's, which is how the rig sorts, takes light and blends.</summary>
    internal SpriteSettings Look(SpriteRigAsset? rig) => new()
    {
        Enabled = Enabled, Texture = Texture ?? rig?.Texture, NormalMap = rig?.NormalMap, EmissionMap = rig?.EmissionMap, Tint = Tint,
        PixelsPerUnit = rig?.PixelsPerUnit ?? SpriteSettings.DefaultPixelsPerUnit, SortingLayer = SortingLayer, OrderInLayer = OrderInLayer,
        Lit = Lit, NormalStrength = NormalStrength, Emission = Emission, Blend = Blend,
    };
}
