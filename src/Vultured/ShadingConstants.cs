using System.Numerics;

namespace Vultured;

/// <summary>
/// The toon, layer, relief and texture mapping constants of a surface as the web player's mesh shader reads them, from the same settings
/// and with the same limits as the desktop renderer's object constants.
/// </summary>
internal static class ShadingConstants
{
    /// <summary>Ramp selector (<see cref="ToonMath.Ramp"/>), sun visibility threshold, specular strength, rim strength.</summary>
    internal static Vector4 Toon(SurfaceSettings surface, bool hasRamp) => new(
        ToonMath.Ramp(surface.ShadingModel, hasRamp, surface.ToonBands), Math.Clamp(surface.ToonShadowThreshold, 0, 1),
        Math.Max(0, surface.ToonSpecularStrength), Math.Max(0, surface.ToonRimStrength));

    /// <summary>
    /// Clear coat amount and roughness, the dielectric reflectance of the index of refraction, and 1 when the surface
    /// takes the layered lighting path. As on desktop, only lit surfaces with a lighting layer take it.
    /// </summary>
    internal static Vector4 Coat(SurfaceSettings surface)
    {
        if (surface is not { ShadingModel: ShadingModel.Lit, Layers: { HasLightingLayers: true } layers }) return default;
        var ior = Math.Clamp(layers.IndexOfRefraction, 1, 65504);
        var reflectance = (ior - 1) / (ior + 1);
        return new(Math.Clamp(layers.ClearCoat, 0, 1), Math.Clamp(layers.ClearCoatRoughness, 0, 1), reflectance * reflectance, 1);
    }

    /// <summary>Sheen colour and roughness of a layered surface; zero otherwise.</summary>
    internal static Vector4 Sheen(SurfaceSettings surface) => Coat(surface).W == 0 ? default
        : new(Vector3.Clamp(surface.Layers!.SheenColor, Vector3.Zero, Vector3.One), Math.Clamp(surface.Layers.SheenRoughness, 0, 1));

    /// <summary>
    /// <see cref="DisplacementSettings.Pack"/> without tessellation: height scale, mid level, and 1 for parallax in W
    /// (zero without a height map or a mode). WebGPU has no tessellation and the web pass writes no parallax depth.
    /// </summary>
    internal static Vector4 Relief(SurfaceSettings surface, bool hasHeightMap)
    {
        if (surface.Projection != TextureProjection.Uv) return default;
        var packed = new DisplacementSettings
        {
            Mode = surface.DisplacementMode, HeightScale = surface.HeightScale, MidLevel = surface.HeightMidLevel,
        }.Pack(hasHeightMap, supportsTessellation: false);
        return packed.W == 0 ? default : packed with { Z = 0, W = 1 };
    }

    /// <summary>The surface's UV transform and projection after <paramref name="seconds"/> of the scene's time.</summary>
    internal static TextureMapping Mapping(SurfaceSettings surface, double seconds) => TextureMapping.Pack(surface.BaseUv,
        surface.OwnNormalUv, surface.Projection, surface.TriplanarScale, surface.TriplanarSharpness, seconds, surface.VertexColors);
}
