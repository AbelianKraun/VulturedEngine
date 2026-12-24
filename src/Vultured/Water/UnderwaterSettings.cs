namespace Vultured;

/// <summary>
/// What a camera sees and hears below the surface of a <see cref="WaterSettings"/>, and the light the surface throws on
/// what lies under it. The colours come from <see cref="WaterSettings.DeepColor"/> and <see cref="WaterSettings.Absorption"/>.
/// </summary>
public sealed record UnderwaterSettings
{
    internal const float MaxReach = 100_000;

    /// <summary>
    /// Tints and fogs the view below the surface, draws the waterline across a camera that is half in, and shows the sky
    /// through the surface from below. Off, the camera sees through the water as if it were air.
    /// </summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Multiplies <see cref="WaterSettings.Absorption"/> in the view under water: below 1 sees further, above 1 is murkier.</summary>
    public float Density { get; init; } = 1;

    /// <summary>How fast daylight dies with depth, as a share of the absorption. 0 is as bright at the bottom as below the surface.</summary>
    public float LightFade { get; init; } = 0.5f;

    /// <summary>
    /// Metres below the surface that still count as this water. 0 chooses it: all the way down for
    /// <see cref="WaterShape.Infinite"/>, the shorter side of the outline for the other shapes, so that a room below a
    /// pool stays dry.
    /// </summary>
    public float Reach { get; init; }

    /// <summary>Strength of the sun's shafts through the water, 0–2.</summary>
    public float GodRays { get; init; } = 0.6f;

    /// <summary>How much the view sways, 0–2.</summary>
    public float Distortion { get; init; } = 0.3f;

    /// <summary>Density of the specks that float past the camera, 0–1.</summary>
    public float Particles { get; init; } = 0.4f;

    /// <summary>
    /// Contrast, 0–2, of the light patterns that the sun throws through the waves onto surfaces under the water, seen from
    /// above and below. 0 leaves the sunlight even.
    /// </summary>
    public float Caustics { get; init; }

    /// <summary>Size in metres of the cells of the pattern.</summary>
    public float CausticsScale { get; init; } = 1.2f;

    /// <summary>Depth in metres at which the pattern has lost about two thirds of its contrast.</summary>
    public float CausticsDepth { get; init; } = 12;

    /// <summary>Strength, 0–2, of the fainter pattern that the surface mirrors onto walls, hulls and ceilings just above it.</summary>
    public float CausticsAbove { get; init; } = 0.5f;

    /// <summary>
    /// Muffles the sound while the listener is in this water, with the mixer snapshot named
    /// <see cref="AudioMixer.UnderwaterSnapshot"/> or a built-in one.
    /// </summary>
    public bool MuffleSound { get; init; } = true;

    public void Validate()
    {
        Check(Density, 0, 20, "density");
        Check(LightFade, 0, 10, "light fade");
        Check(Reach, 0, MaxReach, "reach");
        Check(GodRays, 0, 2, "god rays");
        Check(Distortion, 0, 2, "distortion");
        Check(Particles, 0, 1, "particles");
        Check(Caustics, 0, 2, "caustics");
        Check(CausticsScale, 0.05f, 100, "caustics scale");
        Check(CausticsDepth, 0.1f, 1000, "caustics depth");
        Check(CausticsAbove, 0, 2, "caustics above the surface");

        static void Check(float value, float minimum, float maximum, string name)
        {
            if (!(value >= minimum && value <= maximum))
                throw new ArgumentException($"The underwater {name} must be {minimum}–{maximum}.");
        }
    }
}
