namespace Vultured;

public sealed record AnimatorSettings
{
    public int ClipIndex { get; init; } = -1;
    public float StartTime { get; init; }
    public float Speed { get; init; } = 1;
    public bool Loop { get; init; } = true;
    public bool Play { get; init; } = true;

    public static AnimatorSettings For(NodeComponents components) => components.Animator ?? FromModel(components.Model!);

    public static AnimatorSettings FromModel(ModelSettings value) => new()
    {
        ClipIndex = value.ClipIndex, StartTime = value.StartTime, Speed = value.Speed, Loop = value.Loop, Play = value.Play,
    };

#if !VULTURED_BROWSER
    public Animator Create(ModelInstance model)
    {
        var animator = new Animator(model) { Playing = Play, Loop = Loop, Speed = Speed };
        animator.Select((uint)ClipIndex < (uint)model.Clips.Count ? ClipIndex : -1, StartTime);
        return animator;
    }
#endif
}
