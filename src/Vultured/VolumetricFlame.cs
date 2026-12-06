using System.Numerics;

namespace Vultured;

/// <summary>
/// A raymarched fire volume standing on <see cref="Position"/>. <see cref="FlameRenderer"/> draws it inside
/// its <see cref="Bounds"/>; <see cref="Update"/> advances its animation and the optional point light.
/// </summary>
public sealed class VolumetricFlame
{
    /// <summary>The proxy box is this many radii wide on each side of the axis; flame.vert and flame.frag repeat it.</summary>
    public const float BoundsScale = 1.5f;

    /// <summary>Brightness range of <see cref="Brightness"/>: the flame never goes dark or blows out.</summary>
    public const float MinBrightness = 0.7f;
    public const float MaxBrightness = 1.15f;

    /// <summary>Centre of the flame's base.</summary>
    public Vector3 Position { get; set; }

    /// <summary>Radius of the base in metres.</summary>
    public float Radius { get; set; } = 0.35f;

    /// <summary>Distance from the base to the tip in metres.</summary>
    public float Height { get; set; } = 1.6f;

    /// <summary>Emission scale. Values above 1 give HDR colours that feed the bloom.</summary>
    public float Intensity { get; set; } = 12f;

    /// <summary>View-space distance over which flame density fades near opaque surfaces. Zero disables the fade.</summary>
    public float SoftnessDistance { get; set; } = 0.1f;

    /// <summary>Temperature of the hottest part in kelvin. Cooler parts fall towards deep red.</summary>
    public float Temperature { get; set; } = 2600f;

    /// <summary>Rate the noise rises and churns; 1 is a calm campfire.</summary>
    public float TurbulenceSpeed { get; set; } = 1f;

    /// <summary>Offsets the flicker, so two flames side by side don't pulse together.</summary>
    public float Seed { get; set; }

    /// <summary>Peak brightness of the point light the flame drives, as a multiple of its colour.</summary>
    public float LightIntensity { get; set; } = 8f;

    public float LightRange { get; set; } = 7f;

    /// <summary>Index into <see cref="Scene.PointLights"/> of the light this flame drives, or -1 for none.</summary>
    public int LightIndex { get; set; } = -1;

    /// <summary>Seconds of animation, set by <see cref="Update"/>.</summary>
    public float Time { get; private set; }

    /// <summary>Axis-aligned box the renderer rasterizes; the flame is wholly inside it.</summary>
    public (Vector3 Min, Vector3 Max) Bounds
    {
        get
        {
            var half = Radius * BoundsScale;
            return (Position + new Vector3(-half, 0, -half), Position + new Vector3(half, Height, half));
        }
    }

    public void Update(float time) => Time = time;

    /// <summary>Flicker in [0, 1]: a few incommensurate sines, so it never visibly repeats.</summary>
    public static float Flicker(float time, float seed)
    {
        var sum = 0.5f * MathF.Sin(time * 7.3f + seed)
            + 0.3f * MathF.Sin(time * 11.7f + seed * 2.3f + 1.7f)
            + 0.2f * MathF.Sin(time * 23.9f + seed * 3.7f + 4.1f);
        return 0.5f + 0.5f * sum;
    }

    /// <summary>Intensity multiplier at the flame's current time, in [<see cref="MinBrightness"/>, <see cref="MaxBrightness"/>].</summary>
    public float Brightness => MinBrightness + (MaxBrightness - MinBrightness) * Flicker(Time, Seed);

    /// <summary>The point light for the current time: the flame's colour, scaled by the same flicker as the visuals.</summary>
    public PointLight CreateLight() =>
        new(Position + new Vector3(0, Height * 0.35f, 0), ColorFromKelvin(Temperature) * (LightIntensity * Brightness), LightRange);

    /// <summary>Linear RGB of a blackbody at <paramref name="kelvin"/>, normalised so the largest channel is 1.</summary>
    public static Vector3 ColorFromKelvin(float kelvin)
    {
        var t = Math.Clamp(kelvin, 1000f, 12000f) / 100f;
        var r = t <= 66 ? 1f : 1.29293f * MathF.Pow(t - 60, -0.1332f);
        var g = t <= 66 ? 0.39008f * MathF.Log(t) - 0.63184f : 1.12998f * MathF.Pow(t - 60, -0.0755f);
        var b = t >= 66 ? 1f : t <= 19 ? 0f : 0.5432f * MathF.Log(t - 10) - 1.19625f;
        var srgb = new Vector3(Math.Clamp(r, 0, 1), Math.Clamp(g, 0, 1), Math.Clamp(b, 0, 1));
        return new Vector3(MathF.Pow(srgb.X, 2.2f), MathF.Pow(srgb.Y, 2.2f), MathF.Pow(srgb.Z, 2.2f));
    }
}
