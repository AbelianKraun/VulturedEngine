namespace Vultured;

/// <summary>
/// When the image-based lighting maps of a built sky are baked again: after a change to the lighting, at most every
/// <see cref="MinRebuildSeconds"/>, and every <see cref="RefreshSeconds"/> while clouds drift. Shared by
/// <see cref="IblMaps"/> and the web player.
/// </summary>
internal static class IblSchedule
{
    /// <summary>The procedural sky is rebuilt at least this often so the clouds in reflections keep drifting.</summary>
    public const double RefreshSeconds = 10;
    /// <summary>Upper rate for rebuilds caused by Lighting changes, e.g. while a slider is dragged.</summary>
    public const double MinRebuildSeconds = 0.1;

    /// <param name="changed">Whether the lighting differs from the one the current maps were built for.</param>
    /// <param name="age">Seconds since that build started; negative after the clock went back.</param>
    public static bool Due(bool changed, double age, float cloudCoverage) =>
        age < 0 || (changed && age >= MinRebuildSeconds) || (cloudCoverage > 0 && age >= RefreshSeconds);
}
