namespace Vultured;

/// <summary>What a <see cref="SpriteClip"/> does after its last frame.</summary>
public enum SpriteLoop
{
    /// <summary>Starts again from the first frame.</summary>
    Loop,
    /// <summary>Holds the last frame.</summary>
    Once,
    /// <summary>Plays back to the first frame, then forward again. The end frames show once per turn.</summary>
    PingPong,
}

/// <summary>One picture of a <see cref="SpriteClip"/>.</summary>
public sealed record SpriteFrame
{
    /// <summary>The region of the sprite's texture to show.</summary>
    public string Region { get; init; } = "";
    /// <summary>Seconds the picture stays, at speed 1.</summary>
    public float Duration { get; init; } = 0.1f;
    /// <summary>A name that behaviours on the node receive in <see cref="Behaviour.OnAnimationEvent"/> when the frame appears.</summary>
    public string? Event { get; init; }
}

/// <summary>A flipbook animation: regions of one texture shown one after another.</summary>
public sealed record SpriteClip
{
    /// <summary>The most frames one clip holds.</summary>
    public const int MaxFrames = 4096;

    public string Name { get; init; } = "";
    public SpriteLoop Loop { get; init; }
    public SpriteFrame[] Frames { get; init; } = [];

    /// <summary>A clip whose frames all last <c>1 / framesPerSecond</c>.</summary>
    public static SpriteClip Create(string name, IEnumerable<string> regions, float framesPerSecond = 10, SpriteLoop loop = SpriteLoop.Loop)
    {
        if (!(framesPerSecond > 0) || !float.IsFinite(framesPerSecond)) throw new ArgumentOutOfRangeException(nameof(framesPerSecond));
        var clip = new SpriteClip
        {
            Name = name, Loop = loop, Frames = [.. regions.Select(region => new SpriteFrame { Region = region, Duration = 1 / framesPerSecond })],
        };
        clip.Validate();
        return clip;
    }

    /// <summary>
    /// A clip of numbered regions, such as the cells of a grid or the images of an atlas folder: <paramref name="prefix"/>
    /// followed by <paramref name="first"/>, <paramref name="first"/> + 1 and so on.
    /// </summary>
    public static SpriteClip FromStrip(string name, string prefix, int first, int count, float framesPerSecond = 10, SpriteLoop loop = SpriteLoop.Loop)
    {
        if (count is < 1 or > MaxFrames) throw new ArgumentOutOfRangeException(nameof(count));
        return Create(name, Enumerable.Range(first, count).Select(index => prefix + index.ToString(System.Globalization.CultureInfo.InvariantCulture)), framesPerSecond, loop);
    }

    /// <exception cref="ArgumentException">The name, a frame or a duration is not usable; the message says which.</exception>
    internal void Validate()
    {
        if (!IsName(Name)) throw new ArgumentException("A sprite clip needs a name of up to 200 printable characters.");
        if (!Enum.IsDefined(Loop)) throw new ArgumentException($"Choose a listed loop mode for the sprite clip '{Name}'.");
        if (Frames is null || Frames.Length > MaxFrames) throw new ArgumentException($"The sprite clip '{Name}' holds at most {MaxFrames} frames.");
        foreach (var frame in Frames)
        {
            if (frame is null || !IsName(frame.Region)) throw new ArgumentException($"Every frame of the sprite clip '{Name}' names a region.");
            if (!(frame.Duration is >= 0.001f and <= 3600)) throw new ArgumentException($"The frames of the sprite clip '{Name}' last from 0.001 to 3600 seconds.");
            if (frame.Event is { Length: > 0 } marker && !IsName(marker)) throw new ArgumentException($"The events of the sprite clip '{Name}' have names of up to 200 printable characters.");
        }
    }

    internal static bool IsName(string? name) => !string.IsNullOrWhiteSpace(name) && name.Length <= 200 && !name.Any(char.IsControl);

    internal static void Validate(IReadOnlyList<SpriteClip> clips)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var clip in clips)
        {
            if (clip is null) throw new ArgumentException("A sprite clip is missing.");
            clip.Validate();
            if (!names.Add(clip.Name)) throw new ArgumentException($"Two sprite clips are named '{clip.Name}'.");
        }
    }
}

/// <summary>
/// The Sprite animator component: plays <see cref="SpriteClip"/>s on the Sprite component of the same node. Scripts reach
/// it with <c>App.GetSpriteAnimator(node)</c>.
/// </summary>
public sealed record SpriteAnimatorSettings
{
    public bool Enabled { get; init; } = true;
    /// <summary>The component's clips. The sprite's texture can bring more (<see cref="SpriteSheet.Clips"/>); a clip here wins over one of the same name there.</summary>
    public SpriteClip[] Clips { get; init; } = [];
    /// <summary>The clip shown at the start. Null uses the first one.</summary>
    public string? Clip { get; init; }
    /// <summary>Plays <see cref="Clip"/> from the start of the scene. Without it the sprite waits for a script.</summary>
    public bool Play { get; init; } = true;
    /// <summary>Playback rate: 1 is the authored speed and 0 holds the frame.</summary>
    public float Speed { get; init; } = 1;

    internal void Validate()
    {
        SpriteClip.Validate(Clips ?? throw new ArgumentException("The sprite animator's clips are missing."));
        if (!(Speed >= 0) || !float.IsFinite(Speed)) throw new ArgumentException("The sprite animator's speed cannot be negative.");
    }
}
