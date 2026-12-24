namespace Vultured.Editor;

/// <summary>The edits of a flipbook clip, for the timeline in the inspector and the tools.</summary>
internal static class SpriteClipEditing
{
    public const float ShortestFrame = 0.001f, LongestFrame = 3600;

    public static float Length(SpriteClip clip) => clip.Frames.Sum(frame => frame.Duration);

    /// <summary>When a frame starts, in seconds from the start of the clip.</summary>
    public static float Start(SpriteClip clip, int frame) => clip.Frames.Take(frame).Sum(each => each.Duration);

    /// <summary>The frame on show <paramref name="time"/> seconds after the clip started, as the game plays it at speed 1.</summary>
    public static int At(SpriteClip clip, float time)
    {
        if (clip.Frames.Length == 0) throw new ArgumentException($"The clip '{clip.Name}' has no frames.");
        var player = new Node("Clip") { Components = new() { Sprite = new(), SpriteAnimator = new() { Clips = [clip] } } };
        player.Runtime.SpriteAnimator!.Advance(0);
        var turn = clip.Loop == SpriteLoop.PingPong && clip.Frames.Length > 1 ? 2 * Length(clip) - clip.Frames[0].Duration - clip.Frames[^1].Duration : Length(clip);
        player.Runtime.SpriteAnimator.Advance(clip.Loop == SpriteLoop.Once ? MathF.Max(0, time) : MathF.Max(0, time) % turn);
        return player.Runtime.SpriteAnimator.Frame;
    }

    /// <summary>The clip with the edge between frame <paramref name="frame"/> and the next at <paramref name="time"/>, in whole milliseconds.</summary>
    public static SpriteClip DragEdge(SpriteClip clip, int frame, float time, float step = 0.001f)
    {
        var duration = MathF.Round((time - Start(clip, frame)) / step) * step;
        return With(clip, frame, clip.Frames[frame] with { Duration = Math.Clamp(MathF.Round(duration, 4), ShortestFrame, LongestFrame) });
    }

    public static SpriteClip With(SpriteClip clip, int frame, SpriteFrame value) => clip with { Frames = [.. clip.Frames[..frame], value, .. clip.Frames[(frame + 1)..]] };
    public static SpriteClip Insert(SpriteClip clip, int frame, SpriteFrame value) => clip with { Frames = [.. clip.Frames[..frame], value, .. clip.Frames[frame..]] };
    public static SpriteClip Remove(SpriteClip clip, int frame) => clip with { Frames = [.. clip.Frames[..frame], .. clip.Frames[(frame + 1)..]] };

    public static SpriteClip Move(SpriteClip clip, int from, int to)
    {
        var frames = clip.Frames.ToList();
        var frame = frames[from];
        frames.RemoveAt(from);
        frames.Insert(Math.Clamp(to, 0, frames.Count), frame);
        return clip with { Frames = [.. frames] };
    }

    /// <summary>The clips with <paramref name="clip"/> in the place of the one with its name, or added.</summary>
    public static SpriteClip[] Replace(SpriteClip[] clips, SpriteClip clip)
    {
        var at = Array.FindIndex(clips, each => each.Name == clip.Name);
        return at < 0 ? [.. clips, clip] : [.. clips[..at], clip, .. clips[(at + 1)..]];
    }
}
