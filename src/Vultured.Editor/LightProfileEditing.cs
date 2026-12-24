using System.Numerics;

namespace Vultured.Editor;

/// <summary>How the editor checks, describes and draws the photometric profile of a light.</summary>
internal static class LightProfileEditing
{
    public static void Check(string? profile, ProjectAssets assets)
    {
        if (profile is not { Length: > 0 }) return;
        if (LightProfile.IsBuiltIn(profile) ? !LightProfile.BuiltInKeys.Contains(profile) : !ProjectAssets.IsLightProfile(profile))
            throw new ArgumentException($"Choose an {LightProfile.Extension} file in Assets or one of {string.Join(", ", LightProfile.BuiltInKeys)}.");
        _ = assets.ReadLightProfile(profile);
    }

    public static object Describe(LightProfile profile) => new
    {
        type = profile.Type.ToString(), profile.Luminaire, maxCandela = profile.MaxCandela, profile.Lumens, profile.Watts,
        beamAngleDegrees = profile.BeamAngle, fieldAngleDegrees = profile.FieldAngle,
        verticalAngles = profile.VerticalAngles.Length, horizontalAngles = profile.HorizontalAngles.Length, profile.Keywords,
    };

    /// <summary>
    /// The profile seen from the side, aimed down: the glow it gives in the plane of its horizontal angles 0 and 180, and
    /// its candela curve in that plane.
    /// </summary>
    public static AssetPreview Preview(LightProfile profile)
    {
        const int size = 48, steps = 120;
        var pixels = new uint[size * size];
        var peak = MathF.Max(profile.MaxCandela, 1e-6f);
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                var offset = new Vector2((x + 0.5f) / size - 0.5f, (y + 0.5f) / size - 0.5f);
                var glow = MathF.Pow(Relative(MathF.Atan2(offset.X, offset.Y)), 0.6f) * Math.Clamp(1 - offset.Length() / 0.5f, 0, 1);
                var value = (uint)(glow * 170);
                pixels[y * size + x] = value << 24 | 0x9ad8ff;
            }
        var lines = new (Vector2, Vector2)[steps];
        for (var step = 0; step < steps; step++) lines[step] = (Point(step), Point(step + 1));
        var name = profile.Luminaire is { Length: > 0 } luminaire ? luminaire + "\n" : "";
        return new(FormattableString.Invariant(
            $"{name}Type {profile.Type} · {profile.MaxCandela:0.#} cd · beam {profile.BeamAngle:0}°"), size, size, pixels, lines);

        Vector2 Point(int step)
        {
            var angle = step * MathF.Tau / steps - MathF.PI;
            return new Vector2(0.5f) + new Vector2(MathF.Sin(angle), MathF.Cos(angle)) * (0.46f * Relative(angle));
        }

        float Relative(float angle) => profile.Candela(float.RadiansToDegrees(MathF.Abs(angle)), angle >= 0 ? 0 : 180) / peak;
    }
}
