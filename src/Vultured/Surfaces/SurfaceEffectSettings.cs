using System.Text.Json.Serialization;

namespace Vultured;

/// <summary>
/// What happens when two surfaces meet, in place of what the surface types say. A side without a name stands for anything.
/// What the response leaves out comes from the types; an empty sound set, prefab or decal means none.
/// </summary>
public sealed record SurfaceResponse
{
    /// <summary>Asset key or registered name of one surface. The two sides are interchangeable.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? A { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? B { get; init; }
    /// <summary>The speed in m/s from which it applies. Among responses for the same pair the highest one reached wins.</summary>
    public float MinSpeed { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SurfaceSoundSet? Sounds { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Prefab { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SurfaceDecal? Decal { get; init; }

    /// <summary>How closely it describes the pair: the number of sides it names, or -1 when it is about another pair.</summary>
    internal int Match(string? first, string? second) =>
        Side(A, first) && Side(B, second) || Side(A, second) && Side(B, first)
            ? (string.IsNullOrEmpty(A) ? 0 : 1) + (string.IsNullOrEmpty(B) ? 0 : 1) : -1;

    private static bool Side(string? wanted, string? actual) => string.IsNullOrEmpty(wanted) || wanted == actual;
}

/// <summary>What a scene plays by itself when its surfaces meet, from <see cref="Scene.SurfaceEffects"/>.</summary>
public sealed record SurfaceEffectSettings
{
    /// <summary>Plays a sound, particles and a decal when bodies hit each other. At least one of the two has to name a surface.</summary>
    public bool Impacts { get; init; } = true;
    /// <summary>Hits slower than this, in m/s, play nothing.</summary>
    public float MinImpactSpeed { get; init; } = 1;
    /// <summary>The speed in m/s at which a hit reaches its full volume.</summary>
    public float FullImpactSpeed { get; init; } = 8;
    /// <summary>How many hits play in any second. When many happen at once the hardest play.</summary>
    public int MaxImpactsPerSecond { get; init; } = 12;
    /// <summary>Seconds before the same two bodies play another hit.</summary>
    public float PairInterval { get; init; } = 0.12f;
    /// <summary>Footsteps and hits that sound at the same time.</summary>
    public int MaxVoices { get; init; } = 16;
    /// <summary>Loops the slide sounds while bodies slide on each other.</summary>
    public bool Slides { get; init; } = true;
    /// <summary>Slides slower than this, in m/s, are silent.</summary>
    public float MinSlideSpeed { get; init; } = 0.5f;
    public int MaxSlides { get; init; } = 4;
    /// <summary>An animation event with this name plays a footstep for the character it animates. Empty turns it off.</summary>
    public string FootstepEvent { get; init; } = "footstep";
    public SurfaceResponse[] Responses { get; init; } = [];

    internal bool IsDefault => Responses.Length == 0 && this with { Responses = Default.Responses } == Default;

    internal static SurfaceEffectSettings Default { get; } = new();

    /// <summary>The response for a pair at a speed, or null: the one that names more of the pair, then the one for the higher speed.</summary>
    public SurfaceResponse? Find(string? first, string? second, float speed)
    {
        SurfaceResponse? best = null;
        var most = -1;
        foreach (var response in Responses)
        {
            var match = response.MinSpeed <= speed ? response.Match(first, second) : -1;
            if (match < 0 || match < most || match == most && response.MinSpeed <= best!.MinSpeed) continue;
            (best, most) = (response, match);
        }
        return best;
    }

    /// <exception cref="ArgumentException">A value is out of range.</exception>
    public void Validate()
    {
        Positive(MinImpactSpeed, "The impact threshold");
        Positive(MinSlideSpeed, "The slide threshold");
        Positive(PairInterval, "The pair interval");
        if (!(FullImpactSpeed > MinImpactSpeed) || !float.IsFinite(FullImpactSpeed)) throw new ArgumentException("The full impact speed must be above the threshold.");
        if (MaxImpactsPerSecond is < 0 or > 1000) throw new ArgumentException("The impacts per second go from 0 to 1000.");
        if (MaxVoices is < 0 or > 128) throw new ArgumentException("The voices go from 0 to 128.");
        if (MaxSlides is < 0 or > 64) throw new ArgumentException("The slides go from 0 to 64.");
        if (FootstepEvent is null) throw new ArgumentException("The footstep event cannot be null.");
        if (Responses is null || Responses.Any(response => response is null)) throw new ArgumentException("The responses cannot be null.");
        foreach (var response in Responses)
        {
            Positive(response.MinSpeed, "The speed of a response");
            response.Sounds?.Validate("Sounds");
            response.Decal?.Validate();
        }

        static void Positive(float value, string name)
        {
            if (!(value >= 0) || !float.IsFinite(value)) throw new ArgumentException($"{name} cannot be negative.");
        }
    }
}
