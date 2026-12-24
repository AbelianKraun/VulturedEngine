using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>
/// The values the water shaders read for one surface (the push constants of water.glsl), shared by the desktop renderer
/// and the web player.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct WaterSurfaceUniforms(
    Vector4 OriginAndTime, Vector4 RippleGrid, Vector4 Absorption, Vector4 DeepColor, Vector4 Flow, Vector4 Shore,
    Vector4 Medium, Vector4 View)
{
    // RippleGrid.W: how the shaders place and shade the surface.
    internal const float OpenOcean = 0, CurrentOrStill = 1, OceanInShape = 2;

    /// <summary>Still and flowing water mirrors the screen when its settings ask for it; oceans reflect only the sky.</summary>
    internal static bool ReflectsScreen(WaterBody body, bool open) =>
        !open && !body.HasOceanWaves && body.Current.ScreenReflections;

    // View.X: where the camera is to this water.
    internal const float Outside = 0, Crossing = 1, Submerged = 2;

    /// <summary>
    /// The surface's values; <paramref name="oceanCenter"/> is the camera snapped to the open ocean's grid and
    /// <paramref name="view"/> the water the camera is in.
    /// </summary>
    internal static WaterSurfaceUniforms For(WaterBody body, bool open, Vector2 oceanCenter, UnderwaterView view = default)
    {
        var settings = body.Current;
        var under = settings.Underwater;
        var oceanWaves = body.HasOceanWaves;
        return new WaterSurfaceUniforms(
            new Vector4(oceanCenter, body.Elevation, (float)body.Seconds),
            new Vector4(body.Ripples.Origin, 1 / body.Ripples.Spacing, open ? OpenOcean : oceanWaves ? OceanInShape : CurrentOrStill),
            new Vector4(settings.Absorption, settings.NormalTiling),
            new Vector4(settings.DeepColor, settings.Waves == WaterWaves.Flow ? settings.FlowDistance : 0),
            new Vector4(WaterFlow.Phases(body.Seconds * settings.FlowRate), oceanWaves ? (float)settings.Preset : 0),
            new Vector4(settings.ShoreBlend, ReflectsScreen(body, open) ? 1 : 0, settings.RainRipples ? 1 : 0, settings.Roughness),
            new Vector4(settings.Absorption * under.Density, under.LightFade),
            new Vector4(view.Body != body ? Outside : view.Crossing ? Crossing : Submerged, under.GodRays, under.Distortion, under.Particles));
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

