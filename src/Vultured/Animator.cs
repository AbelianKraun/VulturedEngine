namespace Vultured;

/// <summary>Playback state for a model instance. Times are in seconds.</summary>
public sealed class Animator(ModelInstance model)
{
    public ModelInstance Model { get; } = model;
    public int ClipIndex { get; private set; } = -1;
    public float Position { get; private set; }
    public bool Playing { get; set; }
    public bool Loop { get; set; } = true;
    public float Speed { get; set; } = 1;

    public void Select(int index, float seconds = 0)
    {
        if (index < -1 || index >= Model.Clips.Count) throw new ArgumentOutOfRangeException(nameof(index));
        if (!float.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        ClipIndex = index;
        Seek(seconds);
    }

    public void Seek(float seconds)
    {
        if (!float.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        var clip = ClipIndex < 0 ? null : Model.Clips[ClipIndex];
        Position = clip?.Wrap(seconds, Loop) ?? 0;
        Model.Sample(clip, Position, Loop);
    }

    public void Advance(float seconds)
    {
        if (Playing && ClipIndex >= 0) Seek(Position + seconds * Speed);
    }
}
