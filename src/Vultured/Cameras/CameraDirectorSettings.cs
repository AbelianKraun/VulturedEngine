using Vultured.Animation;

namespace Vultured;

/// <summary>How the director goes from one virtual camera to another. The most specific rule counts: both nodes, then the one it goes to, then the one it leaves.</summary>
public sealed record CameraBlend
{
    /// <summary>The ID of the camera it leaves, or null for any.</summary>
    public string? FromNode { get; init; }
    /// <summary>The ID of the camera it goes to, or null for any.</summary>
    public string? ToNode { get; init; }
    /// <summary>Zero cuts.</summary>
    public float Seconds { get; init; } = 1;
    public EaseType Ease { get; init; } = EaseType.SineInOut;
}

/// <summary>The scene's settings for blends between virtual cameras and for camera shake: <see cref="CameraDirector.Settings"/>.</summary>
public sealed record CameraDirectorSettings
{
    /// <summary>Seconds of a blend no rule in <see cref="Blends"/> covers. Zero cuts.</summary>
    public float BlendSeconds { get; init; } = 1;
    public EaseType BlendEase { get; init; } = EaseType.SineInOut;
    public CameraBlend[] Blends { get; init => field = value ?? []; } = [];

    /// <summary>Metres the strongest shake moves the camera sideways and up or down.</summary>
    public float ShakeOffset { get; init; } = 0.25f;
    /// <summary>Radians the strongest shake turns, tilts and rolls the camera.</summary>
    public float ShakeAngle { get; init; } = 0.07f;
    /// <summary>How fast a shake changes direction, in times per second.</summary>
    public float ShakeFrequency { get; init; } = 14;

    /// <exception cref="ArgumentException">A value is out of range; the message says which.</exception>
    public void Validate()
    {
        if (!Time(BlendSeconds) || Blends.Any(blend => !Time(blend.Seconds))) throw new ArgumentException("Blend times must be zero or positive.");
        if (!Enum.IsDefined(BlendEase) || Blends.Any(blend => !Enum.IsDefined(blend.Ease))) throw new ArgumentException("Choose an easing curve.");
        if (Blends.SelectMany(blend => new[] { blend.FromNode, blend.ToNode }).Any(id => id is not null && !Guid.TryParse(id, out _)))
            throw new ArgumentException("A blend names its cameras by node ID.");
        if (!Time(ShakeOffset) || !Time(ShakeAngle) || !Time(ShakeFrequency)) throw new ArgumentException("Shake settings must be zero or positive.");

        static bool Time(float value) => value >= 0 && float.IsFinite(value);
    }

    /// <summary>Seconds and curve of the change from <paramref name="from"/>, which is null when a script moved the camera, to <paramref name="to"/>.</summary>
    internal (float Seconds, EaseType Ease) Between(Node? from, Node to)
    {
        var best = -1;
        var result = (BlendSeconds, BlendEase);
        foreach (var blend in Blends)
        {
            if (blend.FromNode is { } leaves && !Names(leaves, from) || blend.ToNode is { } goes && !Names(goes, to)) continue;
            var rank = (blend.ToNode is null ? 0 : 2) + (blend.FromNode is null ? 0 : 1);
            if (rank <= best) continue;
            best = rank;
            result = (blend.Seconds, blend.Ease);
        }
        return result;

        static bool Names(string id, Node? node) => node is not null && Guid.TryParse(id, out var guid) && guid == node.Id;
    }
}
