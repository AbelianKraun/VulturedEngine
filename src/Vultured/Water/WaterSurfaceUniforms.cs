using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>
/// The values the water shaders read for one surface (the push constants of water.glsl), shared by the desktop renderer
/// and the web player.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct WaterSurfaceUniforms(
    Vector4 OriginAndTime, Vector4 RippleGrid, Vector4 Absorption, Vector4 DeepColor, Vector4 Flow, Vector4 Shore)
{
    // RippleGrid.W: how the shaders place and shade the surface.
    internal const float OpenOcean = 0, CurrentOrStill = 1, OceanInShape = 2;

    /// <summary>Still and flowing water mirrors the screen when its settings ask for it; oceans reflect only the sky.</summary>
    internal static bool ReflectsScreen(WaterBody body, bool open) =>
        !open && !body.HasOceanWaves && body.Current.ScreenReflections;

    /// <summary>The surface's values; <paramref name="oceanCenter"/> is the camera snapped to the open ocean's grid.</summary>
    internal static WaterSurfaceUniforms For(WaterBody body, bool open, Vector2 oceanCenter)
    {
        var settings = body.Current;
        var oceanWaves = body.HasOceanWaves;
        return new WaterSurfaceUniforms(
            new Vector4(oceanCenter, body.Elevation, (float)body.Seconds),
            new Vector4(body.Ripples.Origin, 1 / body.Ripples.Spacing, open ? OpenOcean : oceanWaves ? OceanInShape : CurrentOrStill),
            new Vector4(settings.Absorption, settings.NormalTiling),
            new Vector4(settings.DeepColor, settings.Waves == WaterWaves.Flow ? settings.FlowDistance : 0),
            new Vector4(WaterFlow.Phases(body.Seconds * settings.FlowRate), oceanWaves ? (float)settings.Preset : 0),
            new Vector4(settings.ShoreBlend, ReflectsScreen(body, open) ? 1 : 0, settings.RainRipples ? 1 : 0, settings.Roughness));
    }

    /// <summary>The camera snapped to the open ocean's grid, and the grid level that reaches the far plane.</summary>
    internal static (Vector2 Center, int Level) OceanPlacement(Vector3 camera, float far)
    {
        var center = new Vector2(MathF.Floor(camera.X / OceanGrid.NearSpacing), MathF.Floor(camera.Z / OceanGrid.NearSpacing))
            * OceanGrid.NearSpacing;
        var level = 0;
        var reach = OceanGrid.HalfWidth * OceanGrid.NearSpacing;
        while (level < OceanGrid.Levels - 1 && reach < far + 4)
        {
            level++;
            reach *= 2;
        }
        return (center, level);
    }
}

/// <summary>
/// A wet-mask decal (<see cref="WaterBody.WetShoreDecal"/>) as the web mesh shader reads it: the layout and values of
/// the desktop projected decal for a <see cref="DecalMask"/> other than paint.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct WetMask(Matrix4x4 WorldToBox, Vector4 Tint, Vector4 Surface, Vector4 Fade, Vector4 Maps)
{
    internal static WetMask? From(Matrix4x4 transform, DecalSettings settings)
    {
        var inverse = default(Matrix4x4);
        if (!DecalProjection.ValidSize(settings.Size) || !Matrix4x4.Invert(Matrix4x4.CreateScale(settings.Size) * transform, out inverse))
            return null;
        var angle = DecalProjection.AngleCosines(settings.AngleStart, settings.AngleEnd);
        return new WetMask(inverse, settings.Tint,
            new Vector4(settings.Blend, settings.AlbedoWeight, settings.Roughness, settings.Metallic),
            new Vector4(angle.X, angle.Y, Math.Clamp(settings.FadeStart, 0, Math.Max(0, settings.FadeEnd - 0.001f)), settings.FadeEnd),
            new Vector4(-1, -1, settings.NormalStrength, (float)settings.Mask));
    }

    /// <summary>The world box the mask soaks.</summary>
    internal Aabb Bounds => Matrix4x4.Invert(WorldToBox, out var box)
        ? new Aabb(new Vector3(-0.5f), new Vector3(0.5f)).Transform(box) : default;

    /// <summary>In view and nearer than its fade end, as the desktop culls decals.</summary>
    internal bool Visible(Frustum view, Vector3 camera)
    {
        var bounds = Bounds;
        return view.Intersects(bounds) && (Fade.W <= 0 || bounds.DistanceSquared(camera) < Fade.W * Fade.W);
    }
}
