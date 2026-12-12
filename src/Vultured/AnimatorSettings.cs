namespace Vultured;

/// <summary>
/// Plays a glTF's clips on the hierarchy that instantiating the asset placed under this node: the clips move its nodes,
/// and its skins pose the skinned Mesh Renderers there.
/// </summary>
public sealed record AnimatorSettings
{
    /// <summary>The glTF, GLB or OBJ asset whose clips and skins drive the hierarchy, relative to Assets.</summary>
    public string? Asset { get; init; }
    public int ClipIndex { get; init; } = -1;
    public float StartTime { get; init; }
    public float Speed { get; init; } = 1;
    public bool Loop { get; init; } = true;
    public bool Play { get; init; } = true;

    /// <summary>An animator over <paramref name="model"/> with these clip, start time, speed, loop and play settings.</summary>
    public Animator Create(ModelInstance model)
    {
        var animator = new Animator(model) { Playing = Play, Loop = Loop, Speed = Speed };
        animator.Select((uint)ClipIndex < (uint)model.Clips.Count ? ClipIndex : -1, StartTime);
        return animator;
    }
}
