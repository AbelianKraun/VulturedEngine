using System.Numerics;

namespace Vultured;

/// <summary>Optional PBR layers. Amounts and colours are linear; lengths are in world units unless specified.</summary>
public sealed record MaterialLayers
{
    public float ClearCoat { get; init; }
    public float ClearCoatRoughness { get; init; }
    public float ClearCoatNormalStrength { get; init; } = 1;
    public Vector3 SheenColor { get; init; }
    public float SheenRoughness { get; init; }
    public float Anisotropy { get; init; }
    /// <summary>Direction in the mesh tangent frame, in radians.</summary>
    public float AnisotropyRotation { get; init; }
    public float Transmission { get; init; }
    /// <summary>Use diffuse backlighting instead of sampling the opaque scene.</summary>
    public bool ThinTransmission { get; init; }
    public float Thickness { get; init; }
    public float IndexOfRefraction { get; init; } = 1.5f;
    public Vector3 AttenuationColor { get; init; } = Vector3.One;
    public float AttenuationDistance { get; init; } = float.MaxValue;
    public float Iridescence { get; init; }
    public float IridescenceIndexOfRefraction { get; init; } = 1.3f;
    public float IridescenceThicknessMinimum { get; init; } = 100;
    public float IridescenceThicknessMaximum { get; init; } = 400;
    public bool Subsurface { get; init; }
    public bool DoubleSided { get; init; }
    internal bool ObjectSpaceThickness { get; init; }

    internal static MaterialLayers Default { get; } = new();
    internal bool Refracts => Transmission > 0 && !ThinTransmission;
    internal bool HasLightingLayers => ClearCoat > 0 || SheenColor != Vector3.Zero || Anisotropy != 0
        || Transmission > 0 || Iridescence > 0 || DoubleSided || IndexOfRefraction != 1.5f;

    // 10 bits per linear RGB channel, matched by unpack in surface_lighting.glsl.
    internal static uint PackAttenuation(Vector3 color)
    {
        static uint Encode(float value) => (uint)MathF.Round(Math.Clamp(value, 0, 1) * 1023);
        return Encode(color.X) | (Encode(color.Y) << 10) | (Encode(color.Z) << 20);
    }

    // Store distance logarithmically so the half-float covers small and large volumes.
    internal static uint PackRefraction(float ior, float distance) =>
        BitConverter.HalfToUInt16Bits((Half)Math.Clamp(ior, 1, 65504))
        | ((uint)BitConverter.HalfToUInt16Bits((Half)MathF.Log2(Math.Max(distance, float.Epsilon))) << 16);
}

#if !VULTURED_BROWSER
/// <summary>Maps in glTF channel order. Load only sheen colour in sRGB; all other maps are linear.</summary>
public sealed record MaterialLayerMaps(
    Texture? ClearCoat = null, Texture? ClearCoatRoughness = null, Texture? ClearCoatNormal = null,
    Texture? SheenColor = null, Texture? SheenRoughness = null, Texture? Anisotropy = null,
    Texture? Transmission = null, Texture? Thickness = null,
    Texture? Iridescence = null, Texture? IridescenceThickness = null)
{
    internal const int Count = 10;
}
#endif
