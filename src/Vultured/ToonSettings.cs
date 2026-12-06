using System.Numerics;

namespace Vultured;

public enum ShadingModel { Lit, Toon }

/// <summary>Independent switches for mesh hulls and the depth/normal outline post-process.</summary>
public sealed class OutlineSettings
{
    internal static readonly Vector4 DefaultColor = new(0.012f, 0.008f, 0.025f, 1f);
    public bool InvertedHull { get; set; }
    public bool ScreenSpace { get; set; }
    public int Thickness { get; set; } = 1;
    public Vector4 Color { get; set; } = DefaultColor;
    public float DepthThreshold { get; set; } = 0.025f;
    public float NormalThreshold { get; set; } = 0.24f;

    internal bool HasScreenPass => ScreenSpace && Thickness > 0 && Color.W > 0;
    internal Vector4 Parameters => new(
        ToonMath.Width(Thickness), Math.Clamp(DepthThreshold, 0.001f, 1f),
        Math.Clamp(NormalThreshold, 0.01f, 2f), 0);
}

internal static class ToonMath
{
    internal const float MaxWidth = 12f;

    internal static float Width(float pixels) => float.IsFinite(pixels) ? Math.Clamp(pixels, 0, MaxWidth) : 0;

    internal static Frustum HullFrustum(Matrix4x4 viewProjection, uint width, uint height)
    {
        // A hull can enter the viewport when its original mesh is just outside the side planes.
        var sx = width / (width + 2 * MaxWidth);
        var sy = height / (height + 2 * MaxWidth);
        return new Frustum(viewProjection * Matrix4x4.CreateScale(sx, sy, 1));
    }

    // Positive counts select an analytic ramp. Zero selects the bound texture. Negative selects Lit.
    internal static float Ramp(ShadingModel model, bool useTexture, int bands) =>
        model != ShadingModel.Toon ? -1 : useTexture ? 0 : Math.Clamp(bands, 2, 16);
}
