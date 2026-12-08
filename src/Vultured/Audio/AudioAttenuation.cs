namespace Vultured;

/// <summary>
/// OpenAL's inverse-distance-clamped law, which the desktop device uses: full gain up to the reference distance, then
/// <c>ref / (ref + rolloff * (d - ref))</c>, held from the maximum distance on. The browser player applies it itself
/// because the Web Audio inverse model never clamps at the maximum distance.
/// </summary>
public static class AudioAttenuation
{
    public static float InverseClamped(float distance, float referenceDistance, float maxDistance, float rolloff)
    {
        var reference = MathF.Max(referenceDistance, 0.001f);
        var clamped = Math.Clamp(distance, reference, MathF.Max(reference, maxDistance));
        return reference / (reference + MathF.Max(rolloff, 0) * (clamped - reference));
    }
}
